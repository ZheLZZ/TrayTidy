using TrayTidy.App.ViewModels;
using TrayTidy.Core;
using TrayTidy.Infrastructure.AI;

namespace TrayTidy.Windows.IntegrationTests;

public sealed class MainViewModelAiTests
{
    [Fact]
    public void Applying_ai_insight_does_not_change_selection_recommendation_or_rule()
    {
        var group = Group();
        var item = new ApplicationItemViewModel(group, new NullIcons());
        item.IsSelected = true;
        var recommendation = item.Model.Recommendation;
        var rule = item.Model.Rule;

        item.ApplyAiInsight(Insight());

        Assert.True(item.IsSelected);
        Assert.Same(recommendation, item.Model.Recommendation);
        Assert.Same(rule, item.Model.Rule);
        Assert.Equal(AiAdviceKind.Unknown, item.AiInsight!.Advice);
        Assert.False(item.IsAiInsightVisible);
        item.SetAiPanelOpen(true);
        Assert.True(item.IsAiInsightVisible);
    }

    [Fact]
    public async Task Disabled_ai_does_not_call_coordinator()
    {
        var coordinator = new FakeAiCoordinator();
        var dialog = new FakeDialog();
        await using var viewModel = CreateViewModel(coordinator, dialog, AppSettings.Default);
        await viewModel.InitializeAsync(startScan: true);

        await viewModel.AnalyzeWithAiCommand.ExecuteAsync(null);

        Assert.Equal(0, coordinator.AnalyzeCalls);
        Assert.Equal(1, dialog.ShowCalls);
        Assert.Single(viewModel.Applications);
        Assert.False(viewModel.IsAiPanelOpen);
    }

    [Fact]
    public async Task Ai_failure_keeps_local_list_selection_and_recommendation()
    {
        var settings = EnabledSettings();
        var coordinator = new FakeAiCoordinator
        {
            AnalyzeResult = new AiAnalysisSummary(0, 0, AiAdvisorFailureKind.HttpError)
        };
        await using var viewModel = CreateViewModel(coordinator, new FakeDialog(), settings);
        await viewModel.InitializeAsync(startScan: true);
        var item = Assert.Single(viewModel.Applications);
        item.IsSelected = true;
        var recommendation = item.Model.Recommendation;
        var rule = item.Model.Rule;

        await viewModel.AnalyzeWithAiCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Applications);
        Assert.True(item.IsSelected);
        Assert.Same(recommendation, item.Model.Recommendation);
        Assert.Same(rule, item.Model.Rule);
        Assert.Contains("完整地址", item.AiInsightText, StringComparison.Ordinal);
        Assert.Contains("接口请求失败", viewModel.AiAnalysisStatus, StringComparison.Ordinal);
        Assert.Contains("本地推荐不受影响", viewModel.AiAnalysisStatus, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Opening_ai_panel_uses_cached_insight_without_remote_result()
    {
        var coordinator = new FakeAiCoordinator
        {
            Cached = [Insight() with { FromCache = true }],
            AnalyzeResult = new AiAnalysisSummary(1, 0)
        };
        await using var viewModel = CreateViewModel(coordinator, new FakeDialog(), EnabledSettings());

        await viewModel.InitializeAsync(startScan: true);
        Assert.False(viewModel.IsAiPanelOpen);
        Assert.Equal(0, coordinator.AnalyzeCalls);

        await viewModel.ToggleAiPanelCommand.ExecuteAsync(null);
        await Task.Delay(50);

        var item = Assert.Single(viewModel.Applications);
        Assert.NotNull(item.AiInsight);
        Assert.True(item.AiInsight!.FromCache);
        Assert.True(item.IsAiInsightVisible);
        Assert.True(viewModel.IsAiPanelOpen);
        Assert.Equal(0, coordinator.CacheCalls);
        Assert.Equal(1, coordinator.AnalyzeCalls);
    }

    [Fact]
    public async Task Closing_ai_panel_collapses_rows_without_deleting_insights()
    {
        await using var viewModel = CreateViewModel(
            new FakeAiCoordinator(), new FakeDialog(), EnabledSettings());
        await viewModel.InitializeAsync(startScan: true);

        await viewModel.ToggleAiPanelCommand.ExecuteAsync(null);
        await Task.Delay(50);
        var item = Assert.Single(viewModel.Applications);
        Assert.True(item.IsAiInsightVisible);
        Assert.NotNull(item.AiInsight);

        await viewModel.ToggleAiPanelCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsAiPanelOpen);
        Assert.False(item.IsAiInsightVisible);
        Assert.NotNull(item.AiInsight);
        Assert.Equal("AI 说明已收起", viewModel.AiAnalysisStatus);
    }

