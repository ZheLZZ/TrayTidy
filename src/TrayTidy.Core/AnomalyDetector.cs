namespace TrayTidy.Core;

/// <summary>
/// Only produces notices that can be acted on from the main application row.
/// No long-term leak or speculative residual-process diagnosis is performed.
/// </summary>
public sealed class AnomalyDetector : IAnomalyDetector
{
    private readonly RecommendationOptions _options;

    public AnomalyDetector(RecommendationOptions? options = null) =>
        _options = options ?? new RecommendationOptions();

    public IReadOnlyList<AppAnomaly> Detect(ApplicationGroup group)
    {
        if (group.IsProtected) return [];
        var result = new List<AppAnomaly>();
        var quiet = group.IsSamplingComplete && group.AverageCpuPercent < _options.MinimumCpuPercent &&
                    group.IoBytesPerSecond < _options.IoActiveBytesPerSecond;

        if (group.RootProcesses.Count > 1 && !group.HasVisibleWindow && quiet)
            result.Add(new AppAnomaly(AnomalyType.DuplicateIdleInstance, "可能有多余实例",
                $"检测到 {group.RootProcesses.Count} 个独立实例，当前都比较空闲。",
                "当前没有可查看的窗口；如确认不再需要，可直接勾选关闭。", RecommendationConfidence.Low));

        var cpuThreshold = Math.Max(_options.MinimumCpuPercent,
            _options.CpuActiveCoreFractionPercent / Math.Max(1, Environment.ProcessorCount));
        if (!group.IsCurrentForeground && (group.AverageCpuPercent >= cpuThreshold ||
                                            group.IoBytesPerSecond >= _options.IoActiveBytesPerSecond))
            result.Add(new AppAnomaly(AnomalyType.CurrentBackgroundHighUsage, "后台活动较高",
                "短时观察中有明显 CPU 或 I/O 活动。",
                group.HasVisibleWindow
                    ? "可点击“查看”切换到窗口确认；不会默认勾选。"
                    : "当前没有可查看的窗口；如确认不再需要，可直接勾选关闭。",
                RecommendationConfidence.Medium));
        return result;
    }
}
