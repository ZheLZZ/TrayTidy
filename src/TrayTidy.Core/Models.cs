namespace TrayTidy.Core;

public readonly record struct ProcessIdentity(int ProcessId, DateTimeOffset StartTimeUtc);

public sealed record ProcessSnapshot
{
    public required ProcessIdentity Identity { get; init; }
    public required string ProcessName { get; init; }
    public int? ParentProcessId { get; init; }
    public DateTimeOffset? ParentStartTimeUtc { get; init; }
    public int SessionId { get; init; }
    public string? ExecutablePath { get; init; }
    public string? FileDescription { get; init; }
    public string? ProductName { get; init; }
    public string? CompanyName { get; init; }
    public long WorkingSetBytes { get; init; }
    public long PrivateMemoryBytes { get; init; }
    public TimeSpan TotalProcessorTime { get; init; }
    public long ReadTransferCount { get; init; }
    public long WriteTransferCount { get; init; }
    public int HandleCount { get; init; }
    public bool HasExited { get; init; }
    public bool HasVisibleWindow { get; init; }
    public bool HasTopLevelWindow { get; init; }
    public bool HasModalWindow { get; init; }
    public bool IsCurrentForeground { get; init; }
    public bool IsCurrentUserSession { get; init; }
    public bool IsSystemProtected { get; init; }
    public bool IsPackagedApp { get; init; }
    public string? PackageFamilyName { get; init; }
    public bool IdentityReadable { get; init; } = true;
    public bool IoCountersAvailable { get; init; }
    public int ConsecutiveUnresponsiveChecks { get; init; }
}

public sealed record Recommendation(
    int Score,
    RecommendationLevel Level,
    bool IsPreselected,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> BlockingReasons,
    RecommendationConfidence Confidence)
{
    public static Recommendation Pending { get; } = new(0, RecommendationLevel.InsufficientData, false,
        ["正在观察当前活动"], [], RecommendationConfidence.Low);
}

public sealed record AppRule
{
    public required string AppKey { get; init; }
    public string? DisplayNameOverride { get; init; }
    public AppCategory Category { get; init; } = AppCategory.Unknown;
    public AppCleanupPolicy Policy { get; init; } = AppCleanupPolicy.Ask;
    public bool AllowForceKill { get; init; }
    public DateTimeOffset? SnoozeUntilUtc { get; init; }
    public string? ManualGroupId { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
}

public sealed record AppDecisionHistory
{
    public required string AppKey { get; init; }
    public int CloseCount { get; init; }
    public int KeepCount { get; init; }
    public int IgnoredCount { get; init; }
    public DateTimeOffset? LastClosedAtUtc { get; init; }
    public DateTimeOffset? LastKeptAtUtc { get; init; }
    public DateTimeOffset? LastDecisionAtUtc { get; init; }
    public int EffectiveDecisionCount => CloseCount + KeepCount;
    public double SmoothedCloseRatio => (CloseCount + 1d) / (CloseCount + KeepCount + 2d);
}

public sealed record AppAnomaly(
    AnomalyType Type,
    string Title,
    string Evidence,
    string RiskNotice,
    RecommendationConfidence Confidence);

public sealed record ApplicationGroup
{
    public required string AppKey { get; init; }
    public required string DisplayName { get; init; }
    public string? CompanyName { get; init; }
    public string? PrimaryExecutablePath { get; init; }
    public string? PackageFamilyName { get; init; }
    public required IReadOnlyList<ProcessSnapshot> Processes { get; init; }
    public required IReadOnlyList<ProcessIdentity> RootProcesses { get; init; }
    public long TotalWorkingSetBytes { get; init; }
    public long TotalPrivateMemoryBytes { get; init; }
    public double CurrentCpuPercent { get; init; }
    public double AverageCpuPercent { get; init; }
    public double IoBytesPerSecond { get; init; }
    public int ProcessCount { get; init; }
    public bool HasVisibleWindow { get; init; }
    public bool IsCurrentForeground { get; init; }
    public bool IsProtected { get; init; }
    public bool HasActiveChildProcess { get; init; }
    public bool HasModalWindow { get; init; }
    public bool HasOrphanedRoot { get; init; }
    public bool IsIdentityReliable { get; init; }
    public bool IsSamplingComplete { get; init; }
    public DateTimeOffset EarliestProcessStartUtc { get; init; }
    public AppCategory Category { get; init; }
    public AppCleanupPolicy Policy { get; init; }
    public required AppRule Rule { get; init; }
    public AppDecisionHistory? DecisionHistory { get; init; }
    public Recommendation Recommendation { get; init; } = Recommendation.Pending;
    public IReadOnlyList<AppAnomaly> Anomalies { get; init; } = [];
    public RecommendationConfidence GroupingConfidence { get; init; } = RecommendationConfidence.Medium;
}

public sealed record RecommendationOptions
{
    public double MinimumCpuPercent { get; init; } = 0.5;
    public double CpuActiveCoreFractionPercent { get; init; } = 25;
    public double IoActiveBytesPerSecond { get; init; } = 512 * 1024;
    public int MinimumConsecutiveActiveSamples { get; init; } = 2;
    public TimeSpan StartupProtectionPeriod { get; init; } = TimeSpan.FromSeconds(45);
    public int RecommendedScore { get; init; } = 40;
    public int OptionalScore { get; init; } = 20;
}

public sealed record AppSettings
{
    public bool StartWithWindows { get; init; }
    public bool AutoScanOnOpen { get; init; } = true;
    public int SamplingDurationSeconds { get; init; } = 2;
    public AiAdvisorSettings AiAdvisor { get; init; } = AiAdvisorSettings.Default;

