using TrayTidy.Core;
using TrayTidy.Infrastructure.AI;

namespace TrayTidy.Infrastructure.AI.Tests;

public sealed class AiAnalysisCoordinatorTests
{
    [Fact]
    public async Task All_uncached_applications_are_sent_in_one_request_then_distributed()
    {
        var applications = Enumerable.Range(1, 30).Select(CreateGroup).ToList();
        var advisor = new RecordingAdvisor();
        var cache = new MemoryCache();
        var coordinator = new AiAnalysisCoordinator(
            new AiPayloadSanitizer(timeProvider: new FixedTimeProvider(AiTestData.Now)),
            new EndpointValidator(),
            new AiAdviceSafetyFilter(),
            advisor,
            cache,
            new EmptySecretStore(),
            new FixedTimeProvider(AiTestData.Now));

        var summary = await coordinator.AnalyzeAsync(applications, new AiAdvisorSettings
        {
            Enabled = true,
            EndpointUrl = "http://localhost:11434/v1/chat/completions",
            Model = "local-model"
        });

        Assert.Equal(1, advisor.CallCount);
        Assert.Equal(30, advisor.RequestCount);
        Assert.Equal(30, summary.RemoteResultCount);
        Assert.Equal(30, cache.Items.Count);
    }

    private static ApplicationGroup CreateGroup(int index)
    {
        var source = AiTestData.Group();
        var appKey = $"test-app-{index}";
        return source with
        {
            AppKey = appKey,
            DisplayName = $"Test App {index}",
            Rule = source.Rule with { AppKey = appKey }
        };
    }

    private sealed class RecordingAdvisor : IAiApplicationAdvisor
    {
        public int CallCount { get; private set; }
        public int RequestCount { get; private set; }

        public Task<AiAdvisorResult> AnalyzeAsync(
            IReadOnlyList<AiApplicationRequest> applications,
            AiAdvisorSettings settings,
            string? apiKey,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            RequestCount = applications.Count;
            IReadOnlyList<AiApplicationInsight> insights = applications.Select(item => new AiApplicationInsight
            {
                AppKey = item.AppKey,
                IdentifiedName = item.Descriptor.DisplayName,
                Description = "测试用途说明。",
                Advice = AiAdviceKind.Unknown,
                AdviceText = "请根据当前使用情况决定是否保留。",
                Confidence = RecommendationConfidence.Low,
                Cautions = [],
                GeneratedAtUtc = AiTestData.Now,
                ProviderFingerprint = string.Empty
            }).ToList();
            return Task.FromResult(new AiAdvisorResult(insights));
        }

        public Task<AiConnectionTestResult> TestConnectionAsync(
            AiAdvisorSettings settings,
            string? apiKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(AiConnectionTestResult.Success);
    }

    private sealed class MemoryCache : IAiInsightCacheRepository
    {
        public List<AiInsightCacheEntry> Items { get; } = [];

        public Task<AiInsightCacheEntry?> GetAsync(
            string cacheKey,
            DateTimeOffset nowUtc,
            CancellationToken cancellationToken = default) => Task.FromResult<AiInsightCacheEntry?>(null);

        public Task UpsertAsync(AiInsightCacheEntry entry, CancellationToken cancellationToken = default)
        {
            Items.Add(entry);
            return Task.CompletedTask;
        }

        public Task DeleteExpiredAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Items.Clear();
            return Task.CompletedTask;
        }
    }

    private sealed class EmptySecretStore : IAiSecretStore
    {
        public Task<string?> GetApiKeyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<bool> HasApiKeyAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SaveApiKeyAsync(string apiKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteApiKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
