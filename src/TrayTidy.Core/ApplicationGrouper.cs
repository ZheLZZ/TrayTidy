namespace TrayTidy.Core;

public sealed class ApplicationGrouper : IApplicationGrouper
{
    private static readonly HashSet<string> ProcessTreeBoundaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "services", "svchost", "wininit", "winlogon", "system", "smss", "csrss"
    };

    public IReadOnlyList<ApplicationGroup> Group(
        IReadOnlyList<ProcessSnapshot> processes,
        IReadOnlyDictionary<string, AppRule>? rules = null,
        IReadOnlyDictionary<string, AppDecisionHistory>? history = null)
    {
        rules ??= new Dictionary<string, AppRule>();
        history ??= new Dictionary<string, AppDecisionHistory>();

        var live = processes.Where(p => !p.HasExited).ToList();
        var byId = live.ToDictionary(p => p.Identity.ProcessId);
        var buckets = new Dictionary<string, List<ProcessSnapshot>>(StringComparer.OrdinalIgnoreCase);
        var rootByProcess = new Dictionary<ProcessIdentity, ProcessSnapshot>();

        foreach (var process in live)
        {
            var root = FindApplicationRoot(process, byId);
            rootByProcess[process.Identity] = root;
            var key = process.PackageFamilyName is not null
                ? ApplicationIdentity.CreateAppKey(process)
                : ApplicationIdentity.CreateAppKey(root);
            if (!buckets.TryGetValue(key, out var bucket)) buckets[key] = bucket = [];
            bucket.Add(process);
        }

        var groups = buckets.Select(pair => BuildGroup(pair.Key, pair.Value, byId, rootByProcess, rules, history)).ToList();

        // Explicit manual groups override automatic boundaries.
        var manual = groups.Where(g => !string.IsNullOrWhiteSpace(g.Rule.ManualGroupId))
            .GroupBy(g => g.Rule.ManualGroupId!, StringComparer.OrdinalIgnoreCase);
        foreach (var merge in manual.Where(g => g.Count() > 1).ToList())
        {
            var source = merge.ToList();
            groups.RemoveAll(g => source.Contains(g));
            groups.Add(MergeManualGroup(merge.Key, source));
        }

        return groups.OrderByDescending(g => g.TotalWorkingSetBytes).ThenBy(g => g.DisplayName).ToList();
    }

    private static ProcessSnapshot FindApplicationRoot(ProcessSnapshot start, IReadOnlyDictionary<int, ProcessSnapshot> byId)
    {
        var current = start;
        var visited = new HashSet<int> { start.Identity.ProcessId };
        while (current.ParentProcessId is int parentId && byId.TryGetValue(parentId, out var parent))
        {
            if (!visited.Add(parentId) || ProcessTreeBoundaries.Contains(parent.ProcessName)) break;
            if (parent.SessionId != current.SessionId || parent.SessionId == 0) break;
            if (current.ParentStartTimeUtc is null || current.ParentStartTimeUtc != parent.Identity.StartTimeUtc) break;
            current = parent;
        }
        return current;
    }

    private static ApplicationGroup BuildGroup(
        string key,
        List<ProcessSnapshot> items,
        IReadOnlyDictionary<int, ProcessSnapshot> all,
        IReadOnlyDictionary<ProcessIdentity, ProcessSnapshot> roots,
        IReadOnlyDictionary<string, AppRule> rules,
        IReadOnlyDictionary<string, AppDecisionHistory> histories)
    {
        var rootItems = items.Select(p => roots[p.Identity]).DistinctBy(p => p.Identity).ToList();
        var primary = rootItems.OrderByDescending(p => p.HasVisibleWindow).ThenBy(p => p.Identity.StartTimeUtc).First();
        var packagedItems = items.Where(p => !string.IsNullOrWhiteSpace(p.PackageFamilyName)).ToList();
        var displaySource = packagedItems.Count == 0 ? primary : SelectPackagedDisplaySource(packagedItems);
        var detectedCategory = CategoryClassifier.Classify(displaySource);
        var rule = rules.TryGetValue(key, out var savedRule)
            ? savedRule
            : new AppRule { AppKey = key, Category = detectedCategory, UpdatedAtUtc = DateTimeOffset.UnixEpoch };
        var category = savedRule is null ? detectedCategory : rule.Category;
        var identityReliable = items.All(p => p.IdentityReadable && !string.IsNullOrWhiteSpace(p.ExecutablePath));
        var groupingConfidence = identityReliable ? RecommendationConfidence.Medium : RecommendationConfidence.Low;
        var orphaned = rootItems.Any(r => r.ParentProcessId is int pid && !all.ContainsKey(pid) &&
            !ProcessTreeBoundaries.Contains(r.ProcessName));

        return new ApplicationGroup
        {
            AppKey = key,
            DisplayName = rule.DisplayNameOverride ?? (packagedItems.Count == 0
                ? ApplicationIdentity.GetDisplayName(displaySource)
                : displaySource.ProcessName),
            CompanyName = displaySource.CompanyName ?? primary.CompanyName,
            PrimaryExecutablePath = displaySource.ExecutablePath ?? primary.ExecutablePath,
            PackageFamilyName = packagedItems.Select(p => p.PackageFamilyName).FirstOrDefault(p => p is not null),
            Processes = items,
            RootProcesses = rootItems.Select(p => p.Identity).ToList(),
            TotalWorkingSetBytes = items.Sum(p => Math.Max(0, p.WorkingSetBytes)),
            TotalPrivateMemoryBytes = items.Sum(p => Math.Max(0, p.PrivateMemoryBytes)),
            ProcessCount = items.Count,
            HasVisibleWindow = items.Any(p => p.HasVisibleWindow),
            IsCurrentForeground = items.Any(p => p.IsCurrentForeground),
            // A user application can legitimately launch its own cmd.exe/conhost.exe helpers.
            // Those protected descendants must not turn the whole user application into a
            // hidden system component; protection is determined by the application roots.
            IsProtected = rootItems.Any(p => p.IsSystemProtected),
            HasModalWindow = items.Any(p => p.HasModalWindow),
            HasOrphanedRoot = orphaned,
            IsIdentityReliable = identityReliable,
            EarliestProcessStartUtc = items.Min(p => p.Identity.StartTimeUtc),
            Category = category,
            Policy = rule.Policy,
            Rule = rule,
            DecisionHistory = histories.GetValueOrDefault(key),
            GroupingConfidence = groupingConfidence,
            Recommendation = Recommendation.Pending,
            Anomalies = []
        };
    }

    private static ProcessSnapshot SelectPackagedDisplaySource(IReadOnlyList<ProcessSnapshot> items)
    {
        return items.GroupBy(process => process.ProcessName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Any(process => process.HasVisibleWindow))
            .ThenByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(process => process.HasVisibleWindow)
                .ThenByDescending(process => process.HasTopLevelWindow)
                .ThenBy(process => process.Identity.StartTimeUtc)
                .First())
            .First();
    }

    private static ApplicationGroup MergeManualGroup(string manualGroupId, IReadOnlyList<ApplicationGroup> groups)
    {
        var primary = groups.OrderByDescending(g => g.HasVisibleWindow).ThenByDescending(g => g.TotalWorkingSetBytes).First();
        var processes = groups.SelectMany(g => g.Processes).DistinctBy(p => p.Identity).ToList();
        return primary with
        {
            AppKey = "manual:" + manualGroupId,
            Processes = processes,
            RootProcesses = groups.SelectMany(g => g.RootProcesses).Distinct().ToList(),
            TotalWorkingSetBytes = groups.Sum(g => g.TotalWorkingSetBytes),
            TotalPrivateMemoryBytes = groups.Sum(g => g.TotalPrivateMemoryBytes),
            ProcessCount = processes.Count,
            HasVisibleWindow = groups.Any(g => g.HasVisibleWindow),
            IsCurrentForeground = groups.Any(g => g.IsCurrentForeground),
            IsProtected = groups.Any(g => g.IsProtected),
            HasModalWindow = groups.Any(g => g.HasModalWindow),
            HasOrphanedRoot = groups.Any(g => g.HasOrphanedRoot),
            IsIdentityReliable = groups.All(g => g.IsIdentityReliable),
            GroupingConfidence = RecommendationConfidence.High
        };
    }
}

public static class CategoryClassifier
{
    private static readonly string[] TaskTerms = ["codex", "code", "visual studio", "rider", "terminal", "powershell", "cmd", "python", "node", "compiler", "minimax", "workbuddy"];
    private static readonly string[] CommunicationTerms = ["wechat", "weixin", "feishu", "lark", "teams", "zoom", "slack", "dingtalk", "qq"];
    private static readonly string[] ResidentTerms = ["input", "ime", "security", "defender", "onedrive", "dropbox", "sync", "antivirus"];

    public static AppCategory Classify(ProcessSnapshot process)
    {
        if (string.IsNullOrWhiteSpace(process.ExecutablePath)) return AppCategory.Unknown;
        var text = $"{process.ProcessName} {process.ProductName} {process.FileDescription} {process.CompanyName}";
        if (ResidentTerms.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase))) return AppCategory.Resident;
        if (CommunicationTerms.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase))) return AppCategory.Communication;
        if (TaskTerms.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase))) return AppCategory.Task;
        return AppCategory.General;
    }
}
