using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TrayTidy.Core;

namespace TrayTidy.Infrastructure.AI;

public sealed record EndpointValidationResult(bool IsValid, Uri? Endpoint, bool IsLoopback, string ErrorMessage)
{
    public static EndpointValidationResult Invalid(string message) => new(false, null, false, message);
}

public sealed class EndpointValidator
{
    public EndpointValidationResult Validate(string? endpointUrl, bool allowRemoteEndpoint)
    {
        if (!Uri.TryCreate(endpointUrl?.Trim(), UriKind.Absolute, out var endpoint))
            return EndpointValidationResult.Invalid("请输入完整的模型接口地址。");
        if (!endpoint.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !endpoint.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return EndpointValidationResult.Invalid("模型接口只支持 HTTP 或 HTTPS。");
        if (!string.IsNullOrEmpty(endpoint.UserInfo))
            return EndpointValidationResult.Invalid("模型接口地址不能包含用户名或密码。");
        if (!string.IsNullOrEmpty(endpoint.Fragment))
            return EndpointValidationResult.Invalid("模型接口地址不能包含片段标识。");
        if (!string.IsNullOrEmpty(endpoint.Query))
            return EndpointValidationResult.Invalid("模型接口地址不能包含查询参数；凭据不能放入 URL。");
        if (!endpoint.AbsolutePath.TrimEnd('/').EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return EndpointValidationResult.Invalid(
                "请填写完整的 Chat Completions 地址（应以 /chat/completions 结尾）。");

        if (endpoint.IsLoopback)
            return new EndpointValidationResult(true, endpoint, true, string.Empty);
        if (endpoint.Scheme != Uri.UriSchemeHttps)
            return EndpointValidationResult.Invalid("远程模型接口必须使用 HTTPS。");
        if (!allowRemoteEndpoint)
            return EndpointValidationResult.Invalid("使用远程模型接口前需要明确确认。");
        return new EndpointValidationResult(true, endpoint, false, string.Empty);
    }
}

public static class AiRequestFingerprint
{
    public const string PromptVersion = "traytidy-ai-advice-v1";

    public static string CreateProviderFingerprint(
        Uri endpoint,
        string model,
        string promptVersion = PromptVersion) => Hash(new
        {
            endpoint = NormalizeEndpoint(endpoint),
            model = model.Trim(),
            prompt_version = promptVersion
        });

    public static string CreateCacheKey(
        AiApplicationDescriptor descriptor,
        string providerFingerprint,
        string promptVersion = PromptVersion) => Hash(new
        {
            descriptor.DisplayName,
            descriptor.ExecutableFileName,
            descriptor.ProcessFileNames,
            descriptor.ProductName,
            descriptor.FileDescription,
            descriptor.CompanyName,
            descriptor.PackageFamilyName,
            descriptor.ProcessCount,
            descriptor.MemoryBucket,
            descriptor.CpuActive,
            descriptor.IoActive,
            descriptor.HasVisibleWindow,
            descriptor.IsForeground,
            descriptor.HasModalWindow,
            descriptor.HasActiveChildProcess,
            descriptor.AgeBucket,
            descriptor.LocalRecommendationLevel,
            descriptor.CloseCount,
            descriptor.KeepCount,
            provider_fingerprint = providerFingerprint,
            prompt_version = promptVersion
        });

    private static string NormalizeEndpoint(Uri endpoint)
    {
        var builder = new UriBuilder(endpoint)
        {
            Host = endpoint.IdnHost.ToLowerInvariant(),
            Fragment = string.Empty,
            UserName = string.Empty,
            Password = string.Empty
        };
        return builder.Uri.AbsoluteUri;
    }

    private static string Hash<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
