namespace TrayTidy.Core;

/// <summary>
/// A deliberately small recommendation model. It answers one question:
/// is this user application currently quiet enough to be worth closing?
/// </summary>
public sealed class RecommendationEngine : IRecommendationEngine
{
    private readonly RecommendationOptions _options;
    private readonly TimeProvider _timeProvider;

    public RecommendationEngine(RecommendationOptions? options = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new RecommendationOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Recommendation Evaluate(ApplicationGroup group)
    {
        var now = _timeProvider.GetUtcNow();
        if (!group.IsSamplingComplete)
            return Recommendation.Pending;

        var wasLastSuccessfullyClosed =
            group.DecisionHistory is { LastClosedAtUtc: { } lastClosed, LastDecisionAtUtc: { } lastDecision } &&
            lastClosed == lastDecision;

        var reasons = new List<string>();
        var blocks = GetBlockingReasons(group, now);
        var confidence = GetConfidence(group);
        var reuseLastSuccessfulChoice = wasLastSuccessfullyClosed &&
                                        !group.IsProtected &&
                                        group.Policy != AppCleanupPolicy.AlwaysKeep &&
                                        group.IsIdentityReliable;
        if (blocks.Count > 0)
            return new Recommendation(0, RecommendationLevel.Protected,
                reuseLastSuccessfulChoice, reasons, blocks, confidence);

        if (group.Policy == AppCleanupPolicy.DefaultClose)
        {
            reasons.Add("你已将它设为优先清理");
            reasons.Add($"当前占用约 {FormatBytes(group.TotalWorkingSetBytes)}");
            return new Recommendation(_options.RecommendedScore, RecommendationLevel.Recommended,
                reuseLastSuccessfulChoice,
                reasons, blocks, confidence);
        }

        var score = 10;
        reasons.Add("短时观察中没有明显活动");

        if (!group.HasVisibleWindow)
        {
            score += 20;
            reasons.Add("当前没有可见窗口");
        }

        if (now - group.EarliestProcessStartUtc >= TimeSpan.FromMinutes(30))
            score += 5;

        if (group.TotalWorkingSetBytes >= 750L * 1024 * 1024) score += 10;
        else if (group.TotalWorkingSetBytes >= 200L * 1024 * 1024) score += 5;
        reasons.Add($"当前占用约 {FormatBytes(group.TotalWorkingSetBytes)}");

        if (group.DecisionHistory is { EffectiveDecisionCount: >= 3 } history)
        {
            var ratio = history.SmoothedCloseRatio;
            if (ratio >= .7) score += 10;
            else if (ratio <= .3) score -= 10;
            reasons.Add($"过去 {history.EffectiveDecisionCount} 次中有 {history.CloseCount} 次选择关闭");
        }

        score += group.Category switch
        {
            AppCategory.Task => -10,
            AppCategory.Communication => -20,
            AppCategory.Resident => -25,
            AppCategory.Unknown => -10,
            _ => 0
        };

        if (wasLastSuccessfullyClosed)
        {
            score = Math.Max(score, _options.RecommendedScore);
            reasons.Insert(0, "上次清理时你选择过关闭");
        }

        var level = score >= _options.RecommendedScore ? RecommendationLevel.Recommended
            : score >= _options.OptionalScore ? RecommendationLevel.Optional
            : RecommendationLevel.NotRecommended;
        return new Recommendation(score, level, reuseLastSuccessfulChoice, reasons, blocks, confidence);
    }

    private List<string> GetBlockingReasons(ApplicationGroup group, DateTimeOffset now)
    {
        var blocks = new List<string>();
        if (group.IsProtected) blocks.Add("系统组件已隐藏并保护");
        if (group.IsCurrentForeground) blocks.Add("当前正在使用");
        if (group.HasActiveChildProcess) blocks.Add("检测到后台任务活动");
        if (group.Policy == AppCleanupPolicy.AlwaysKeep) blocks.Add("已设置为始终保留");
        if (group.Rule.SnoozeUntilUtc is { } snooze && snooze > now)
            blocks.Add($"已临时保留至 {snooze.ToLocalTime():g}");
        if (!group.IsIdentityReliable) blocks.Add("无法可靠识别该应用");
        if (now - group.EarliestProcessStartUtc < _options.StartupProtectionPeriod) blocks.Add("应用刚启动");
        if (group.HasModalWindow) blocks.Add("可能正在等待你的确认");

        var cpuThreshold = Math.Max(_options.MinimumCpuPercent,
            _options.CpuActiveCoreFractionPercent / Math.Max(1, Environment.ProcessorCount));
        if (group.AverageCpuPercent >= cpuThreshold || group.IoBytesPerSecond >= _options.IoActiveBytesPerSecond)
            blocks.Add("正在进行明显的后台活动");
        return blocks.Distinct().ToList();
    }

    private static RecommendationConfidence GetConfidence(ApplicationGroup group)
    {
        if (!group.IsIdentityReliable || !group.IsSamplingComplete ||
            group.GroupingConfidence == RecommendationConfidence.Low)
            return RecommendationConfidence.Low;
        return group.Rule.Policy != AppCleanupPolicy.Ask || group.DecisionHistory?.EffectiveDecisionCount >= 3
            ? RecommendationConfidence.High
            : RecommendationConfidence.Medium;
    }

    private static string FormatBytes(long value) => value >= 1024L * 1024 * 1024
        ? $"{value / (1024d * 1024 * 1024):0.0} GB"
        : $"{Math.Max(0, value) / (1024d * 1024):0} MB";
}
