using TrayTidy.Core;

namespace TrayTidy.Core.Tests;

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal static class TestData
{
    internal static readonly DateTimeOffset Now = new(2026, 8, 5, 4, 0, 0, TimeSpan.Zero);

    internal static ProcessSnapshot Process(int pid = 100, string name = "sample", string? path = @"C:\Apps\Sample\sample.exe",
        int? parentId = null, DateTimeOffset? parentStart = null, bool foreground = false, bool visible = false,
        bool protectedProcess = false, int session = 1, int unresponsive = 0) => new()
        {
            Identity = new ProcessIdentity(pid, Now.AddHours(-9).AddMilliseconds(pid)),
            ProcessName = name,
            ParentProcessId = parentId,
            ParentStartTimeUtc = parentStart,
            SessionId = session,
            ExecutablePath = path,
            ProductName = name,
            FileDescription = name,
            CompanyName = "Test Company",
            WorkingSetBytes = 2L * 1024 * 1024 * 1024,
            PrivateMemoryBytes = 1500L * 1024 * 1024,
            TotalProcessorTime = TimeSpan.FromSeconds(2),
            ReadTransferCount = 100,
            WriteTransferCount = 100,
            HasVisibleWindow = visible,
            HasTopLevelWindow = visible,
            IsCurrentForeground = foreground,
            IsCurrentUserSession = session == 1,
            IsSystemProtected = protectedProcess,
            IdentityReadable = path is not null,
            IoCountersAvailable = true,
            ConsecutiveUnresponsiveChecks = unresponsive
        };

    internal static ApplicationGroup Group(AppCategory category = AppCategory.General, AppCleanupPolicy policy = AppCleanupPolicy.Ask,
        bool foreground = false, bool protectedGroup = false, bool activeChild = false,
        bool sampling = true, RecommendationConfidence groupingConfidence = RecommendationConfidence.Medium,
        AppDecisionHistory? history = null, DateTimeOffset? snooze = null,
        bool modal = false, bool identityReliable = true)
    {
        var process = Process(foreground: foreground, protectedProcess: protectedGroup);
        var rule = new AppRule { AppKey = "app", Category = category, Policy = policy, SnoozeUntilUtc = snooze, UpdatedAtUtc = Now };
        return new ApplicationGroup
        {
            AppKey = "app",
            DisplayName = "Sample",
            PrimaryExecutablePath = process.ExecutablePath,
            Processes = [process],
            RootProcesses = [process.Identity],
            TotalWorkingSetBytes = process.WorkingSetBytes,
            TotalPrivateMemoryBytes = process.PrivateMemoryBytes,
            ProcessCount = 1,
            HasVisibleWindow = false,
            IsCurrentForeground = foreground,
            IsProtected = protectedGroup,
            HasActiveChildProcess = activeChild,
            HasModalWindow = modal,
            IsIdentityReliable = identityReliable,
            IsSamplingComplete = sampling,
            EarliestProcessStartUtc = Now.AddHours(-9),
            Category = category,
            Policy = policy,
            Rule = rule,
            DecisionHistory = history,
            GroupingConfidence = groupingConfidence
        };
    }

    internal static Recommendation Evaluate(ApplicationGroup group) =>
        new RecommendationEngine(timeProvider: new FixedTimeProvider(Now)).Evaluate(group);
}
