using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using TrayTidy.Core;
using TrayTidy.Infrastructure.AI;

namespace TrayTidy.App.ViewModels;

public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IOnDemandScanService _scanner;
    private readonly IApplicationTerminationService _termination;
    private readonly IElevatedTerminationService _elevatedTermination;
    private readonly IApplicationActivationService _activation;
    private readonly IAppRuleRepository _rules;
    private readonly IAppDecisionHistoryRepository _decisions;
    private readonly ICleanupHistoryRepository _cleanup;
    private readonly ISettingsRepository _settingsRepository;
    private readonly IStartupRegistrationService _startup;
    private readonly IApplicationIconProvider _icons;
    private readonly RecommendationOptions _recommendationOptions;
    private readonly IAiAnalysisCoordinator _aiCoordinator;
    private readonly IAiInsightCacheRepository _aiCache;
    private readonly IAiSettingsDialogService _aiSettingsDialog;
    private readonly EndpointValidator _endpointValidator;
    private readonly ExclusiveScanRunner _exclusiveScan = new();
    private readonly HashSet<string> _manuallyDeselected = new(StringComparer.OrdinalIgnoreCase);
    private string _scanStatus = "准备扫描";
    private bool _isScanning;
    private string _searchText = string.Empty;
    private string _currentFilter = "全部";
    private bool _startWithWindows;
    private bool _autoScanOnOpen = true;
    private int _systemApplicationCount;
    private bool _isOperationVisible;
    private bool _isOperationBusy;
    private bool _canForceRemaining;
    private string _operationMessage = string.Empty;
    private List<ApplicationItemViewModel> _remainingForForce = [];
    private string? _forceSessionId;
    private CancellationTokenSource? _operationNoticeLifetime;
    private CancellationTokenSource? _aiAnalysisLifetime;
    private AppSettings _appSettings = AppSettings.Default;
    private int _scanGeneration;
    private bool _isAiAnalyzing;
    private bool _isAiPanelOpen;
    private bool _aiEnabled;
    private bool _aiAutoAnalyzeAfterScan;
    private string _aiAnalysisStatus = "AI 说明默认关闭";

    public MainViewModel(
        IOnDemandScanService scanner,
        IApplicationTerminationService termination,
        IElevatedTerminationService elevatedTermination,
        IApplicationActivationService activation,
        IAppRuleRepository rules,
        IAppDecisionHistoryRepository decisions,
        ICleanupHistoryRepository cleanup,
        ISettingsRepository settingsRepository,
        IStartupRegistrationService startup,
        IApplicationIconProvider icons,
        RecommendationOptions recommendationOptions,
        IAiAnalysisCoordinator aiCoordinator,
        IAiInsightCacheRepository aiCache,
        IAiSettingsDialogService aiSettingsDialog,
        EndpointValidator endpointValidator)
    {
        _scanner = scanner;
        _termination = termination;
        _elevatedTermination = elevatedTermination;
        _activation = activation;
        _rules = rules;
        _decisions = decisions;
        _cleanup = cleanup;
        _settingsRepository = settingsRepository;
        _startup = startup;
        _icons = icons;
        _recommendationOptions = recommendationOptions;
        _aiCoordinator = aiCoordinator;
        _aiCache = aiCache;
        _aiSettingsDialog = aiSettingsDialog;
        _endpointValidator = endpointValidator;

        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsScanning);
        CloseSelectedCommand = new AsyncRelayCommand(CloseSelectedAsync,
            () => !IsScanning && Applications.Any(item => item.IsSelected));
        CloseApplicationCommand = new AsyncRelayCommand<ApplicationItemViewModel>(CloseApplicationAsync,
            item => !IsScanning && item is { CanSelect: true });
        OpenApplicationCommand = new RelayCommand<ApplicationItemViewModel>(OpenApplication);
        SelectionChangedCommand = new AsyncRelayCommand<ApplicationItemViewModel>(SelectionChangedAsync);
        KeepCommand = new AsyncRelayCommand<ApplicationItemViewModel>(KeepAsync);
        AddProtectionCommand = new AsyncRelayCommand<ApplicationItemViewModel>(AddProtectionAsync);
        RemoveProtectionCommand = new AsyncRelayCommand<ProtectedApplicationItemViewModel>(RemoveProtectionAsync);
        ForceRemainingCommand = new AsyncRelayCommand(ForceRemainingAsync,
            () => CanForceRemaining && !IsOperationBusy && !IsScanning);
        DismissOperationCommand = new RelayCommand(DismissOperation);
        ShowAllCommand = new RelayCommand(() => SetFilter("全部"));
        ShowActiveCommand = new RelayCommand(() => SetFilter("正在活动"));
        SaveSettingsCommand = new AsyncRelayCommand(SaveSettingsAsync);
        AnalyzeWithAiCommand = new AsyncRelayCommand(AnalyzeWithAiAsync, CanAnalyzeWithAi);
        ToggleAiPanelCommand = new AsyncRelayCommand(ToggleAiPanelAsync, CanToggleAiPanel,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        OpenAiSettingsCommand = new AsyncRelayCommand(OpenAiSettingsAsync);
        ClearAiCacheCommand = new AsyncRelayCommand(ClearAiCacheAsync, () => !IsAiAnalyzing);
    }

    public ObservableCollection<ApplicationItemViewModel> Applications { get; } = [];
    public ObservableCollection<ApplicationItemViewModel> VisibleApplications { get; } = [];
    public ObservableCollection<ProtectedApplicationItemViewModel> ProtectedApplications { get; } = [];

    public IAsyncRelayCommand ScanCommand { get; }
    public IAsyncRelayCommand CloseSelectedCommand { get; }
    public IAsyncRelayCommand<ApplicationItemViewModel> CloseApplicationCommand { get; }
    public IRelayCommand<ApplicationItemViewModel> OpenApplicationCommand { get; }
    public IAsyncRelayCommand<ApplicationItemViewModel> SelectionChangedCommand { get; }
    public IAsyncRelayCommand<ApplicationItemViewModel> KeepCommand { get; }
    public IAsyncRelayCommand<ApplicationItemViewModel> AddProtectionCommand { get; }
    public IAsyncRelayCommand<ProtectedApplicationItemViewModel> RemoveProtectionCommand { get; }
    public IAsyncRelayCommand ForceRemainingCommand { get; }
    public IRelayCommand DismissOperationCommand { get; }
    public IRelayCommand ShowAllCommand { get; }
    public IRelayCommand ShowActiveCommand { get; }
    public IAsyncRelayCommand SaveSettingsCommand { get; }
    public IAsyncRelayCommand AnalyzeWithAiCommand { get; }
    public IAsyncRelayCommand ToggleAiPanelCommand { get; }
    public IAsyncRelayCommand OpenAiSettingsCommand { get; }
    public IAsyncRelayCommand ClearAiCacheCommand { get; }

    public string ScanStatus
    {
        get => _scanStatus;
        private set => SetProperty(ref _scanStatus, value);
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value)) NotifyCommands();
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value)) ApplyFilter();
        }
    }

    public string CurrentFilter
    {
        get => _currentFilter;
        private set => SetProperty(ref _currentFilter, value);
    }

    public string FilterAndSortText => CurrentFilter == "全部"
        ? "按评分排序"
        : $"{CurrentFilter} · 按评分排序";

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => SetProperty(ref _startWithWindows, value);
    }

    public bool AutoScanOnOpen
    {
        get => _autoScanOnOpen;
        set => SetProperty(ref _autoScanOnOpen, value);
    }

    public bool AiEnabled
    {
        get => _aiEnabled;
        set
        {
            if (SetProperty(ref _aiEnabled, value))
            {
                if (!value && IsAiPanelOpen)
                {
                    IsAiPanelOpen = false;
                    CancelAiAnalysis();
                }
                OnPropertyChanged(nameof(AiConfigurationStatus));
                AnalyzeWithAiCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool AiAutoAnalyzeAfterScan
    {
        get => _aiAutoAnalyzeAfterScan;
        set => SetProperty(ref _aiAutoAnalyzeAfterScan, value);
    }

    public bool IsAiPanelOpen
    {
        get => _isAiPanelOpen;
        private set
        {
            if (!SetProperty(ref _isAiPanelOpen, value)) return;
            foreach (var item in Applications) item.SetAiPanelOpen(value);
            OnPropertyChanged(nameof(AiPanelToggleToolTip));
        }
    }

    public string AiPanelToggleToolTip => IsAiPanelOpen
        ? "关闭并收起每个应用的 AI 说明"
        : "打开并刷新应用用途说明，不会改变勾选或关闭行为";

    public bool IsAiAnalyzing
    {
        get => _isAiAnalyzing;
        private set
        {
            if (SetProperty(ref _isAiAnalyzing, value))
            {
                AnalyzeWithAiCommand.NotifyCanExecuteChanged();
                ClearAiCacheCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string AiAnalysisStatus
    {
        get => _aiAnalysisStatus;
        private set => SetProperty(ref _aiAnalysisStatus, value);
    }

    public string AiConfigurationStatus
    {
        get
        {
            var settings = _appSettings.AiAdvisor ?? AiAdvisorSettings.Default;
            if (!AiEnabled) return "AI 应用说明已关闭";
            if (string.IsNullOrWhiteSpace(settings.EndpointUrl) || string.IsNullOrWhiteSpace(settings.Model))
                return "尚未配置模型接口";
            return Uri.TryCreate(settings.EndpointUrl, UriKind.Absolute, out var endpoint) && endpoint.IsLoopback
                ? $"本地模型 · {settings.Model}"
                : $"远程模型 · {settings.Model}";
        }
    }

    public bool IsOperationVisible
    {
        get => _isOperationVisible;
        private set => SetProperty(ref _isOperationVisible, value);
    }

    public bool IsOperationBusy
    {
        get => _isOperationBusy;
        private set
        {
            if (SetProperty(ref _isOperationBusy, value)) NotifyCommands();
        }
    }

    public bool CanForceRemaining
    {
        get => _canForceRemaining;
        private set
        {
            if (SetProperty(ref _canForceRemaining, value)) NotifyCommands();
        }
    }

    public string OperationMessage
    {
        get => _operationMessage;
        private set => SetProperty(ref _operationMessage, value);
    }

    public string UserAppCountText => $"{Applications.Count} 个可整理应用";
    public string RecommendedCountText => $"{Applications.Count(item => item.IsRecommended)} 个建议清理";
    public string ProtectionCountText => $"{ProtectedApplications.Count} 个已保护";
    public int UserAppCount => Applications.Count;
    public int RecommendedCount => Applications.Count(item => item.IsRecommended);
    public int ProtectionCount => ProtectedApplications.Count;
    public string CloseSelectedButtonText =>
        $"关闭选中的应用 ({Applications.Count(item => item.IsSelected)})";
    public string HiddenSystemText => _systemApplicationCount == 0
        ? "系统组件已隐藏"
        : $"已隐藏 {_systemApplicationCount} 个系统组件";
    public string EmptyStateText => IsScanning
        ? "正在查找用户应用……"
        : CurrentFilter == "全部" ? "没有发现正在运行的可整理应用" : "当前没有符合条件的应用";
    public string SelectedSummaryText
    {
        get
        {
            var selected = Applications.Where(item => item.IsSelected).ToList();
            return selected.Count == 0
                ? "尚未选择应用"
                : $"已选择 {selected.Count} 个应用，约 {ApplicationItemViewModel.FormatBytes(selected.Sum(item => item.Model.TotalWorkingSetBytes))}";
        }
    }

    public async Task InitializeAsync(bool startScan)
    {
        _appSettings = await _settingsRepository.GetAsync();
        ApplySettings(_appSettings);
        await _cleanup.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-30));
        await _aiCache.DeleteExpiredAsync(DateTimeOffset.UtcNow);
        await LoadProtectionListAsync();
        if (startScan && AutoScanOnOpen) await ScanAsync();
    }

    public Task RequestScanAsync() => IsScanning || IsOperationBusy || CanForceRemaining
        ? Task.CompletedTask
        : ScanAsync();

    private async Task LoadProtectionListAsync()
    {
        ProtectedApplications.Clear();
        var rules = await _rules.GetAllAsync();
        foreach (var rule in rules.Values.Where(rule => rule.Policy == AppCleanupPolicy.AlwaysKeep)
                     .OrderBy(rule => rule.DisplayNameOverride ?? rule.AppKey))
        {
            var displayName = string.IsNullOrWhiteSpace(rule.DisplayNameOverride)
                ? "已保护的应用"
                : rule.DisplayNameOverride;
            ProtectedApplications.Add(new ProtectedApplicationItemViewModel(rule, displayName));
        }
        OnPropertyChanged(nameof(ProtectionCountText));
        OnPropertyChanged(nameof(ProtectionCount));
    }

    private async Task ScanAsync()
    {
        CancelAiAnalysis();
        var generation = Interlocked.Increment(ref _scanGeneration);
        IsScanning = true;
        ScanStatus = "正在查找用户应用……";
        OnPropertyChanged(nameof(EmptyStateText));
        ScanResult? completedResult = null;
        try
        {
            var progress = new Progress<ScanProgress>(value =>
            {
                ScanStatus = value.Message;
                if (value.PreliminaryGroups is not null)
                    ReplaceApplications(value.PreliminaryGroups);
            });
            var result = await _exclusiveScan.RunAsync(token => _scanner.ScanAsync(progress, token));
            ReplaceApplications(result.Applications);
            completedResult = result;
            ScanStatus = $"扫描完成 · {result.CompletedAtUtc.ToLocalTime():HH:mm:ss}";
        }
        catch (OperationCanceledException)
        {
            ScanStatus = "正在切换到新的扫描";
        }
        catch (Exception ex)
        {
            ScanStatus = $"扫描未完成：{ex.GetType().Name}";
        }
        finally
        {
            IsScanning = false;
            OnPropertyChanged(nameof(EmptyStateText));
        }

        if (completedResult is not null && generation == _scanGeneration && AiEnabled && IsAiPanelOpen)
        {
            await LoadCachedAiInsightsAsync(completedResult.Applications, generation);
            if (AiAutoAnalyzeAfterScan && generation == _scanGeneration)
                _ = AnalyzeWithAiAsync(generation, isAutomatic: true);
        }
    }

    private void ReplaceApplications(IReadOnlyList<ApplicationGroup> groups)
    {
        Applications.Clear();
        _systemApplicationCount = groups.Count(group => group.IsProtected);
        foreach (var group in groups.Where(group => !group.IsProtected))
        {
            if (group.Policy == AppCleanupPolicy.AlwaysKeep)
            {
                UpsertProtectedApplication(group.Rule, group.DisplayName);
                continue;
            }

            var item = new ApplicationItemViewModel(group, _icons, _recommendationOptions);
            item.SetAiPanelOpen(IsAiPanelOpen);
            if (_manuallyDeselected.Contains(item.AppKey)) item.IsSelected = false;
            item.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ApplicationItemViewModel.IsSelected)) NotifySummary();
            };
            Applications.Add(item);
        }
        ApplyFilter();
        NotifySummary();
    }

    private void UpsertProtectedApplication(AppRule rule, string displayName)
    {
        var existing = ProtectedApplications.FirstOrDefault(item =>
            item.AppKey.Equals(rule.AppKey, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
            ProtectedApplications.Add(new ProtectedApplicationItemViewModel(rule, displayName));
        else
            existing.Update(rule, displayName);
        OnPropertyChanged(nameof(ProtectionCountText));
        OnPropertyChanged(nameof(ProtectionCount));
    }

    private void SetFilter(string filter)
    {
        CurrentFilter = filter;
        OnPropertyChanged(nameof(FilterAndSortText));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        VisibleApplications.Clear();
        var query = Applications.AsEnumerable();
        query = CurrentFilter switch
        {
            "正在活动" => query.Where(item => item.IsActive),
            _ => query
        };
        if (!string.IsNullOrWhiteSpace(SearchText))
            query = query.Where(item => item.DisplayName.Contains(SearchText, StringComparison.OrdinalIgnoreCase));

        foreach (var item in query
                     .OrderByDescending(item => item.IsSelected)
                     .ThenByDescending(item => item.RecommendationScore)
                     .ThenByDescending(item => item.Model.TotalWorkingSetBytes)
                     .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase))
            VisibleApplications.Add(item);
        OnPropertyChanged(nameof(EmptyStateText));
    }

    private void OpenApplication(ApplicationItemViewModel? item)
    {
        if (item is null) return;
        if (!item.CanOpen || !_activation.TryActivate(item.Model))
            ShowTemporaryOperation($"{item.DisplayName} 当前没有可打开的窗口，你仍可手动勾选处理。");
    }

    private async Task SelectionChangedAsync(ApplicationItemViewModel? item)
    {
        if (item is null || item.IsSelected || !item.WasLastChosenForCleanup) return;
        _manuallyDeselected.Add(item.AppKey);
        await _decisions.RecordAsync(item.AppKey, UserDecision.Ignore, DateTimeOffset.UtcNow);
        ScanStatus = $"已记住本次不默认勾选 {item.DisplayName}";
    }

    private Task CloseSelectedAsync()
    {
        var selected = Applications.Where(item => item.IsSelected).ToList();
        return CloseApplicationsAsync(selected, recordSkippedRecommendations: true);
    }

    private Task CloseApplicationAsync(ApplicationItemViewModel? item)
    {
        return item is null
            ? Task.CompletedTask
            : CloseApplicationsAsync([item], recordSkippedRecommendations: false);
    }

    private async Task CloseApplicationsAsync(
        IReadOnlyList<ApplicationItemViewModel> selected,
        bool recordSkippedRecommendations)
    {
        if (selected.Count == 0) return;

        CancelAiAnalysis();
        IsScanning = true;
        var sessionId = Guid.NewGuid().ToString("N");
        var stillRunning = new List<ApplicationItemViewModel>();
        var messages = new List<string>();
        var successCount = 0;
        ShowOperation($"正在清理 {selected.Count} 个应用……", busy: true);
        try
        {
            if (recordSkippedRecommendations)
                await RecordSkippedLearnedRecommendationsAsync(selected);
            for (var index = 0; index < selected.Count; index++)
            {
                var item = selected[index];
                _manuallyDeselected.Remove(item.AppKey);
                OperationMessage = $"正在关闭 {index + 1}/{selected.Count}：{item.DisplayName}";
                var result = await TerminateAndRecordAsync(
                    item.Model, item.DisplayName, TerminationMode.Graceful, sessionId);
                if (result.IsSuccess)
                {
                    await _decisions.RecordAsync(item.AppKey, UserDecision.Close, DateTimeOffset.UtcNow);
                    successCount++;
                }
                else if (result.Code == TerminationResultCode.StillRunning)
                    stillRunning.Add(item);
                else
                    messages.Add($"{item.DisplayName}：{result.Message}");
            }
        }
        finally
        {
            IsScanning = false;
        }

        if (stillRunning.Count > 0)
        {
            _remainingForForce = stillRunning;
            _forceSessionId = sessionId;
            var names = string.Join("、", stillRunning.Take(3).Select(item => item.DisplayName));
            if (stillRunning.Count > 3) names += $"等 {stillRunning.Count} 个应用";
            var prefix = successCount > 0 ? $"已关闭 {successCount} 个；" : string.Empty;
            var suffix = messages.Count > 0 ? $"；未处理：{FormatFailures(messages)}" : string.Empty;
            ShowOperation($"{prefix}{names} 仍有进程存在。你可以彻底终止，也可以忽略并继续使用。{suffix}",
                canForce: true);
        }
        else
        {
            var resultText = messages.Count == 0
                ? $"清理完成，已关闭 {successCount} 个应用。你可以继续查看列表。"
                : $"已关闭 {successCount} 个应用；未处理：{FormatFailures(messages)}";
            ShowTemporaryOperation(resultText);
        }
        await ScanAsync();
    }

    private async Task RecordSkippedLearnedRecommendationsAsync(
        IReadOnlyCollection<ApplicationItemViewModel> selected)
    {
        var selectedKeys = selected.Select(item => item.AppKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var skipped = Applications.Where(item => !selectedKeys.Contains(item.AppKey) && item.IsRecommended &&
                                                  item.Model.DecisionHistory?.LastClosedAtUtc is not null &&
                                                  !_manuallyDeselected.Contains(item.AppKey))
            .ToList();
        foreach (var item in skipped)
            await _decisions.RecordAsync(item.AppKey, UserDecision.Ignore, DateTimeOffset.UtcNow);
    }

    private async Task ForceRemainingAsync()
    {
        if (_remainingForForce.Count == 0 || _forceSessionId is null) return;
        CancelAiAnalysis();
        var remaining = _remainingForForce.ToList();
        var sessionId = _forceSessionId;
        _remainingForForce = [];
        _forceSessionId = null;
        CanForceRemaining = false;
        IsScanning = true;
        var successCount = 0;
        var failures = new List<string>();
        ShowOperation($"正在彻底终止 {remaining.Count} 个应用……", busy: true);
        try
        {
            for (var index = 0; index < remaining.Count; index++)
            {
                var item = remaining[index];
                OperationMessage = $"正在彻底终止 {index + 1}/{remaining.Count}：{item.DisplayName}";
                var forceModel = item.Model with
                {
                    Rule = item.Model.Rule with { AllowForceKill = true }
                };
                var result = await TerminateAndRecordAsync(
                    forceModel, item.DisplayName, TerminationMode.ForceTree, sessionId);
                if (result.IsSuccess)
                {
                    await _decisions.RecordAsync(item.AppKey, UserDecision.Close, DateTimeOffset.UtcNow);
                    successCount++;
                }
                else
                {
                    failures.Add($"{item.DisplayName}：{result.Message}");
                }
            }
        }
        finally
        {
            IsScanning = false;
        }

        var message = failures.Count == 0
            ? $"彻底终止完成，共处理 {successCount} 个应用。"
            : $"已彻底终止 {successCount} 个应用；未处理：{FormatFailures(failures)}";
        ShowTemporaryOperation(message);
        await ScanAsync();
    }

    private static string FormatFailures(IReadOnlyList<string> failures)
    {
        var text = string.Join("；", failures.Take(2));
        return failures.Count <= 2 ? text : $"{text}；另有 {failures.Count - 2} 个项目";
    }

    private async Task<TerminationResult> TerminateAndRecordAsync(
        ApplicationGroup model, string displayName, TerminationMode mode, string sessionId)
    {
        var started = DateTimeOffset.UtcNow;
        TerminationResult result;
        try
        {
            result = await _termination.TerminateAsync(model, mode);
            if (mode == TerminationMode.ForceTree && result.Code == TerminationResultCode.AccessDenied)
            {
                OperationMessage = $"{displayName} 需要管理员权限，正在等待 Windows 确认……";
                result = await _elevatedTermination.TerminateAsAdministratorAsync(model);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Application termination failed unexpectedly; appKey={AppKey}; mode={Mode}",
                model.AppKey, mode);
            result = new TerminationResult(TerminationResultCode.Failed,
                "终止操作遇到意外错误，未确认进程已终止。请查看本地日志。");
        }
        await _cleanup.AddAsync(new CleanupHistoryEntry(0, sessionId, started, DateTimeOffset.UtcNow,
            model.AppKey, displayName,
            mode == TerminationMode.Graceful ? CleanupAction.Graceful : CleanupAction.ForceTree,
            result.Code, model.TotalWorkingSetBytes, result.IsSuccess ? null : result.Message));
        return result;
    }

    private async Task KeepAsync(ApplicationItemViewModel? item)
    {
        if (item is null) return;
        item.IsSelected = false;
        await _decisions.RecordAsync(item.AppKey, UserDecision.Keep, DateTimeOffset.UtcNow);
        ScanStatus = $"本次保留 {item.DisplayName}";
        NotifySummary();
    }

    private async Task AddProtectionAsync(ApplicationItemViewModel? item)
    {
        if (item is null) return;
        var rule = item.Model.Rule with
        {
            DisplayNameOverride = item.Model.Rule.DisplayNameOverride ?? item.DisplayName,
            Policy = AppCleanupPolicy.AlwaysKeep,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await _rules.UpsertAsync(rule);
        item.IsSelected = false;
        Applications.Remove(item);
        UpsertProtectedApplication(rule, item.DisplayName);
        ApplyFilter();
        ScanStatus = $"已将 {item.DisplayName} 加入保护列表";
        NotifySummary();
    }

    private async Task RemoveProtectionAsync(ProtectedApplicationItemViewModel? item)
    {
        if (item is null) return;
        var rule = item.Rule with
        {
            Policy = AppCleanupPolicy.Ask,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await _rules.UpsertAsync(rule);
        ProtectedApplications.Remove(item);
        OnPropertyChanged(nameof(ProtectionCountText));
        OnPropertyChanged(nameof(ProtectionCount));
        ScanStatus = $"已将 {item.DisplayName} 移出保护列表";
        await ScanAsync();
    }

    private void ShowOperation(string message, bool busy = false, bool canForce = false)
    {
        _operationNoticeLifetime?.Cancel();
        _operationNoticeLifetime?.Dispose();
        _operationNoticeLifetime = null;
        OperationMessage = message;
        IsOperationBusy = busy;
        CanForceRemaining = canForce;
        IsOperationVisible = true;
    }

    private void ShowTemporaryOperation(string message)
    {
        ShowOperation(message);
        _operationNoticeLifetime = new CancellationTokenSource();
        _ = HideOperationLaterAsync(_operationNoticeLifetime.Token);
    }

    private async Task HideOperationLaterAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken);
            if (!cancellationToken.IsCancellationRequested) DismissOperation();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void DismissOperation()
    {
        _operationNoticeLifetime?.Cancel();
        _operationNoticeLifetime?.Dispose();
        _operationNoticeLifetime = null;
        _remainingForForce = [];
        _forceSessionId = null;
        CanForceRemaining = false;
        IsOperationBusy = false;
        IsOperationVisible = false;
    }

    private async Task SaveSettingsAsync()
    {
        var aiSettings = (_appSettings.AiAdvisor ?? AiAdvisorSettings.Default) with
        {
            Enabled = AiEnabled,
            AutoAnalyzeAfterScan = AiAutoAnalyzeAfterScan
        };
        var settings = _appSettings with
        {
            StartWithWindows = StartWithWindows,
            AutoScanOnOpen = AutoScanOnOpen,
            AiAdvisor = aiSettings.Normalize()
        };
        if (settings.AiAdvisor.Enabled)
        {
            var validation = _endpointValidator.Validate(
                settings.AiAdvisor.EndpointUrl, settings.AiAdvisor.AllowRemoteEndpoint);
            if (!validation.IsValid || string.IsNullOrWhiteSpace(settings.AiAdvisor.Model))
            {
                ScanStatus = validation.IsValid ? "AI 设置未保存：请先配置模型" : $"AI 设置未保存：{validation.ErrorMessage}";
                return;
            }
        }
        await _settingsRepository.SaveAsync(settings);
        _appSettings = settings;
        _startup.SetRegistered(settings.StartWithWindows, Environment.ProcessPath!);
        ScanStatus = "设置已保存";
        OnPropertyChanged(nameof(AiConfigurationStatus));
    }

    private bool CanAnalyzeWithAi() => !IsScanning && !IsOperationBusy && !CanForceRemaining &&
        !IsAiAnalyzing && Applications.Count > 0;

    private bool CanToggleAiPanel() => !IsScanning && !IsOperationBusy && !CanForceRemaining &&
        Applications.Count > 0;

    private async Task ToggleAiPanelAsync()
    {
        if (IsAiPanelOpen)
        {
            IsAiPanelOpen = false;
            CancelAiAnalysis();
            AiAnalysisStatus = "AI 说明已收起";
            return;
        }

        IsAiPanelOpen = true;
        await AnalyzeWithAiAsync(_scanGeneration, isAutomatic: false);
    }

    private Task AnalyzeWithAiAsync() => AnalyzeWithAiAsync(_scanGeneration, isAutomatic: false);

    private async Task AnalyzeWithAiAsync(int generation, bool isAutomatic)
    {
        if (!isAutomatic) IsAiPanelOpen = true;
        var aiSettings = CurrentAiSettings();
        if (!IsAiConfigurationReady(aiSettings))
        {
            AiAnalysisStatus = "请先启用并配置模型接口";
            if (isAutomatic) return;
            await OpenAiSettingsAsync();
            aiSettings = CurrentAiSettings();
            if (!IsAiConfigurationReady(aiSettings))
            {
                IsAiPanelOpen = false;
                return;
            }
        }

        if (!IsAiPanelOpen) return;

        CancelAiAnalysis();
        var lifetime = new CancellationTokenSource();
        _aiAnalysisLifetime = lifetime;
        IsAiAnalyzing = true;
        AiAnalysisStatus = "正在生成 AI 应用说明……";
        var items = Applications.ToList();
        var analysisStarted = Stopwatch.GetTimestamp();
        Log.Information("AI analysis started; applications={ApplicationCount}, timeoutSeconds={TimeoutSeconds}, model={Model}",
            items.Count, aiSettings.RequestTimeoutSeconds, aiSettings.Model);
        foreach (var item in items) item.SetAiAnalyzing(true);
        var groups = items.Select(item => item.Model).ToList();
        var progress = new Progress<AiInsightUpdate>(update =>
        {
            if (generation != _scanGeneration || lifetime.IsCancellationRequested) return;
            Applications.FirstOrDefault(item => item.AppKey.Equals(update.AppKey,
                StringComparison.OrdinalIgnoreCase))?.ApplyAiInsight(update.Insight);
        });
        try
        {
            var summary = await _aiCoordinator.AnalyzeAsync(groups, aiSettings, progress, lifetime.Token);
            if (generation != _scanGeneration || lifetime.IsCancellationRequested) return;
            AiAnalysisStatus = summary.FailureKind == AiAdvisorFailureKind.None
                ? $"AI 说明已更新 · 缓存 {summary.CacheHitCount} · 新生成 {summary.RemoteResultCount}"
                : $"{DescribeAiFailure(summary.FailureKind)}，本地推荐不受影响";
            var elapsed = Stopwatch.GetElapsedTime(analysisStarted);
            if (summary.FailureKind == AiAdvisorFailureKind.None)
                Log.Information("AI analysis completed; cacheHits={CacheHits}, remoteResults={RemoteResults}, elapsedMs={ElapsedMs}",
                    summary.CacheHitCount, summary.RemoteResultCount, elapsed.TotalMilliseconds);
            else
                Log.Warning("AI analysis failed; failure={FailureKind}, elapsedMs={ElapsedMs}",
                    summary.FailureKind, elapsed.TotalMilliseconds);
            if (summary.FailureKind != AiAdvisorFailureKind.None)
            {
                foreach (var item in items.Where(item => item.AiInsight is null))
                    item.ClearAiInsight(DescribeAiFailure(summary.FailureKind));
            }
        }
        catch (OperationCanceledException)
        {
            if (generation == _scanGeneration && ReferenceEquals(_aiAnalysisLifetime, lifetime))
                AiAnalysisStatus = "AI 分析已取消";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "AI analysis raised an exception after {ElapsedMs} ms",
                Stopwatch.GetElapsedTime(analysisStarted).TotalMilliseconds);
            if (generation == _scanGeneration && ReferenceEquals(_aiAnalysisLifetime, lifetime))
            {
                AiAnalysisStatus = "AI 分析未完成，本地推荐不受影响";
                foreach (var item in items.Where(item => item.AiInsight is null))
                    item.ClearAiInsight("AI 说明暂未生成");
            }
        }
        finally
        {
            if (ReferenceEquals(_aiAnalysisLifetime, lifetime))
            {
                foreach (var item in items) item.SetAiAnalyzing(false);
                _aiAnalysisLifetime = null;
                IsAiAnalyzing = false;
            }
            lifetime.Dispose();
        }
    }

    private static string DescribeAiFailure(AiAdvisorFailureKind failureKind) => failureKind switch
    {
        AiAdvisorFailureKind.Disabled => "AI 说明未启用",
        AiAdvisorFailureKind.InvalidConfiguration => "配置无效，请填写完整的 Chat Completions 地址",
        AiAdvisorFailureKind.Authentication => "认证失败，请检查 API Key",
        AiAdvisorFailureKind.Timeout => "请求超时，请稍后重试",
        AiAdvisorFailureKind.HttpError => "接口请求失败，请检查完整地址或服务状态",
        AiAdvisorFailureKind.InvalidResponse => "返回格式不兼容，请重新测试连接",
        AiAdvisorFailureKind.ResponseTooLarge => "接口返回内容过大，已停止处理",
        _ => "AI 说明暂未生成"
    };

    private AiAdvisorSettings CurrentAiSettings() =>
        ((_appSettings.AiAdvisor ?? AiAdvisorSettings.Default) with
        {
            Enabled = AiEnabled,
            AutoAnalyzeAfterScan = AiAutoAnalyzeAfterScan
        }).Normalize();

    private bool IsAiConfigurationReady(AiAdvisorSettings settings)
    {
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Model)) return false;
        return _endpointValidator.Validate(settings.EndpointUrl, settings.AllowRemoteEndpoint).IsValid;
    }

    private async Task LoadCachedAiInsightsAsync(IReadOnlyList<ApplicationGroup> groups, int generation)
    {
        try
        {
            var cached = await _aiCoordinator.LoadCachedAsync(groups,
                (_appSettings.AiAdvisor ?? AiAdvisorSettings.Default) with { Enabled = AiEnabled });
            if (generation != _scanGeneration) return;
            foreach (var insight in cached)
                Applications.FirstOrDefault(item => item.AppKey.Equals(insight.AppKey,
                    StringComparison.OrdinalIgnoreCase))?.ApplyAiInsight(insight);
            if (cached.Count > 0) AiAnalysisStatus = $"已加载 {cached.Count} 条 AI 缓存说明";
        }
        catch (Exception)
        {
            if (generation == _scanGeneration) AiAnalysisStatus = "AI 缓存暂不可用，本地推荐不受影响";
        }
    }

    private async Task OpenAiSettingsAsync()
    {
        CancelAiAnalysis();
        await _aiSettingsDialog.ShowAsync();
        _appSettings = await _settingsRepository.GetAsync();
        ApplySettings(_appSettings);
    }

    private async Task ClearAiCacheAsync()
    {
        CancelAiAnalysis();
        await _aiCache.ClearAsync();
        foreach (var item in Applications) item.ClearAiInsight();
        AiAnalysisStatus = "AI 说明缓存已清除";
    }

    private void ApplySettings(AppSettings settings)
    {
        StartWithWindows = settings.StartWithWindows;
        AutoScanOnOpen = settings.AutoScanOnOpen;
        var aiSettings = settings.AiAdvisor ?? AiAdvisorSettings.Default;
        AiEnabled = aiSettings.Enabled;
        AiAutoAnalyzeAfterScan = aiSettings.AutoAnalyzeAfterScan;
        AiAnalysisStatus = AiEnabled ? "AI 说明已启用" : "AI 说明默认关闭";
        OnPropertyChanged(nameof(AiConfigurationStatus));
    }

    private void CancelAiAnalysis()
    {
        var lifetime = _aiAnalysisLifetime;
        _aiAnalysisLifetime = null;
        lifetime?.Cancel();
        foreach (var item in Applications) item.SetAiAnalyzing(false);
        IsAiAnalyzing = false;
    }

    private void NotifySummary()
    {
        OnPropertyChanged(nameof(UserAppCountText));
        OnPropertyChanged(nameof(RecommendedCountText));
        OnPropertyChanged(nameof(ProtectionCountText));
        OnPropertyChanged(nameof(UserAppCount));
        OnPropertyChanged(nameof(RecommendedCount));
        OnPropertyChanged(nameof(ProtectionCount));
        OnPropertyChanged(nameof(HiddenSystemText));
        OnPropertyChanged(nameof(SelectedSummaryText));
        OnPropertyChanged(nameof(CloseSelectedButtonText));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        ScanCommand.NotifyCanExecuteChanged();
        CloseSelectedCommand.NotifyCanExecuteChanged();
        CloseApplicationCommand.NotifyCanExecuteChanged();
        ForceRemainingCommand.NotifyCanExecuteChanged();
        AnalyzeWithAiCommand.NotifyCanExecuteChanged();
        ToggleAiPanelCommand.NotifyCanExecuteChanged();
        ClearAiCacheCommand.NotifyCanExecuteChanged();
    }

    public async ValueTask DisposeAsync()
    {
        _operationNoticeLifetime?.Cancel();
        _operationNoticeLifetime?.Dispose();
        CancelAiAnalysis();
        await _exclusiveScan.DisposeAsync();
    }
}