    [Fact]
    public async Task Closing_ai_panel_cancels_pending_refresh_without_late_reopen()
    {
        var coordinator = new FakeAiCoordinator { WaitForRelease = true };
        await using var viewModel = CreateViewModel(coordinator, new FakeDialog(), EnabledSettings());
        await viewModel.InitializeAsync(startScan: true);

        var opening = viewModel.ToggleAiPanelCommand.ExecuteAsync(null);
        await coordinator.AnalysisStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(viewModel.IsAiPanelOpen);

        await viewModel.ToggleAiPanelCommand.ExecuteAsync(null);
        coordinator.Release.TrySetResult();
        await opening;

        Assert.False(viewModel.IsAiPanelOpen);
        Assert.Equal("AI 说明已收起", viewModel.AiAnalysisStatus);
        Assert.All(viewModel.Applications, item => Assert.False(item.IsAiInsightVisible));
    }

    [Fact]
    public async Task New_scan_discards_late_ai_result_from_old_generation()
    {
        var coordinator = new FakeAiCoordinator { WaitForRelease = true };
        await using var viewModel = CreateViewModel(coordinator, new FakeDialog(), EnabledSettings());
        await viewModel.InitializeAsync(startScan: true);
        var analysis = viewModel.AnalyzeWithAiCommand.ExecuteAsync(null);
        await coordinator.AnalysisStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await viewModel.RequestScanAsync();
        coordinator.Release.TrySetResult();
        await analysis;
        await Task.Delay(50);

        Assert.All(viewModel.Applications, item => Assert.Null(item.AiInsight));
    }

    [Fact]
    public void Auto_analysis_is_disabled_by_default() =>
        Assert.False(AiAdvisorSettings.Default.AutoAnalyzeAfterScan);

    [Fact]
    public async Task Unexpected_termination_exception_is_reported_without_escaping_the_command()
    {
        await using var viewModel = CreateViewModel(
            new FakeAiCoordinator(), new FakeDialog(), AppSettings.Default,
            new ThrowingTermination());
        await viewModel.InitializeAsync(startScan: true);
        var item = Assert.Single(viewModel.Applications);

        await viewModel.CloseApplicationCommand.ExecuteAsync(item);

        Assert.True(viewModel.IsOperationVisible);
        Assert.False(viewModel.IsOperationBusy);
        Assert.False(viewModel.CanForceRemaining);
        Assert.Contains("意外错误", viewModel.OperationMessage, StringComparison.Ordinal);
    }

    private static MainViewModel CreateViewModel(
        FakeAiCoordinator coordinator,
        FakeDialog dialog,
        AppSettings settings,
        IApplicationTerminationService? termination = null) => new(
        new FakeScanner(),
        termination ?? new FakeTermination(),
        new FakeElevatedTermination(),
        new FakeActivation(),
        new FakeRules(),
        new FakeDecisions(),
        new FakeCleanup(),
        new FakeSettings(settings),
        new FakeStartup(),
        new NullIcons(),
        new RecommendationOptions(),
        coordinator,
        new FakeCache(),
        dialog,
        new EndpointValidator());

    private static AppSettings EnabledSettings() => AppSettings.Default with
    {
        AiAdvisor = new AiAdvisorSettings
        {
            Enabled = true,
            EndpointUrl = "http://localhost:11434/v1/chat/completions",
            Model = "local-model"
        }
    };

    private static ApplicationGroup Group()
    {
        var started = DateTimeOffset.UtcNow.AddHours(-2);
        var process = new ProcessSnapshot
        {
            Identity = new ProcessIdentity(900001, started),
            ProcessName = "sample",
            SessionId = 1,
            ExecutablePath = @"C:\Apps\Sample\sample.exe",
            WorkingSetBytes = 300 * 1024 * 1024,
            IdentityReadable = true
        };
        var rule = new AppRule { AppKey = "app", UpdatedAtUtc = started };
        return new ApplicationGroup
        {
            AppKey = "app",
            DisplayName = "Sample",
            PrimaryExecutablePath = process.ExecutablePath,
            Processes = [process],
            RootProcesses = [process.Identity],
            TotalWorkingSetBytes = process.WorkingSetBytes,
            ProcessCount = 1,
            IsIdentityReliable = true,
            IsSamplingComplete = true,
            EarliestProcessStartUtc = started,
            Policy = AppCleanupPolicy.Ask,
            Rule = rule,
            Recommendation = new Recommendation(40, RecommendationLevel.Recommended, false,
                ["短时观察中没有明显活动"], [], RecommendationConfidence.Medium)
        };
    }

    private static AiApplicationInsight Insight() => new()
    {
        AppKey = "app",
        IdentifiedName = "Sample",
        Description = "示例应用。",
        Advice = AiAdviceKind.Unknown,
        AdviceText = "如果无法确认用途，建议继续保留。",
        Confidence = RecommendationConfidence.Low,
        Cautions = [],
        GeneratedAtUtc = DateTimeOffset.UtcNow,
        ProviderFingerprint = "provider"
    };

