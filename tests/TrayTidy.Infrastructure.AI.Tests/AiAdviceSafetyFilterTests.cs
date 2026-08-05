using TrayTidy.Core;
using TrayTidy.Infrastructure.AI;

namespace TrayTidy.Infrastructure.AI.Tests;

public sealed class AiAdviceSafetyFilterTests
{
    private readonly AiAdviceSafetyFilter _filter = new();

    [Fact] public void Foreground_application_cannot_show_close_advice() => AssertKeep(AiTestData.Group(foreground: true));
    [Fact] public void Modal_application_cannot_show_close_advice() => AssertKeep(AiTestData.Group(modal: true));
    [Fact] public void Active_child_cannot_show_close_advice() => AssertKeep(AiTestData.Group(activeChild: true));
    [Fact] public void Always_keep_rule_cannot_show_close_advice() => AssertKeep(AiTestData.Group(policy: AppCleanupPolicy.AlwaysKeep));

    [Fact]
    public void Unreliable_identity_returns_unknown()
    {
        var result = _filter.Apply(AiTestData.Group(identityReliable: false), AiTestData.Insight());
        Assert.Equal(AiAdviceKind.Unknown, result.Advice);
    }

    [Fact]
    public void Quiet_application_can_keep_close_if_unused_advice()
    {
        var result = _filter.Apply(AiTestData.Group(), AiTestData.Insight());
        Assert.Equal(AiAdviceKind.CloseIfUnused, result.Advice);
    }

    private void AssertKeep(ApplicationGroup group)
    {
        var result = _filter.Apply(group, AiTestData.Insight());
        Assert.Equal(AiAdviceKind.KeepRunning, result.Advice);
        Assert.DoesNotContain("关闭", result.AdviceText, StringComparison.Ordinal);
    }
}
