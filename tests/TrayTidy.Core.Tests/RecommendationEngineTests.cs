using TrayTidy.Core;

namespace TrayTidy.Core.Tests;

public sealed class RecommendationEngineTests
{
    [Fact]
    public void Quiet_user_application_is_recommended_but_not_automatically_selected()
    {
        var result = TestData.Evaluate(TestData.Group());
        Assert.Equal(RecommendationLevel.Recommended, result.Level);
        Assert.False(result.IsPreselected);
    }

    [Fact]
    public void Visible_quiet_application_is_not_preselected()
    {
        var group = TestData.Group() with { HasVisibleWindow = true };
        var result = TestData.Evaluate(group);
        Assert.NotEqual(RecommendationLevel.Recommended, result.Level);
        Assert.False(result.IsPreselected);
    }

    [Fact]
    public void Communication_application_is_not_preselected_by_short_scan()
    {
        var result = TestData.Evaluate(TestData.Group(category: AppCategory.Communication));
        Assert.NotEqual(RecommendationLevel.Recommended, result.Level);
        Assert.False(result.IsPreselected);
    }

    [Fact]
    public void Latest_successful_close_promotes_the_next_safe_scan()
    {
        var closedAt = TestData.Now.AddMinutes(-5);
        var history = new AppDecisionHistory
        {
            AppKey = "app",
            CloseCount = 1,
            LastClosedAtUtc = closedAt,
            LastDecisionAtUtc = closedAt
        };

        var result = TestData.Evaluate(TestData.Group(
            category: AppCategory.Communication, history: history));

        Assert.Equal(RecommendationLevel.Recommended, result.Level);
        Assert.True(result.IsPreselected);
        Assert.Contains(result.Reasons, reason => reason.Contains("上次清理", StringComparison.Ordinal));
    }

    [Fact]
    public void Later_skip_removes_the_one_close_promotion()
    {
        var history = new AppDecisionHistory
        {
            AppKey = "app",
            CloseCount = 1,
            IgnoredCount = 1,
            LastClosedAtUtc = TestData.Now.AddMinutes(-10),
            LastDecisionAtUtc = TestData.Now.AddMinutes(-5)
        };

        var result = TestData.Evaluate(TestData.Group(
            category: AppCategory.Communication, history: history));

        Assert.NotEqual(RecommendationLevel.Recommended, result.Level);
        Assert.False(result.IsPreselected);
    }

    [Fact]
    public void Latest_successful_close_stays_preselected_even_when_current_activity_says_keep()
    {
        var closedAt = TestData.Now.AddMinutes(-5);
        var history = new AppDecisionHistory
        {
            AppKey = "app",
            CloseCount = 1,
            LastClosedAtUtc = closedAt,
            LastDecisionAtUtc = closedAt
        };

        var result = TestData.Evaluate(TestData.Group(
            category: AppCategory.Communication, history: history, activeChild: true));

        Assert.Equal(RecommendationLevel.Protected, result.Level);
        Assert.True(result.IsPreselected);
        Assert.Contains(result.BlockingReasons, reason => reason.Contains("后台任务活动", StringComparison.Ordinal));
    }

    [Fact]
    public void Latest_successful_close_never_preselects_a_system_group()
    {
        var closedAt = TestData.Now.AddMinutes(-5);
        var history = new AppDecisionHistory
        {
            AppKey = "app",
            CloseCount = 1,
            LastClosedAtUtc = closedAt,
            LastDecisionAtUtc = closedAt
        };

        var result = TestData.Evaluate(TestData.Group(protectedGroup: true, history: history));

        Assert.Equal(RecommendationLevel.Protected, result.Level);
        Assert.False(result.IsPreselected);
    }

    [Fact] public void Always_keep_is_blocked() => AssertBlocked(TestData.Group(policy: AppCleanupPolicy.AlwaysKeep));
    [Fact] public void Foreground_application_is_blocked() => AssertBlocked(TestData.Group(foreground: true));
    [Fact] public void Active_child_blocks_cleanup() => AssertBlocked(TestData.Group(activeChild: true));
    [Fact] public void System_group_is_blocked() => AssertBlocked(TestData.Group(protectedGroup: true));
    [Fact] public void Modal_dialog_blocks_cleanup() => AssertBlocked(TestData.Group(modal: true));
    [Fact] public void Unreliable_identity_blocks_cleanup() => AssertBlocked(TestData.Group(identityReliable: false));
    [Fact] public void Future_snooze_blocks_cleanup() => AssertBlocked(TestData.Group(snooze: TestData.Now.AddHours(1)));

    [Fact]
    public void Active_resource_usage_is_not_recommended()
    {
        AssertBlocked(TestData.Group() with { AverageCpuPercent = 50 });
    }

    [Fact]
    public void Incomplete_sampling_stays_pending()
    {
        var result = TestData.Evaluate(TestData.Group(sampling: false));
        Assert.Equal(RecommendationLevel.InsufficientData, result.Level);
        Assert.False(result.IsPreselected);
    }

    [Fact]
    public void Default_close_without_a_successful_cleanup_is_not_preselected()
    {
        var result = TestData.Evaluate(TestData.Group(policy: AppCleanupPolicy.DefaultClose));
        Assert.Equal(RecommendationLevel.Recommended, result.Level);
        Assert.False(result.IsPreselected);
    }

    [Fact]
    public void Low_confidence_is_never_preselected()
    {
        var result = TestData.Evaluate(TestData.Group(policy: AppCleanupPolicy.DefaultClose,
            groupingConfidence: RecommendationConfidence.Low));
        Assert.Equal(RecommendationLevel.Recommended, result.Level);
        Assert.False(result.IsPreselected);
    }

    [Fact]
    public void Too_few_history_samples_have_no_weight()
    {
        var baseline = TestData.Evaluate(TestData.Group()).Score;
        var history = new AppDecisionHistory { AppKey = "app", CloseCount = 2, KeepCount = 0 };
        Assert.Equal(baseline, TestData.Evaluate(TestData.Group(history: history)).Score);
    }

    [Fact]
    public void Repeated_close_decisions_increase_score()
    {
        var baseline = TestData.Evaluate(TestData.Group()).Score;
        var history = new AppDecisionHistory { AppKey = "app", CloseCount = 9, KeepCount = 1 };
        Assert.True(TestData.Evaluate(TestData.Group(history: history)).Score > baseline);
    }

    [Fact]
    public void Repeated_keep_decisions_decrease_score()
    {
        var baseline = TestData.Evaluate(TestData.Group()).Score;
        var history = new AppDecisionHistory { AppKey = "app", CloseCount = 0, KeepCount = 9 };
        Assert.True(TestData.Evaluate(TestData.Group(history: history)).Score < baseline);
    }

    [Fact]
    public void Resident_category_reduces_score_without_hiding_the_app()
    {
        var general = TestData.Evaluate(TestData.Group()).Score;
        var resident = TestData.Evaluate(TestData.Group(category: AppCategory.Resident));
        Assert.True(resident.Score < general);
        Assert.NotEqual(RecommendationLevel.Protected, resident.Level);
    }

    private static void AssertBlocked(ApplicationGroup group)
    {
        var result = TestData.Evaluate(group);
        Assert.False(result.IsPreselected);
        Assert.Equal(RecommendationLevel.Protected, result.Level);
        Assert.NotEmpty(result.BlockingReasons);
    }
}
