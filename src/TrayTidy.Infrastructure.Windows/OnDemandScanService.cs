using TrayTidy.Core;

namespace TrayTidy.Infrastructure.Windows;

public sealed class OnDemandScanService : IOnDemandScanService
{
    private readonly IProcessSnapshotProvider _snapshots;
    private readonly IProcessActivitySampler _sampler;
    private readonly IApplicationGrouper _grouper;
    private readonly IRecommendationEngine _recommendations;
    private readonly IAnomalyDetector _anomalies;
    private readonly IAppRuleRepository _rules;
    private readonly IAppDecisionHistoryRepository _history;
    private readonly ISettingsRepository _settings;

    public OnDemandScanService(IProcessSnapshotProvider snapshots, IProcessActivitySampler sampler,
        IApplicationGrouper grouper, IRecommendationEngine recommendations, IAnomalyDetector anomalies,
        IAppRuleRepository rules, IAppDecisionHistoryRepository history, ISettingsRepository settings)
    {
        _snapshots = snapshots;
        _sampler = sampler;
        _grouper = grouper;
        _recommendations = recommendations;
        _anomalies = anomalies;
        _rules = rules;
        _history = history;
        _settings = settings;
    }

    public async Task<ScanResult> ScanAsync(IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(new ScanProgress(ScanPhase.Starting, "正在查找用户应用……"));
        var rulesTask = _rules.GetAllAsync(cancellationToken);
        var historyTask = _history.GetAllAsync(cancellationToken);
        var settingsTask = _settings.GetAsync(cancellationToken);
        var processes = await _snapshots.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var rules = await rulesTask.ConfigureAwait(false);
        var history = await historyTask.ConfigureAwait(false);
        var settings = await settingsTask.ConfigureAwait(false);
        var groups = _grouper.Group(processes, rules, history);
        progress?.Report(new ScanProgress(ScanPhase.SnapshotComplete,
            "应用列表已显示，正在快速观察活动……", groups));

        var seconds = Math.Clamp(settings.SamplingDurationSeconds, 1, 3);
        groups = await _sampler.SampleAsync(groups, TimeSpan.FromSeconds(seconds), progress, cancellationToken)
            .ConfigureAwait(false);

        var final = groups.Select(group =>
        {
            var recommendation = _recommendations.Evaluate(group);
            var anomalies = _anomalies.Detect(group);
            return group with { Recommendation = recommendation, Anomalies = anomalies };
        }).OrderBy(g => g.IsProtected)
          .ThenByDescending(g => g.Recommendation.IsPreselected)
          .ThenByDescending(g => g.Recommendation.Score)
          .ThenByDescending(g => g.TotalWorkingSetBytes)
          .ToList();
        progress?.Report(new ScanProgress(ScanPhase.Complete, "扫描完成"));
        return new ScanResult(final, DateTimeOffset.UtcNow);
    }
}