    public static AppSettings Default { get; } = new();
}

public sealed record AiAdvisorSettings
{
    public const int CurrentRequestPolicyVersion = 2;

    public bool Enabled { get; init; }
    public string EndpointUrl { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public bool AutoAnalyzeAfterScan { get; init; }
    public bool AllowRemoteEndpoint { get; init; }
    public int RequestTimeoutSeconds { get; init; } = 180;
    public int CacheTtlDays { get; init; } = 14;
    public int RequestPolicyVersion { get; init; }

    public static AiAdvisorSettings Default { get; } = new()
    {
        RequestPolicyVersion = CurrentRequestPolicyVersion
    };

    public AiAdvisorSettings Normalize()
    {
        var usesLegacyRequestPolicy = RequestPolicyVersion < CurrentRequestPolicyVersion &&
                                      RequestTimeoutSeconds is 30 or 90;
        return this with
        {
            EndpointUrl = (EndpointUrl ?? string.Empty).Trim(),
            Model = (Model ?? string.Empty).Trim(),
            RequestTimeoutSeconds = usesLegacyRequestPolicy
                ? 180
                : Math.Clamp(RequestTimeoutSeconds, 5, 300),
            CacheTtlDays = Math.Clamp(CacheTtlDays, 1, 90),
            RequestPolicyVersion = CurrentRequestPolicyVersion
        };
    }
}

public sealed record AiApplicationDescriptor
{
    public required string RequestId { get; init; }
    public required string DisplayName { get; init; }
    public required string ExecutableFileName { get; init; }
    public required IReadOnlyList<string> ProcessFileNames { get; init; }
    public string? ProductName { get; init; }
    public string? FileDescription { get; init; }
    public string? CompanyName { get; init; }
    public string? PackageFamilyName { get; init; }
    public int ProcessCount { get; init; }
    public required string MemoryBucket { get; init; }
    public bool CpuActive { get; init; }
    public bool IoActive { get; init; }
    public bool HasVisibleWindow { get; init; }
    public bool IsForeground { get; init; }
    public bool HasModalWindow { get; init; }
    public bool HasActiveChildProcess { get; init; }
    public required string AgeBucket { get; init; }
    public required string LocalRecommendationLevel { get; init; }
    public int CloseCount { get; init; }
    public int KeepCount { get; init; }
}

public sealed record AiApplicationRequest(string AppKey, AiApplicationDescriptor Descriptor);

public sealed record AiApplicationInsight
{
    public required string AppKey { get; init; }
    public required string IdentifiedName { get; init; }
    public required string Description { get; init; }
    public AiAdviceKind Advice { get; init; }
    public required string AdviceText { get; init; }
    public RecommendationConfidence Confidence { get; init; }
    public IReadOnlyList<string> Cautions { get; init; } = [];
    public DateTimeOffset GeneratedAtUtc { get; init; }
    public bool FromCache { get; init; }
    public required string ProviderFingerprint { get; init; }
}

public sealed record AiAdvisorResult(
    IReadOnlyList<AiApplicationInsight> Insights,
    AiAdvisorFailureKind FailureKind = AiAdvisorFailureKind.None,
    int? HttpStatusCode = null);

public sealed record AiInsightCacheEntry(
    string CacheKey,
    string AppKey,
    string ProviderFingerprint,
    AiApplicationInsight Insight,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc);

public sealed record AiInsightUpdate(string AppKey, AiApplicationInsight Insight);

public sealed record AiAnalysisSummary(
    int CacheHitCount,
    int RemoteResultCount,
    AiAdvisorFailureKind FailureKind = AiAdvisorFailureKind.None);

public sealed record CleanupHistoryEntry(
    long Id,
    string SessionId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string AppKey,
    string DisplayName,
    CleanupAction Action,
    TerminationResultCode ResultCode,
    long BeforeWorkingSetBytes,
    string? ErrorSummary);

public sealed record TerminationResult(TerminationResultCode Code, string Message, IReadOnlyList<ProcessIdentity>? RemainingProcesses = null)
{
    public bool IsSuccess => Code is TerminationResultCode.Success or TerminationResultCode.AlreadyExited;
}

public sealed record ManualGroupEntry(string ManualGroupId, string AppKey, string ExecutableIdentity, DateTimeOffset CreatedAtUtc);

public sealed record ScanProgress(ScanPhase Phase, string Message, IReadOnlyList<ApplicationGroup>? PreliminaryGroups = null);

public sealed record ScanResult(IReadOnlyList<ApplicationGroup> Applications, DateTimeOffset CompletedAtUtc);
