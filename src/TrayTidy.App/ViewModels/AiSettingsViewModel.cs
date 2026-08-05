using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using TrayTidy.Core;
using TrayTidy.Infrastructure.AI;

namespace TrayTidy.App.ViewModels;

public sealed class AiSettingsViewModel : ObservableObject
{
    private readonly ISettingsRepository _settingsRepository;
    private readonly IAiSecretStore _secretStore;
    private readonly IAiApplicationAdvisor _advisor;
    private readonly IAiInsightCacheRepository _cache;
    private readonly EndpointValidator _endpointValidator;
    private AppSettings _appSettings = AppSettings.Default;
    private CancellationTokenSource? _testCancellation;
    private string _endpointUrl = string.Empty;
    private string _model = string.Empty;
    private string _apiKey = string.Empty;
    private bool _enabled;
    private bool _autoAnalyzeAfterScan;
    private bool _allowRemoteEndpoint;
    private int _requestTimeoutSeconds = 180;
    private bool _hasStoredCredential;
    private bool _isTesting;
    private string _statusText = string.Empty;

    public AiSettingsViewModel(
        ISettingsRepository settingsRepository,
        IAiSecretStore secretStore,
        IAiApplicationAdvisor advisor,
        IAiInsightCacheRepository cache,
        EndpointValidator endpointValidator)
    {
        _settingsRepository = settingsRepository;
        _secretStore = secretStore;
        _advisor = advisor;
        _cache = cache;
        _endpointValidator = endpointValidator;
        TestConnectionCommand = new AsyncRelayCommand(TestConnectionAsync, () => !IsTesting);
        CancelTestCommand = new RelayCommand(CancelTest, () => IsTesting);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsTesting);
        DeleteCredentialCommand = new AsyncRelayCommand(DeleteCredentialAsync, () => HasStoredCredential);
        ClearCacheCommand = new AsyncRelayCommand(ClearCacheAsync);
    }

    public IAsyncRelayCommand TestConnectionCommand { get; }
    public IRelayCommand CancelTestCommand { get; }
    public IAsyncRelayCommand SaveCommand { get; }
    public IAsyncRelayCommand DeleteCredentialCommand { get; }
    public IAsyncRelayCommand ClearCacheCommand { get; }
    public IReadOnlyList<int> RequestTimeoutOptions { get; } = [60, 90, 120, 180, 300];

    public string EndpointUrl
    {
        get => _endpointUrl;
        set { if (SetProperty(ref _endpointUrl, value)) OnPropertyChanged(nameof(EndpointStatusText)); }
    }

    public string Model
    {
        get => _model;
        set => SetProperty(ref _model, value);
    }

    public string ApiKey
    {
        get => _apiKey;
        set => SetProperty(ref _apiKey, value);
    }

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }

    public bool AutoAnalyzeAfterScan
    {
        get => _autoAnalyzeAfterScan;
        set => SetProperty(ref _autoAnalyzeAfterScan, value);
    }

    public bool AllowRemoteEndpoint
    {
        get => _allowRemoteEndpoint;
        set
        {
            if (SetProperty(ref _allowRemoteEndpoint, value))
                OnPropertyChanged(nameof(EndpointStatusText));
        }
    }

    public int RequestTimeoutSeconds
    {
        get => _requestTimeoutSeconds;
        set => SetProperty(ref _requestTimeoutSeconds, value);
    }

    public bool HasStoredCredential
    {
        get => _hasStoredCredential;
        private set
        {
            if (SetProperty(ref _hasStoredCredential, value))
            {
                OnPropertyChanged(nameof(CredentialStatusText));
                DeleteCredentialCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsTesting
    {
        get => _isTesting;
        private set
        {
            if (SetProperty(ref _isTesting, value))
            {
                TestConnectionCommand.NotifyCanExecuteChanged();
                CancelTestCommand.NotifyCanExecuteChanged();
                SaveCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string CredentialStatusText => HasStoredCredential ? "已保存凭据（不会回填明文）" : "未保存凭据；本地无认证接口可以留空";
    public string EndpointStatusText
    {
        get
        {
            var result = _endpointValidator.Validate(EndpointUrl, AllowRemoteEndpoint);
            if (!result.IsValid) return result.ErrorMessage;
            return result.IsLoopback ? "本地接口：允许 HTTP 或 HTTPS" : "远程接口：已确认使用 HTTPS";
        }
    }

    public async Task InitializeAsync()
    {
        _appSettings = await _settingsRepository.GetAsync().ConfigureAwait(true);
        var settings = (_appSettings.AiAdvisor ?? AiAdvisorSettings.Default).Normalize();
        EndpointUrl = settings.EndpointUrl;
        Model = settings.Model;
        Enabled = settings.Enabled;
        AutoAnalyzeAfterScan = settings.AutoAnalyzeAfterScan;
        AllowRemoteEndpoint = settings.AllowRemoteEndpoint;
        RequestTimeoutSeconds = settings.RequestTimeoutSeconds;
        HasStoredCredential = await _secretStore.HasApiKeyAsync().ConfigureAwait(true);
        ApiKey = string.Empty;
        StatusText = "API Key 仅保存在 Windows Credential Manager。";
    }

    private async Task TestConnectionAsync()
    {
        CancelTest();
        _testCancellation = new CancellationTokenSource();
        IsTesting = true;
        StatusText = "正在测试连接……";
        var testStarted = Stopwatch.GetTimestamp();
        try
        {
            var apiKey = ApiKey.Trim();
            if (apiKey.Length == 0 && HasStoredCredential)
                apiKey = await _secretStore.GetApiKeyAsync(_testCancellation.Token).ConfigureAwait(true) ?? string.Empty;
            var result = await _advisor.TestConnectionAsync(BuildAiSettings(enabled: true), apiKey,
                _testCancellation.Token).ConfigureAwait(true);
            Log.Information("AI connection test completed; result={Result}, elapsedMs={ElapsedMs}",
                result, Stopwatch.GetElapsedTime(testStarted).TotalMilliseconds);
            StatusText = result switch
            {
                AiConnectionTestResult.Success => "连接成功，正式生成格式校验通过；请点击“保存并应用”。",
                AiConnectionTestResult.AuthenticationFailed => "认证失败，请检查 API Key。",
                AiConnectionTestResult.Timeout => "连接超时，请检查地址或服务状态。",
                AiConnectionTestResult.ProtocolIncompatible => "接口能连接，但返回内容不符合正式生成所需的 JSON 格式。",
                AiConnectionTestResult.InvalidConfiguration => "接口地址或模型配置无效。",
                _ => "连接未完成，请检查接口状态。"
            };
        }
        catch (OperationCanceledException)
        {
            Log.Information("AI connection test cancelled after {ElapsedMs} ms",
                Stopwatch.GetElapsedTime(testStarted).TotalMilliseconds);
            StatusText = "连接测试已取消。";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "AI connection test raised an exception after {ElapsedMs} ms",
                Stopwatch.GetElapsedTime(testStarted).TotalMilliseconds);
            StatusText = "连接测试未完成，请检查本地凭据服务和模型接口。";
        }
        finally
        {
            IsTesting = false;
            _testCancellation?.Dispose();
            _testCancellation = null;
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            var aiSettings = BuildAiSettings(Enabled);
            var validation = _endpointValidator.Validate(aiSettings.EndpointUrl, aiSettings.AllowRemoteEndpoint);
            if (Enabled && (!validation.IsValid || string.IsNullOrWhiteSpace(aiSettings.Model)))
            {
                StatusText = validation.IsValid ? "启用前请填写模型名称。" : validation.ErrorMessage;
                return;
            }

            if (!string.IsNullOrWhiteSpace(ApiKey))
            {
                await _secretStore.SaveApiKeyAsync(ApiKey).ConfigureAwait(true);
                HasStoredCredential = true;
                ApiKey = string.Empty;
            }
            _appSettings = _appSettings with { AiAdvisor = aiSettings };
            await _settingsRepository.SaveAsync(_appSettings).ConfigureAwait(true);
            StatusText = "AI 模型设置已保存。";
        }
        catch (Exception)
        {
            StatusText = "设置未保存，请检查 Windows Credential Manager 是否可用。";
        }
    }

    private async Task DeleteCredentialAsync()
    {
        try
        {
            await _secretStore.DeleteApiKeyAsync().ConfigureAwait(true);
            ApiKey = string.Empty;
            HasStoredCredential = false;
            StatusText = "已删除保存的模型凭据。";
        }
        catch (Exception)
        {
            StatusText = "凭据删除未完成，请检查 Windows Credential Manager。";
        }
    }

    private async Task ClearCacheAsync()
    {
        try
        {
            await _cache.ClearAsync().ConfigureAwait(true);
            StatusText = "AI 说明缓存已清除。";
        }
        catch (Exception)
        {
            StatusText = "AI 说明缓存暂时无法清除。";
        }
    }

    private void CancelTest() => _testCancellation?.Cancel();

    private AiAdvisorSettings BuildAiSettings(bool enabled) => new AiAdvisorSettings
    {
        Enabled = enabled,
        EndpointUrl = EndpointUrl,
        Model = Model,
        AutoAnalyzeAfterScan = AutoAnalyzeAfterScan,
        AllowRemoteEndpoint = AllowRemoteEndpoint,
        RequestTimeoutSeconds = RequestTimeoutSeconds,
        CacheTtlDays = _appSettings.AiAdvisor?.CacheTtlDays ?? 14,
        RequestPolicyVersion = AiAdvisorSettings.CurrentRequestPolicyVersion
    }.Normalize();

    public void Dispose()
    {
        CancelTest();
        _testCancellation?.Dispose();
        _testCancellation = null;
    }
}

public interface IAiSettingsDialogService
{
    Task ShowAsync();
}
