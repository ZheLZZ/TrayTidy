using System.ComponentModel;
using System.Diagnostics;
using TrayTidy.Core;

namespace TrayTidy.Infrastructure.Windows;

public sealed class ApplicationTerminationService : IApplicationTerminationService
{
    private readonly IProcessSnapshotProvider _snapshots;
    private readonly IApplicationGrouper _grouper;
    private readonly ISystemProcessGuard _guard;
    private readonly IProcessActivitySampler? _activitySampler;
    private readonly RecommendationOptions _options;

    public ApplicationTerminationService(IProcessSnapshotProvider snapshots, IApplicationGrouper grouper,
        ISystemProcessGuard guard)
        : this(snapshots, grouper, guard, null, new RecommendationOptions())
    {
    }

    public ApplicationTerminationService(IProcessSnapshotProvider snapshots, IApplicationGrouper grouper,
        ISystemProcessGuard guard, IProcessActivitySampler? activitySampler, RecommendationOptions options)
    {
        _snapshots = snapshots;
        _grouper = grouper;
        _guard = guard;
        _activitySampler = activitySampler;
        _options = options;
    }

    public async Task<TerminationResult> TerminateAsync(ApplicationGroup application, TerminationMode mode,
        CancellationToken cancellationToken = default)
    {
        var validation = await ValidateAsync(application, cancellationToken).ConfigureAwait(false);
        if (validation.Result is not null) return validation.Result;
        var current = validation.Group!;

        if (mode == TerminationMode.ForceTree)
        {
            if (!current.Rule.AllowForceKill)
                return new TerminationResult(TerminationResultCode.Protected, "当前应用未启用强制终止，未执行任何操作。");
            return await ForceAsync(current, cancellationToken).ConfigureAwait(false);
        }

        var processIds = current.Processes.Select(p => p.Identity.ProcessId).ToHashSet();
        var windows = WindowsWindowInspector.GetTopLevelWindows(processIds);
        if (windows.Count == 0)
            return new TerminationResult(TerminationResultCode.StillRunning,
                "该应用没有可用的顶层窗口，无法保证正常退出；没有自动升级为强制终止。", current.Processes.Select(p => p.Identity).ToList());

        foreach (var window in windows) NativeMethods.PostMessageW(window, NativeMethods.WmClose, 0, 0);
        foreach (var root in current.RootProcesses)
        {
            try { using var process = Process.GetProcessById(root.ProcessId); process.CloseMainWindow(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ArgumentException) { }
        }

        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            var state = await _snapshots.CaptureAsync(cancellationToken).ConfigureAwait(false);
            var live = state.Where(p => current.Processes.Any(old => old.Identity == p.Identity)).ToList();
            if (live.Count == 0) return new TerminationResult(TerminationResultCode.Success, "应用已正常退出。 ");
            if (live.Any(p => p.HasModalWindow))
                return new TerminationResult(TerminationResultCode.NeedsUserInteraction,
                    "应用可能正在等待用户确认，已停止等待。", live.Select(p => p.Identity).ToList());
        }
        return new TerminationResult(TerminationResultCode.StillRunning,
            "应用窗口已关闭或已收到退出请求，但进程仍在后台运行，可能已缩小到系统托盘。",
            current.Processes.Select(p => p.Identity).ToList());
    }

    private async Task<(ApplicationGroup? Group, TerminationResult? Result)> ValidateAsync(
        ApplicationGroup original, CancellationToken cancellationToken)
    {
        var snapshots = await _snapshots.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var validation = ValidateAgainstSnapshots(original, snapshots);
        if (validation.Result is not null) return validation;

        var stateResult = ValidateOperationalState(validation.Group!, includeSampledActivity: false);
        if (stateResult is not null) return (null, stateResult);
        if (_activitySampler is null) return validation;

        var sampledGroups = await _activitySampler.SampleAsync(
            [validation.Group!], TimeSpan.FromSeconds(1), cancellationToken: cancellationToken).ConfigureAwait(false);
        var sampledSnapshots = sampledGroups.SelectMany(group => group.Processes).DistinctBy(process => process.Identity).ToList();
        validation = ValidateAgainstSnapshots(original, sampledSnapshots);
        if (validation.Result is not null) return validation;

        var sampledCurrent = sampledGroups.FirstOrDefault(group =>
            group.AppKey.Equals(original.AppKey, StringComparison.OrdinalIgnoreCase));
        if (sampledCurrent is null)
            return (null, new TerminationResult(TerminationResultCode.StateChanged,
                "应用分组状态发生变化，已取消关闭。"));
        validation = (validation.Group! with
        {
            CurrentCpuPercent = sampledCurrent.CurrentCpuPercent,
            AverageCpuPercent = sampledCurrent.AverageCpuPercent,
            IoBytesPerSecond = sampledCurrent.IoBytesPerSecond,
            HasActiveChildProcess = sampledCurrent.HasActiveChildProcess,
            IsSamplingComplete = sampledCurrent.IsSamplingComplete
        }, null);

        stateResult = ValidateOperationalState(validation.Group!, includeSampledActivity: true);
        return stateResult is null ? validation : (null, stateResult);
    }

