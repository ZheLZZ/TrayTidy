using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrayTidy.Core;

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
        RecommendationOptions recommendationOptions)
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
            if (SetProperty(ref _isOperationBusy, value))
                ForceRemainingCommand.NotifyCanExecuteChanged();
        }
    }

    public bool CanForceRemaining
    {
        get => _canForceRemaining;
        private set
        {
            if (SetProperty(ref _canForceRemaining, value))
                ForceRemainingCommand.NotifyCanExecuteChanged();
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
        var settings = await _settingsRepository.GetAsync();
        StartWithWindows = settings.StartWithWindows;
        AutoScanOnOpen = settings.AutoScanOnOpen;
        await _cleanup.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-30));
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
        IsScanning = true;
        ScanStatus = "正在查找用户应用……";
        OnPropertyChanged(nameof(EmptyStateText));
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
        var result = await _termination.TerminateAsync(model, mode);
        if (mode == TerminationMode.ForceTree && result.Code == TerminationResultCode.AccessDenied)
        {
            OperationMessage = $"{displayName} 需要管理员权限，正在等待 Windows 确认……";
            result = await _elevatedTermination.TerminateAsAdministratorAsync(model);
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
        var settings = new AppSettings
        {
            StartWithWindows = StartWithWindows,
            AutoScanOnOpen = AutoScanOnOpen,
            SamplingDurationSeconds = 2
        };
        await _settingsRepository.SaveAsync(settings);
        _startup.SetRegistered(settings.StartWithWindows, Environment.ProcessPath!);
        ScanStatus = "设置已保存";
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
    }

    public async ValueTask DisposeAsync()
    {
        _operationNoticeLifetime?.Cancel();
        _operationNoticeLifetime?.Dispose();
        await _exclusiveScan.DisposeAsync();
    }
}
