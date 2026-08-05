using TrayTidy.Core;

namespace TrayTidy.Core.Tests;

public sealed class SettingsAndIdentityTests
{
    [Fact] public void Default_startup_is_disabled() => Assert.False(AppSettings.Default.StartWithWindows);
    [Fact] public void Default_scan_is_two_seconds() => Assert.Equal(2, AppSettings.Default.SamplingDurationSeconds);
    [Fact] public void Default_open_behavior_scans_immediately() => Assert.True(AppSettings.Default.AutoScanOnOpen);

    [Fact]
    public void Same_pid_with_different_start_time_is_different_identity()
    {
        var first = new ProcessIdentity(42, TestData.Now);
        var second = new ProcessIdentity(42, TestData.Now.AddSeconds(1));
        Assert.NotEqual(first, second);
    }
}
