using TrayTidy.Core;

namespace TrayTidy.Core.Tests;

public sealed class GroupingAndAnomalyTests
{
    private readonly ApplicationGrouper _grouper = new();

    [Fact]
    public void Explorer_parent_does_not_merge_unrelated_applications()
    {
        var explorer = TestData.Process(10, "explorer", @"C:\Windows\explorer.exe");
        var one = TestData.Process(11, "one", @"C:\Apps\One\one.exe", 10, explorer.Identity.StartTimeUtc);
        var two = TestData.Process(12, "two", @"C:\Apps\Two\two.exe", 10, explorer.Identity.StartTimeUtc);
        var groups = _grouper.Group([explorer, one, two]);
        Assert.NotEqual(groups.Single(g => g.Processes.Any(p => p.Identity == one.Identity)).AppKey,
            groups.Single(g => g.Processes.Any(p => p.Identity == two.Identity)).AppKey);
    }

    [Fact]
    public void Electron_child_is_grouped_by_verified_parent()
    {
        var root = TestData.Process(20, "electronapp", @"C:\Apps\Electron\app.exe");
        var child = TestData.Process(21, "electronapp", @"C:\Apps\Electron\app.exe", 20, root.Identity.StartTimeUtc);
        Assert.Contains(_grouper.Group([root, child]), g => g.ProcessCount == 2);
    }

    [Fact]
    public void WebView2_is_grouped_with_its_specific_parent()
    {
        var root = TestData.Process(30, "host", @"C:\Apps\Host\host.exe");
        var webview = TestData.Process(31, "msedgewebview2", @"C:\Program Files\WebView2\msedgewebview2.exe", 30, root.Identity.StartTimeUtc);
        var group = _grouper.Group([root, webview]).Single();
        Assert.Contains(group.Processes, p => p.ProcessName == "msedgewebview2");
    }

    [Fact]
    public void Protected_windows_helper_does_not_hide_its_user_application_root()
    {
        var root = TestData.Process(35, "workbuddy", @"C:\Apps\WorkBuddy\WorkBuddy.exe");
        var commandShell = TestData.Process(36, "cmd", @"C:\Windows\System32\cmd.exe", 35,
            root.Identity.StartTimeUtc, protectedProcess: true);

        var group = _grouper.Group([root, commandShell]).Single();

        Assert.False(group.IsProtected);
        Assert.Contains(group.Processes, process => process.ProcessName == "cmd" && process.IsSystemProtected);
    }

    [Fact]
    public void Protected_application_root_remains_hidden()
    {
        var root = TestData.Process(37, "system-root", @"C:\Windows\System32\system-root.exe",
            protectedProcess: true);
        var child = TestData.Process(38, "child", @"C:\Apps\Child\child.exe", 37,
            root.Identity.StartTimeUtc);

        Assert.True(_grouper.Group([root, child]).Single().IsProtected);
    }

    [Fact]
    public void Parent_pid_without_matching_start_time_does_not_group()
    {
        var root = TestData.Process(40, "host", @"C:\Apps\Host\host.exe");
        var child = TestData.Process(41, "child", @"C:\Apps\Child\child.exe", 40, root.Identity.StartTimeUtc.AddSeconds(1));
        Assert.Equal(2, _grouper.Group([root, child]).Count);
    }

    [Fact]
    public void Packaged_application_uses_its_visible_process_name_instead_of_generic_parent_metadata()
    {
        const string packageFamily = "OpenAI.Codex_2p2nqsd0c76g0";
        var genericRoot = TestData.Process(50, "codex", @"C:\Apps\Codex\codex.exe") with
        {
            ProductName = "Microsoft® Windows® Operating System",
            FileDescription = "Microsoft® Windows® Operating System",
            IsPackagedApp = true,
            PackageFamilyName = packageFamily
        };
        var chatGpt = TestData.Process(51, "ChatGPT", @"C:\Apps\Codex\ChatGPT.exe", 50,
            genericRoot.Identity.StartTimeUtc, visible: true) with
        {
            ProductName = "Codex",
            FileDescription = "Codex",
            IsPackagedApp = true,
            PackageFamilyName = packageFamily
        };

        var group = _grouper.Group([genericRoot, chatGpt]).Single();

        Assert.Equal("ChatGPT", group.DisplayName);
        Assert.Equal(packageFamily, group.PackageFamilyName);
        Assert.Equal(chatGpt.ExecutablePath, group.PrimaryExecutablePath);
        Assert.StartsWith("pfn:", group.AppKey, StringComparison.Ordinal);
    }

    [Fact]
    public void One_window_timeout_is_not_unresponsive_anomaly()
    {
        var group = TestData.Group() with { Processes = [TestData.Process(100, visible: true, unresponsive: 1)] };
        Assert.DoesNotContain(new AnomalyDetector().Detect(group), a => a.Type == AnomalyType.UnresponsiveWindow);
    }

    [Fact]
    public void Window_response_probing_is_not_part_of_the_lightweight_scan()
    {
        var group = TestData.Group() with { Processes = [TestData.Process(100, visible: true, unresponsive: 3)] };
        Assert.DoesNotContain(new AnomalyDetector().Detect(group), a => a.Type == AnomalyType.UnresponsiveWindow);
    }

    [Fact]
    public void Residual_process_guessing_is_not_part_of_the_lightweight_scan()
    {
        var group = TestData.Group() with { HasOrphanedRoot = true };
        Assert.DoesNotContain(new AnomalyDetector().Detect(group), a => a.Type == AnomalyType.SuspectedResidualHelper);
    }

    [Fact]
    public void Duplicate_roots_create_idle_instance_anomaly()
    {
        var group = TestData.Group() with { RootProcesses = [new(1, TestData.Now), new(2, TestData.Now)] };
        var anomaly = Assert.Single(new AnomalyDetector().Detect(group),
            a => a.Type == AnomalyType.DuplicateIdleInstance);
        Assert.Contains("直接勾选关闭", anomaly.RiskNotice);
        Assert.DoesNotContain("打开", anomaly.RiskNotice);
    }

    [Fact]
    public void Background_high_usage_is_a_resource_reminder()
    {
        var group = TestData.Group() with { AverageCpuPercent = 50 };
        var anomaly = Assert.Single(new AnomalyDetector().Detect(group),
            a => a.Type == AnomalyType.CurrentBackgroundHighUsage);
        Assert.Contains("直接勾选关闭", anomaly.RiskNotice);
    }

    [Fact]
    public void Background_high_usage_with_visible_window_can_suggest_viewing_it()
    {
        var group = TestData.Group() with { AverageCpuPercent = 50, HasVisibleWindow = true };
        var anomaly = Assert.Single(new AnomalyDetector().Detect(group),
            a => a.Type == AnomalyType.CurrentBackgroundHighUsage);
        Assert.Contains("点击“查看”", anomaly.RiskNotice);
    }
}
