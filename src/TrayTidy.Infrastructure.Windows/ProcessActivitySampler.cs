using TrayTidy.Core;

namespace TrayTidy.Infrastructure.Windows;

public sealed class ProcessActivitySampler : IProcessActivitySampler
{
    private readonly IProcessSnapshotProvider _provider;
    private readonly IApplicationGrouper _grouper;
    private readonly RecommendationOptions _options;

    public ProcessActivitySampler(IProcessSnapshotProvider provider, IApplicationGrouper grouper, RecommendationOptions options)
    {
        _provider = provider;
        _grouper = grouper;
        _options = options;
    }

    public async Task<IReadOnlyList<ApplicationGroup>> SampleAsync(
        IReadOnlyList<ApplicationGroup> initialGroups,
        TimeSpan duration,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        duration = TimeSpan.FromSeconds(Math.Clamp(duration.TotalSeconds, 1, 10));
        var first = initialGroups.SelectMany(g => g.Processes).DistinctBy(p => p.Identity).ToList();
        var samples = new List<(DateTimeOffset At, IReadOnlyList<ProcessSnapshot> Processes)>
        {
            (DateTimeOffset.UtcNow, first)
        };
        var firstDelay = TimeSpan.FromMilliseconds(duration.TotalMilliseconds * 3d / 7d);
        var secondDelay = duration - firstDelay;
        await Task.Delay(firstDelay, cancellationToken).ConfigureAwait(false);
        progress?.Report(new ScanProgress(ScanPhase.Sampling, "正在观察当前 CPU 和磁盘活动……"));
        samples.Add((DateTimeOffset.UtcNow, await _provider.CaptureAsync(cancellationToken).ConfigureAwait(false)));
        await Task.Delay(secondDelay, cancellationToken).ConfigureAwait(false);
        samples.Add((DateTimeOffset.UtcNow, await _provider.CaptureAsync(cancellationToken).ConfigureAwait(false)));

        var rules = initialGroups.ToDictionary(g => g.AppKey, g => g.Rule, StringComparer.OrdinalIgnoreCase);
        var history = initialGroups.Where(g => g.DecisionHistory is not null)
            .ToDictionary(g => g.AppKey, g => g.DecisionHistory!, StringComparer.OrdinalIgnoreCase);
        var groups = _grouper.Group(samples[^1].Processes, rules, history).ToList();

        for (var groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            var group = groups[groupIndex];
            var ids = group.Processes.Select(p => p.Identity).ToHashSet();
            var cpuValues = new List<double>();
            var ioValues = new List<double>();
            var processConsecutive = new Dictionary<ProcessIdentity, int>();

            for (var interval = 1; interval < samples.Count; interval++)
            {
                var before = samples[interval - 1]; var after = samples[interval];
                var seconds = Math.Max(.05, (after.At - before.At).TotalSeconds);
                var beforeById = before.Processes.Where(p => ids.Contains(p.Identity)).ToDictionary(p => p.Identity);
                var afterById = after.Processes.Where(p => ids.Contains(p.Identity)).ToDictionary(p => p.Identity);
                double cpu = 0; double io = 0;
                foreach (var identity in beforeById.Keys.Intersect(afterById.Keys))
                {
                    var oldValue = beforeById[identity]; var newValue = afterById[identity];
                    var processCpu = Math.Max(0, (newValue.TotalProcessorTime - oldValue.TotalProcessorTime).TotalSeconds) /
                                     seconds / Math.Max(1, Environment.ProcessorCount) * 100;
                    var processIo = Math.Max(0, (newValue.ReadTransferCount + newValue.WriteTransferCount) -
                                                (oldValue.ReadTransferCount + oldValue.WriteTransferCount)) / seconds;
                    cpu += processCpu; io += processIo;
                    var active = processCpu >= DynamicCpuThreshold || processIo >= _options.IoActiveBytesPerSecond;
                    processConsecutive[identity] = active ? processConsecutive.GetValueOrDefault(identity) + 1 : 0;
                }
                cpuValues.Add(cpu); ioValues.Add(io);
            }

            groups[groupIndex] = group with
            {
                CurrentCpuPercent = cpuValues.LastOrDefault(),
                AverageCpuPercent = cpuValues.Count == 0 ? 0 : cpuValues.Average(),
                IoBytesPerSecond = ioValues.Count == 0 ? 0 : ioValues.Average(),
                HasActiveChildProcess = processConsecutive.Any(p => p.Value >= _options.MinimumConsecutiveActiveSamples &&
                    !group.RootProcesses.Contains(p.Key)),
                IsSamplingComplete = cpuValues.Count >= 2
            };
        }
        return groups;
    }

    private double DynamicCpuThreshold => Math.Max(_options.MinimumCpuPercent,
        _options.CpuActiveCoreFractionPercent / Math.Max(1, Environment.ProcessorCount));
}
