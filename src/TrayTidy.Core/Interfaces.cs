namespace TrayTidy.Core;

public interface IProcessSnapshotProvider
{
    Task<IReadOnlyList<ProcessSnapshot>> CaptureAsync(CancellationToken cancellationToken = default);
}

public interface IProcessActivitySampler
{
    Task<IReadOnlyList<ApplicationGroup>> SampleAsync(
        IReadOnlyList<ApplicationGroup> initialGroups,
        TimeSpan duration,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface IApplicationGrouper
{
    IReadOnlyList<ApplicationGroup> Group(
        IReadOnlyList<ProcessSnapshot> processes,
        IReadOnlyDictionary<string, AppRule>? rules = null,
        IReadOnlyDictionary<string, AppDecisionHistory>? history = null);
}

public interface IForegroundWindowProvider { int? GetForegroundProcessId(); }

public interface IRecommendationEngine { Recommendation Evaluate(ApplicationGroup group); }
public interface IAnomalyDetector { IReadOnlyList<AppAnomaly> Detect(ApplicationGroup group); }
public interface IApplicationActivationService { bool TryActivate(ApplicationGroup application); }

public interface IApplicationTerminationService
{
    Task<TerminationResult> TerminateAsync(ApplicationGroup application, TerminationMode mode, CancellationToken cancellationToken = default);
}

public interface IElevatedTerminationService
{
    Task<TerminationResult> TerminateAsAdministratorAsync(
        ApplicationGroup application,
        CancellationToken cancellationToken = default);
}

public interface ISystemProcessGuard
{
    string? GetProtectionReason(ProcessSnapshot process);
}

public interface IApplicationIconProvider { byte[]? TryGetIconPng(string? executablePath); }

public interface IAppRuleRepository
{
    Task<IReadOnlyDictionary<string, AppRule>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<AppRule?> GetAsync(string appKey, CancellationToken cancellationToken = default);
    Task UpsertAsync(AppRule rule, CancellationToken cancellationToken = default);
    Task DeleteAsync(string appKey, CancellationToken cancellationToken = default);
}

public interface IAppDecisionHistoryRepository
{
    Task<IReadOnlyDictionary<string, AppDecisionHistory>> GetAllAsync(CancellationToken cancellationToken = default);
    Task RecordAsync(string appKey, UserDecision decision, DateTimeOffset atUtc, CancellationToken cancellationToken = default);
    Task ClearAsync(string appKey, CancellationToken cancellationToken = default);
}

public interface ICleanupHistoryRepository
{
    Task AddAsync(CleanupHistoryEntry entry, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CleanupHistoryEntry>> GetRecentAsync(int limit, CancellationToken cancellationToken = default);
    Task DeleteOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public interface IManualGroupRepository
{
    Task<IReadOnlyList<ManualGroupEntry>> GetAllAsync(CancellationToken cancellationToken = default);
    Task ReplaceAsync(string manualGroupId, IReadOnlyCollection<ManualGroupEntry> entries, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public interface ISettingsRepository
{
    Task<AppSettings> GetAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}

public interface IStartupRegistrationService
{
    bool IsRegistered();
    void SetRegistered(bool enabled, string executablePath);
}

public interface ISingleInstanceService : IAsyncDisposable
{
    bool TryAcquire();
    event EventHandler? ActivationRequested;
    Task NotifyExistingAsync(CancellationToken cancellationToken = default);
    Task RunListenerAsync(CancellationToken cancellationToken = default);
}

public interface IOnDemandScanService
{
    Task<ScanResult> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);
}
