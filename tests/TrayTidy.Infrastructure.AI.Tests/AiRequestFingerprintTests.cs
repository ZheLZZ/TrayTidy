using TrayTidy.Core;
using TrayTidy.Infrastructure.AI;

namespace TrayTidy.Infrastructure.AI.Tests;

public sealed class AiRequestFingerprintTests
{
    [Fact]
    public void Model_endpoint_prompt_and_activity_state_affect_cache_identity()
    {
        var endpointOne = new Uri("https://one.example.com/v1/chat/completions");
        var endpointTwo = new Uri("https://two.example.com/v1/chat/completions");
        var providerOne = AiRequestFingerprint.CreateProviderFingerprint(endpointOne, "model-a");
        var providerTwo = AiRequestFingerprint.CreateProviderFingerprint(endpointTwo, "model-a");
        var providerThree = AiRequestFingerprint.CreateProviderFingerprint(endpointOne, "model-b");
        var providerWithNewPrompt = AiRequestFingerprint.CreateProviderFingerprint(
            endpointOne, "model-a", "traytidy-ai-advice-v2");
        Assert.NotEqual(providerOne, providerTwo);
        Assert.NotEqual(providerOne, providerThree);
        Assert.NotEqual(providerOne, providerWithNewPrompt);

        var descriptor = Descriptor();
        Assert.NotEqual(
            AiRequestFingerprint.CreateCacheKey(descriptor, providerOne),
            AiRequestFingerprint.CreateCacheKey(descriptor with { IsForeground = true }, providerOne));
        Assert.NotEqual(
            AiRequestFingerprint.CreateCacheKey(descriptor, providerOne),
            AiRequestFingerprint.CreateCacheKey(descriptor, providerTwo));
    }

    [Fact]
    public void Api_key_is_not_part_of_provider_or_cache_fingerprint_contract()
    {
        var descriptor = Descriptor();
        var provider = AiRequestFingerprint.CreateProviderFingerprint(
            new Uri("http://localhost:11434/v1/chat/completions"), "model");
        var cacheKey = AiRequestFingerprint.CreateCacheKey(descriptor, provider);
        Assert.Equal(64, provider.Length);
        Assert.Equal(64, cacheKey.Length);
        Assert.DoesNotContain("secret", provider + cacheKey, StringComparison.OrdinalIgnoreCase);
    }

    private static AiApplicationDescriptor Descriptor() => new()
    {
        RequestId = "a1",
        DisplayName = "Sample",
        ExecutableFileName = "sample.exe",
        ProcessFileNames = ["sample.exe"],
        ProcessCount = 1,
        MemoryBucket = "100_to_499_mb",
        AgeBucket = "1_to_5_hours",
        LocalRecommendationLevel = RecommendationLevel.Optional.ToString().ToLowerInvariant()
    };
}
