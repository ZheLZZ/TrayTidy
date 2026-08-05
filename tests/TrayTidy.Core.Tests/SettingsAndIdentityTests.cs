using TrayTidy.Core;

namespace TrayTidy.Core.Tests;

public sealed class SettingsAndIdentityTests
{
    [Fact] public void Default_startup_is_disabled() => Assert.False(AppSettings.Default.StartWithWindows);
    [Fact] public void Default_scan_is_two_seconds() => Assert.Equal(2, AppSettings.Default.SamplingDurationSeconds);
    [Fact] public void Default_open_behavior_scans_immediately() => Assert.True(AppSettings.Default.AutoScanOnOpen);
    [Fact] public void Ai_is_disabled_by_default() => Assert.False(AppSettings.Default.AiAdvisor.Enabled);
    [Fact] public void Automatic_ai_analysis_is_disabled_by_default() => Assert.False(AppSettings.Default.AiAdvisor.AutoAnalyzeAfterScan);
    [Fact] public void Default_ai_timeout_is_three_minutes() => Assert.Equal(180, AppSettings.Default.AiAdvisor.RequestTimeoutSeconds);

    [Fact]
    public void Legacy_hidden_request_limits_are_upgraded()
    {
        var settings = new AiAdvisorSettings
        {
            RequestTimeoutSeconds = 30,
            RequestPolicyVersion = 0
        }.Normalize();

        Assert.Equal(180, settings.RequestTimeoutSeconds);
        Assert.Equal(AiAdvisorSettings.CurrentRequestPolicyVersion, settings.RequestPolicyVersion);
    }

    [Fact]
    public void Explicit_request_limits_are_preserved()
    {
        var settings = new AiAdvisorSettings
        {
            RequestTimeoutSeconds = 30,
            RequestPolicyVersion = AiAdvisorSettings.CurrentRequestPolicyVersion
        }.Normalize();

        Assert.Equal(30, settings.RequestTimeoutSeconds);
    }

    [Fact]
    public void Settings_models_do_not_have_an_api_key_property()
    {
        Assert.DoesNotContain(typeof(AppSettings).GetProperties(), property =>
            property.Name.Contains("ApiKey", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(AiAdvisorSettings).GetProperties(), property =>
            property.Name.Contains("ApiKey", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Same_pid_with_different_start_time_is_different_identity()
    {
        var first = new ProcessIdentity(42, TestData.Now);
        var second = new ProcessIdentity(42, TestData.Now.AddSeconds(1));
        Assert.NotEqual(first, second);
    }
}
