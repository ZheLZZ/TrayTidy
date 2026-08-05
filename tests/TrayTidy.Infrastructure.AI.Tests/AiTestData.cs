using TrayTidy.Core;

namespace TrayTidy.Infrastructure.AI.Tests;

internal static class AiTestData
{
    internal static readonly DateTimeOffset Now = new(2026, 8, 5, 8, 0, 0, TimeSpan.Zero);

    internal static ApplicationGroup Group(
        bool foreground = false,
        bool modal = false,
        bool activeChild = false,
        bool identityReliable = true,
        bool protectedGroup = false,
        AppCleanupPolicy policy = AppCleanupPolicy.Ask,
        Recommendation? recommendation = null,
        IReadOnlyList<ProcessSnapshot>? processes = null)
    {
        processes ??=
        [
            new ProcessSnapshot
            {
                Identity = new ProcessIdentity(4321, Now.AddHours(-2)),
                ProcessName = "sample",
                SessionId = 1,
                ExecutablePath = @"C:\Users\zzlqx\Apps\Sample\sample.exe",
                ProductName = "Sample Product",
                FileDescription = "Sample application",
                CompanyName = "Sample Company",
                WorkingSetBytes = 300L * 1024 * 1024,
                IsCurrentUserSession = true,
                IdentityReadable = identityReliable
            }
        ];
        var rule = new AppRule
        {
            AppKey = "path:C:/Users/zzlqx/Apps/Sample/sample.exe",
            Policy = policy,
            UpdatedAtUtc = Now
        };
        return new ApplicationGroup
        {
            AppKey = rule.AppKey,
            DisplayName = "Sample",
            CompanyName = "Sample Company",
            PrimaryExecutablePath = processes[0].ExecutablePath,
            Processes = processes,
            RootProcesses = [processes[0].Identity],
            TotalWorkingSetBytes = processes.Sum(item => item.WorkingSetBytes),
            ProcessCount = processes.Count,
            HasVisibleWindow = processes.Any(item => item.HasVisibleWindow),
            IsCurrentForeground = foreground,
            HasModalWindow = modal,
            HasActiveChildProcess = activeChild,
            IsProtected = protectedGroup,
            IsIdentityReliable = identityReliable,
            IsSamplingComplete = true,
            EarliestProcessStartUtc = Now.AddHours(-2),
            Rule = rule,
            Policy = policy,
            Recommendation = recommendation ?? new Recommendation(30, RecommendationLevel.Optional, false, [], [], RecommendationConfidence.Medium)
        };
    }

    internal static AiApplicationInsight Insight(AiAdviceKind advice = AiAdviceKind.CloseIfUnused) => new()
    {
        AppKey = "path:C:/Users/zzlqx/Apps/Sample/sample.exe",
        IdentifiedName = "Sample",
        Description = "示例应用。",
        Advice = advice,
        AdviceText = "如果当前不再使用，可以考虑关闭。",
        Confidence = RecommendationConfidence.Medium,
        Cautions = ["先确认是否仍需使用"],
        GeneratedAtUtc = Now,
        ProviderFingerprint = new string('a', 64)
    };
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