    private sealed class FakeAiCoordinator : IAiAnalysisCoordinator
    {
        public IReadOnlyList<AiApplicationInsight> Cached { get; init; } = [];
        public AiAnalysisSummary AnalyzeResult { get; init; } = new(0, 1);
        public bool WaitForRelease { get; init; }
        public int CacheCalls { get; private set; }
        public int AnalyzeCalls { get; private set; }
        public TaskCompletionSource AnalysisStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<AiApplicationInsight>> LoadCachedAsync(
            IReadOnlyList<ApplicationGroup> applications,
            AiAdvisorSettings settings,
            CancellationToken cancellationToken = default)
        {
            CacheCalls++;
            return Task.FromResult(Cached);
        }

        public async Task<AiAnalysisSummary> AnalyzeAsync(
            IReadOnlyList<ApplicationGroup> applications,
            AiAdvisorSettings settings,
            IProgress<AiInsightUpdate>? progress = null,
            CancellationToken cancellationToken = default)
        {
            AnalyzeCalls++;
            AnalysisStarted.TrySetResult();
            if (WaitForRelease) await Release.Task;
            if (AnalyzeResult.FailureKind == AiAdvisorFailureKind.None)
            {
                var insights = Cached.Count > 0 ? Cached : [Insight()];
                foreach (var insight in insights)
                    progress?.Report(new AiInsightUpdate(insight.AppKey, insight));
            }
            await Task.Delay(20);
            return AnalyzeResult;
        }
    }

    private sealed class FakeDialog : IAiSettingsDialogService
    {
        public int ShowCalls { get; private set; }
        public Task ShowAsync() { ShowCalls++; return Task.CompletedTask; }
    }

    private sealed class FakeScanner : IOnDemandScanService
    {
        public Task<ScanResult> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScanResult([Group()], DateTimeOffset.UtcNow));
    }

    private sealed class FakeSettings(AppSettings settings) : ISettingsRepository
    {
        private AppSettings _settings = settings;
        public Task<AppSettings> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(_settings);
        public Task SaveAsync(AppSettings value, CancellationToken cancellationToken = default) { _settings = value; return Task.CompletedTask; }
    }

    private sealed class FakeRules : IAppRuleRepository
    {
        public Task<IReadOnlyDictionary<string, AppRule>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, AppRule>>(new Dictionary<string, AppRule>());
        public Task<AppRule?> GetAsync(string appKey, CancellationToken cancellationToken = default) => Task.FromResult<AppRule?>(null);
        public Task UpsertAsync(AppRule rule, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string appKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeDecisions : IAppDecisionHistoryRepository
    {
        public Task<IReadOnlyDictionary<string, AppDecisionHistory>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, AppDecisionHistory>>(new Dictionary<string, AppDecisionHistory>());
        public Task RecordAsync(string appKey, UserDecision decision, DateTimeOffset atUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearAsync(string appKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeCleanup : ICleanupHistoryRepository
    {
        public Task AddAsync(CleanupHistoryEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<CleanupHistoryEntry>> GetRecentAsync(int limit, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CleanupHistoryEntry>>([]);
        public Task DeleteOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeCache : IAiInsightCacheRepository
    {
        public Task<AiInsightCacheEntry?> GetAsync(string cacheKey, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) => Task.FromResult<AiInsightCacheEntry?>(null);
        public Task UpsertAsync(AiInsightCacheEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteExpiredAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeTermination : IApplicationTerminationService
    {
        public Task<TerminationResult> TerminateAsync(ApplicationGroup application, TerminationMode mode, CancellationToken cancellationToken = default) =>
            Task.FromResult(new TerminationResult(TerminationResultCode.Success, "ok"));
    }

    private sealed class ThrowingTermination : IApplicationTerminationService
    {
        public Task<TerminationResult> TerminateAsync(ApplicationGroup application, TerminationMode mode,
            CancellationToken cancellationToken = default) =>
            Task.FromException<TerminationResult>(new AggregateException(
                new System.ComponentModel.Win32Exception(5, "Access is denied.")));
    }

    private sealed class FakeElevatedTermination : IElevatedTerminationService
    {
        public Task<TerminationResult> TerminateAsAdministratorAsync(ApplicationGroup application, CancellationToken cancellationToken = default) =>
            Task.FromResult(new TerminationResult(TerminationResultCode.Success, "ok"));
    }

    private sealed class FakeActivation : IApplicationActivationService { public bool TryActivate(ApplicationGroup application) => false; }
    private sealed class NullIcons : IApplicationIconProvider { public byte[]? TryGetIconPng(string? executablePath) => null; }
    private sealed class FakeStartup : IStartupRegistrationService
    {
        public bool IsRegistered() => false;
        public void SetRegistered(bool enabled, string executablePath) { }
    }
}
