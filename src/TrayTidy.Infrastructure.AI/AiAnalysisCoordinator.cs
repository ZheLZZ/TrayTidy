using TrayTidy.Core;

namespace TrayTidy.Infrastructure.AI;

public sealed class AiAnalysisCoordinator : IAiAnalysisCoordinator
{
    private readonly AiPayloadSanitizer _sanitizer;
    private readonly EndpointValidator _endpointValidator;
    private readonly AiAdviceSafetyFilter _safetyFilter;
    private readonly IAiApplicationAdvisor _advisor;
    private readonly IAiInsightCacheRepository _cache;
    private readonly IAiSecretStore _secretStore;
    private readonly TimeProvider _timeProvider;

    public AiAnalysisCoordinator(
        AiPayloadSanitizer sanitizer,
        EndpointValidator endpointValidator,
        AiAdviceSafetyFilter safetyFilter,
        IAiApplicationAdvisor advisor,
        IAiInsightCacheRepository cache,
        IAiSecretStore secretStore,
        TimeProvider? timeProvider = null)
    {
        _sanitizer = sanitizer;
        _endpointValidator = endpointValidator;
        _safetyFilter = safetyFilter;
        _advisor = advisor;
        _cache = cache;
        _secretStore = secretStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<AiApplicationInsight>> LoadCachedAsync(
        IReadOnlyList<ApplicationGroup> applications,
        AiAdvisorSettings settings,
        CancellationToken cancellationToken = default)
    {
        settings = settings.Normalize();
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Model)) return [];
        var validation = _endpointValidator.Validate(settings.EndpointUrl, settings.AllowRemoteEndpoint);
        if (!validation.IsValid || validation.Endpoint is null) return [];

        var now = _timeProvider.GetUtcNow();
        await _cache.DeleteExpiredAsync(now, cancellationToken).ConfigureAwait(false);
        var fingerprint = AiRequestFingerprint.CreateProviderFingerprint(validation.Endpoint, settings.Model);
        var requests = BuildRequests(applications);
        var result = new List<AiApplicationInsight>();
        foreach (var pair in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = AiRequestFingerprint.CreateCacheKey(pair.Request.Descriptor, fingerprint);
            var cached = await _cache.GetAsync(cacheKey, now, cancellationToken).ConfigureAwait(false);
            if (cached is null || !cached.ProviderFingerprint.Equals(fingerprint, StringComparison.Ordinal))
                continue;
            var insight = cached.Insight with
            {
                AppKey = pair.Application.AppKey,
                FromCache = true,
                ProviderFingerprint = fingerprint
            };
            result.Add(_safetyFilter.Apply(pair.Application, insight));
        }
        return result;
    }

    public async Task<AiAnalysisSummary> AnalyzeAsync(
        IReadOnlyList<ApplicationGroup> applications,
        AiAdvisorSettings settings,
        IProgress<AiInsightUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        settings = settings.Normalize();
        if (!settings.Enabled) return new AiAnalysisSummary(0, 0, AiAdvisorFailureKind.Disabled);
        var validation = _endpointValidator.Validate(settings.EndpointUrl, settings.AllowRemoteEndpoint);
        if (!validation.IsValid || validation.Endpoint is null || string.IsNullOrWhiteSpace(settings.Model))
            return new AiAnalysisSummary(0, 0, AiAdvisorFailureKind.InvalidConfiguration);

        var now = _timeProvider.GetUtcNow();
        await _cache.DeleteExpiredAsync(now, cancellationToken).ConfigureAwait(false);
        var fingerprint = AiRequestFingerprint.CreateProviderFingerprint(validation.Endpoint, settings.Model);
        var requests = BuildRequests(applications);
        var pending = new List<RequestContext>();
        var cacheHits = 0;
        foreach (var pair in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = AiRequestFingerprint.CreateCacheKey(pair.Request.Descriptor, fingerprint);
            var cached = await _cache.GetAsync(cacheKey, now, cancellationToken).ConfigureAwait(false);
            if (cached is null || !cached.ProviderFingerprint.Equals(fingerprint, StringComparison.Ordinal))
            {
                pending.Add(pair with { CacheKey = cacheKey });
                continue;
            }

            var insight = _safetyFilter.Apply(pair.Application, cached.Insight with
            {
                AppKey = pair.Application.AppKey,
                FromCache = true,
                ProviderFingerprint = fingerprint
            });
            cacheHits++;
            progress?.Report(new AiInsightUpdate(pair.Application.AppKey, insight));
        }

        if (pending.Count == 0) return new AiAnalysisSummary(cacheHits, 0);
        var apiKey = await _secretStore.GetApiKeyAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var advisorResult = await _advisor.AnalyzeAsync(
            pending.Select(item => item.Request).ToList(), settings, apiKey, cancellationToken)
            .ConfigureAwait(false);
        if (advisorResult.FailureKind != AiAdvisorFailureKind.None)
            return new AiAnalysisSummary(cacheHits, 0, advisorResult.FailureKind);

        var contexts = pending.ToDictionary(item => item.Application.AppKey, StringComparer.OrdinalIgnoreCase);
        var remoteCount = 0;
        foreach (var modelInsight in advisorResult.Insights)
        {
            if (!contexts.TryGetValue(modelInsight.AppKey, out var context)) continue;
            var insight = _safetyFilter.Apply(context.Application, modelInsight with
            {
                AppKey = context.Application.AppKey,
                FromCache = false,
                ProviderFingerprint = fingerprint
            });
            var createdAt = _timeProvider.GetUtcNow();
            await _cache.UpsertAsync(new AiInsightCacheEntry(
                context.CacheKey,
                context.Application.AppKey,
                fingerprint,
                insight,
                createdAt,
                createdAt.AddDays(settings.CacheTtlDays)), cancellationToken).ConfigureAwait(false);
            remoteCount++;
            progress?.Report(new AiInsightUpdate(context.Application.AppKey, insight));
        }
        return new AiAnalysisSummary(cacheHits, remoteCount);
    }

    private List<RequestContext> BuildRequests(IReadOnlyList<ApplicationGroup> applications) => applications
        .Select((application, index) => new RequestContext(
            application,
            _sanitizer.Build(application, $"a{index + 1}"),
            string.Empty))
        .ToList();

    private sealed record RequestContext(
        ApplicationGroup Application,
        AiApplicationRequest Request,
        string CacheKey);
}
