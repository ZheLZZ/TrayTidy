using System.ComponentModel;
using TrayTidy.Core;
using TrayTidy.Infrastructure.Windows;

namespace TrayTidy.Windows.IntegrationTests;

public sealed class TerminationSafetyTests
{
    [Fact]
    public async Task Graceful_failure_without_window_never_escalates_to_force()
    {
        var process = Snapshot(51000, DateTimeOffset.UtcNow.AddHours(-1));
        var service = CreateService([process], out var application);
        var result = await service.TerminateAsync(application, TerminationMode.Graceful);
        Assert.Equal(TerminationResultCode.StillRunning, result.Code);
        Assert.Contains("没有自动升级", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changed_start_time_returns_identity_mismatch_before_force()
    {
        var original = Snapshot(52000, DateTimeOffset.UtcNow.AddHours(-1));
        var reused = original with { Identity = new ProcessIdentity(original.Identity.ProcessId, original.Identity.StartTimeUtc.AddMinutes(1)) };
        var service = CreateService([reused], out var application, original);
        var result = await service.TerminateAsync(application, TerminationMode.ForceTree);
        Assert.Equal(TerminationResultCode.IdentityMismatch, result.Code);
    }

    [Fact]
    public async Task New_child_process_in_the_same_app_does_not_cancel_explicit_selection()
    {
        var root = Snapshot(53000, DateTimeOffset.UtcNow.AddHours(-1));
        var child = Snapshot(53001, DateTimeOffset.UtcNow.AddMinutes(-1)) with
        { ParentProcessId = root.Identity.ProcessId, ParentStartTimeUtc = root.Identity.StartTimeUtc };
        var service = CreateService([root, child], out var application, root);
        var result = await service.TerminateAsync(application, TerminationMode.Graceful);
        Assert.Equal(TerminationResultCode.StillRunning, result.Code);
    }

    [Fact]
    public async Task Force_requires_the_explicit_allow_flag()
    {
        var process = Snapshot(54000, DateTimeOffset.UtcNow.AddHours(-1));
        var grouper = new ApplicationGrouper();
        var application = grouper.Group([process]).Single();
        var service = new ApplicationTerminationService(
            new FakeProvider([process]), grouper, new AllowAllGuard());

        var result = await service.TerminateAsync(application, TerminationMode.ForceTree);

        Assert.Equal(TerminationResultCode.Protected, result.Code);
    }

    [Fact]
    public async Task Explicit_force_succeeds_when_the_allow_flag_is_enabled()
    {
        var process = Snapshot(2_000_000, DateTimeOffset.UtcNow.AddHours(-1));
        var grouper = new ApplicationGrouper();
        var application = grouper.Group([process]).Single();
        var allowedRule = application.Rule with { AllowForceKill = true };
        application = application with { Rule = allowedRule };
        var service = new ApplicationTerminationService(
            new FakeProvider([process]), grouper, new AllowAllGuard());

        var result = await service.TerminateAsync(application, TerminationMode.ForceTree);

        Assert.Equal(TerminationResultCode.Success, result.Code);
    }

    [Fact]
    public async Task Foreground_application_is_rejected_before_force()
    {
        var process = Snapshot(2_000_001, DateTimeOffset.UtcNow.AddHours(-1)) with
        {
            IsCurrentForeground = true
        };
        var grouper = new ApplicationGrouper();
        var application = grouper.Group([process]).Single();
        application = application with { Rule = application.Rule with { AllowForceKill = true } };
        var service = new ApplicationTerminationService(
            new FakeProvider([process]), grouper, new AllowAllGuard());

        var result = await service.TerminateAsync(application, TerminationMode.ForceTree);

        Assert.Equal(TerminationResultCode.StateChanged, result.Code);
    }

    [Fact]
    public async Task Modal_application_is_rejected_before_force()
    {
        var process = Snapshot(2_000_002, DateTimeOffset.UtcNow.AddHours(-1)) with
        {
            HasModalWindow = true
        };
        var grouper = new ApplicationGrouper();
        var application = grouper.Group([process]).Single();
        application = application with { Rule = application.Rule with { AllowForceKill = true } };
        var service = new ApplicationTerminationService(
            new FakeProvider([process]), grouper, new AllowAllGuard());

        var result = await service.TerminateAsync(application, TerminationMode.ForceTree);

        Assert.Equal(TerminationResultCode.NeedsUserInteraction, result.Code);
    }

    [Fact]
    public async Task Protected_windows_helper_does_not_block_explicit_force_for_user_root()
    {
        var root = Snapshot(2_000_010, DateTimeOffset.UtcNow.AddHours(-1));
        var commandShell = Snapshot(2_000_011, DateTimeOffset.UtcNow.AddMinutes(-1)) with
        {
            ProcessName = "cmd",
            ExecutablePath = @"C:\Windows\System32\cmd.exe",
            ParentProcessId = root.Identity.ProcessId,
            ParentStartTimeUtc = root.Identity.StartTimeUtc,
            IsSystemProtected = true
        };
        var grouper = new ApplicationGrouper();
        var application = grouper.Group([root, commandShell]).Single();
        application = application with { Rule = application.Rule with { AllowForceKill = true } };
        var service = new ApplicationTerminationService(
            new FakeProvider([root, commandShell]), grouper, new SnapshotProtectionGuard());

        var result = await service.TerminateAsync(application, TerminationMode.ForceTree);

        Assert.Equal(TerminationResultCode.Success, result.Code);
    }

    [Fact]
    public async Task Resource_activity_does_not_cancel_explicit_graceful_selection()
    {
        var process = Snapshot(55000, DateTimeOffset.UtcNow.AddHours(-1));
        var grouper = new ApplicationGrouper();
        var application = grouper.Group([process]).Single() with
        {
            HasActiveChildProcess = true,
            AverageCpuPercent = 25,
            IoBytesPerSecond = 10 * 1024 * 1024,
            IsSamplingComplete = true
        };
        var service = new ApplicationTerminationService(
            new FakeProvider([process]), grouper, new AllowAllGuard());

        var result = await service.TerminateAsync(application, TerminationMode.Graceful);

        Assert.Equal(TerminationResultCode.StillRunning, result.Code);
        Assert.Contains("没有可用的顶层窗口", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Aggregate_access_denied_is_mapped_to_the_elevation_result()
    {
        var exception = new AggregateException("Not all processes in process tree could be terminated.",
            new Win32Exception(5, "Access is denied."));

        var result = ApplicationTerminationService.MapForceException(exception);

        Assert.Equal(TerminationResultCode.AccessDenied, result.Code);
        Assert.Contains("权限不足", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Aggregate_non_permission_failure_is_reported_without_throwing()
    {
        var exception = new AggregateException(new Win32Exception(87, "The parameter is incorrect."));

        var result = ApplicationTerminationService.MapForceException(exception);

        Assert.Equal(TerminationResultCode.Failed, result.Code);
        Assert.Contains(nameof(AggregateException), result.Message, StringComparison.Ordinal);
    }

    private static ApplicationTerminationService CreateService(IReadOnlyList<ProcessSnapshot> current,
        out ApplicationGroup application, ProcessSnapshot? original = null)
    {
        var grouper = new ApplicationGrouper();
        application = grouper.Group([original ?? current[0]]).Single();
        return new ApplicationTerminationService(new FakeProvider(current), grouper, new AllowAllGuard());
    }

    private static ProcessSnapshot Snapshot(int pid, DateTimeOffset started) => new()
    {
        Identity = new ProcessIdentity(pid, started),
        ProcessName = "safe-test-app",
        SessionId = 1,
        ExecutablePath = @"C:\Apps\SafeTest\safe.exe",
        ProductName = "Safe Test",
        IsCurrentUserSession = true,
        IdentityReadable = true,
        IoCountersAvailable = true
    };

    private sealed class FakeProvider(IReadOnlyList<ProcessSnapshot> snapshots) : IProcessSnapshotProvider
    { public Task<IReadOnlyList<ProcessSnapshot>> CaptureAsync(CancellationToken cancellationToken = default) => Task.FromResult(snapshots); }
    private sealed class AllowAllGuard : ISystemProcessGuard { public string? GetProtectionReason(ProcessSnapshot process) => null; }
    private sealed class SnapshotProtectionGuard : ISystemProcessGuard
    {
        public string? GetProtectionReason(ProcessSnapshot process) =>
            process.IsSystemProtected ? "测试系统保护进程" : null;
    }
}