    private (ApplicationGroup? Group, TerminationResult? Result) ValidateAgainstSnapshots(
        ApplicationGroup original, IReadOnlyList<ProcessSnapshot> snapshots)
    {
        var currentByPid = snapshots.ToDictionary(p => p.Identity.ProcessId);
        foreach (var identity in original.Processes.Select(p => p.Identity))
        {
            if (currentByPid.TryGetValue(identity.ProcessId, out var value) && value.Identity.StartTimeUtc != identity.StartTimeUtc)
                return (null, new TerminationResult(TerminationResultCode.IdentityMismatch,
                    "PID 已被其他进程复用，已取消关闭。"));
        }
        if (!original.Processes.Any(p => currentByPid.ContainsKey(p.Identity.ProcessId)))
            return (null, new TerminationResult(TerminationResultCode.AlreadyExited, "应用已经退出。"));

        var rules = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase) { [original.AppKey] = original.Rule };
        var groups = _grouper.Group(snapshots, rules);
        var current = groups.FirstOrDefault(g => g.AppKey.Equals(original.AppKey, StringComparison.OrdinalIgnoreCase));
        if (current is null) return (null, new TerminationResult(TerminationResultCode.StateChanged, "应用分组状态发生变化，已取消关闭。"));
        var protectedRoot = current.RootProcesses.Any(identity =>
            currentByPid.TryGetValue(identity.ProcessId, out var root) &&
            root.Identity == identity && _guard.GetProtectionReason(root) is not null);
        if (protectedRoot || current.IsProtected)
            return (null, new TerminationResult(TerminationResultCode.Protected, "该应用的根进程属于系统保护范围，无法处理。"));
        if (!current.IsIdentityReliable) return (null, new TerminationResult(TerminationResultCode.IdentityMismatch, "无法重新验证进程身份，已取消关闭。"));
        return (current, null);
    }

    private TerminationResult? ValidateOperationalState(ApplicationGroup current, bool includeSampledActivity)
    {
        if (current.IsCurrentForeground)
            return new TerminationResult(TerminationResultCode.StateChanged,
                "应用已切换到前台，已取消关闭。请确认不再使用后重试。");
        if (current.HasModalWindow)
            return new TerminationResult(TerminationResultCode.NeedsUserInteraction,
                "应用可能正在等待用户确认，已取消关闭。");
        if (!includeSampledActivity) return null;

        var cpuThreshold = Math.Max(_options.MinimumCpuPercent,
            _options.CpuActiveCoreFractionPercent / Math.Max(1, Environment.ProcessorCount));
        if (current.HasActiveChildProcess || current.AverageCpuPercent >= cpuThreshold ||
            current.IoBytesPerSecond >= _options.IoActiveBytesPerSecond)
            return new TerminationResult(TerminationResultCode.StateChanged,
                "检测到应用仍在执行 CPU 或 I/O 任务，已取消关闭。请稍后重试。");
        return null;
    }

    private static async Task<TerminationResult> ForceAsync(ApplicationGroup application, CancellationToken cancellationToken)
    {
        foreach (var root in application.RootProcesses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.GetProcessById(root.ProcessId);
                var currentStart = new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
                if (currentStart != root.StartTimeUtc)
                    return new TerminationResult(TerminationResultCode.IdentityMismatch, "强制终止前身份复核失败，未执行。 ");
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                continue;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
            {
                return new TerminationResult(TerminationResultCode.AccessDenied, "当前权限不足，无法终止该进程。 ");
            }
            catch (Exception ex) when (ex is Win32Exception or NotSupportedException or TimeoutException)
            {
                return new TerminationResult(TerminationResultCode.Failed, $"强制终止失败：{ex.GetType().Name}");
            }
        }
        return new TerminationResult(TerminationResultCode.Success, "已强制终止进程树。 ");
    }
}
