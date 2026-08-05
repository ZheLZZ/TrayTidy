using System.Text.Json;
using TrayTidy.Core;

namespace TrayTidy.Infrastructure.AI;

public sealed class AiResponseParser
{
    public const int IdentifiedNameLimit = 120;
    public const int DescriptionLimit = 360;
    public const int AdviceTextLimit = 280;
    public const int CautionLimit = 160;

    private static readonly string[] ForbiddenOutputTerms =
    [
        "肯定安全", "可以无损关闭", "立即结束进程", "立即关闭进程", "taskkill", "powershell",
        "cmd.exe", "PID", "进程号", "命令行", "执行命令", "运行脚本", "脚本命令"
    ];

    public IReadOnlyList<AiApplicationInsight> Parse(
        string? content,
        IReadOnlyDictionary<string, string> appKeysByRequestId,
        string providerFingerprint,
        DateTimeOffset generatedAtUtc)
    {
        var json = RemoveCodeFence(content);
        if (json.Length == 0) return [];

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 16
            });
            if (!TryReadItems(document.RootElement, out var items))
                return [];

            var duplicateIds = items.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object)
                .Select(item => ReadRequiredString(item, "id", "request_id", "requestId"))
                .Where(id => id is not null)
                .GroupBy(id => id!, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.Ordinal);

            var result = new List<AiApplicationInsight>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var id = ReadRequiredString(item, "id", "request_id", "requestId");
                if (id is null || duplicateIds.Contains(id) ||
                    !appKeysByRequestId.TryGetValue(id, out var appKey))
                    continue;

                var identifiedName = ReadRequiredString(item, "identified_name", "identifiedName", "name");
                var description = ReadRequiredString(item, "description");
                var adviceValue = ReadRequiredString(item, "advice", "recommendation");
                var adviceText = ReadRequiredString(item, "advice_text", "adviceText", "recommendation_text",
                    "recommendationText");
                var confidenceValue = ReadRequiredString(item, "confidence");
                if (identifiedName is null || description is null)
                    continue;
                var advice = TryParseAdvice(adviceValue, out var parsedAdvice)
                    ? parsedAdvice
                    : AiAdviceKind.Unknown;
                var confidence = TryParseConfidence(confidenceValue, out var parsedConfidence)
                    ? parsedConfidence
                    : RecommendationConfidence.Low;
                adviceText ??= SafeDefaultAdvice(advice);

                if (advice != AiAdviceKind.CloseIfUnused &&
                    adviceText.Contains("关闭", StringComparison.Ordinal))
                    adviceText = SafeDefaultAdvice(advice);

                var fields = new[] { identifiedName, description, adviceText };
                if (fields.Any(ContainsForbiddenOutput)) continue;
                var cautions = ReadCautions(item)
                    .Select(value => AiPayloadSanitizer.Clean(value, CautionLimit))
                    .Where(value => value.Length > 0 && !ContainsForbiddenOutput(value))
                    .Distinct(StringComparer.Ordinal)
                    .Take(2)
                    .ToList();

                result.Add(new AiApplicationInsight
                {
                    AppKey = appKey,
                    IdentifiedName = AiPayloadSanitizer.Clean(identifiedName, IdentifiedNameLimit),
                    Description = AiPayloadSanitizer.Clean(description, DescriptionLimit),
                    Advice = advice,
                    AdviceText = AiPayloadSanitizer.Clean(EnsureConditionalAdvice(
                        AiPayloadSanitizer.Clean(adviceText, AdviceTextLimit), advice), AdviceTextLimit),
                    Confidence = confidence,
                    Cautions = cautions,
                    GeneratedAtUtc = generatedAtUtc,
                    FromCache = false,
                    ProviderFingerprint = providerFingerprint
                });
            }
            return result;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string RemoveCodeFence(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return string.Empty;
        var value = content.Trim();
        if (value.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = value.IndexOf('\n');
            var lastFence = value.LastIndexOf("```", StringComparison.Ordinal);
            if (firstLineEnd < 0 || lastFence <= firstLineEnd) return string.Empty;
            value = value[(firstLineEnd + 1)..lastFence].Trim();
        }
        if (value.StartsWith('{') && value.EndsWith('}')) return value;
        var firstBrace = value.IndexOf('{');
        var lastBrace = value.LastIndexOf('}');
        return firstBrace >= 0 && lastBrace > firstBrace
            ? value[firstBrace..(lastBrace + 1)]
            : value;
    }

    private static bool TryReadItems(JsonElement root, out JsonElement items)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            items = root;
            return true;
        }
        if (TryGetProperty(root, out items, "items", "applications", "results") &&
            items.ValueKind == JsonValueKind.Array)
            return true;
        items = default;
        return false;
    }

    private static string? ReadRequiredString(JsonElement item, params string[] names)
    {
        if (!TryGetProperty(item, out var property, names) || property.ValueKind != JsonValueKind.String)
            return null;
        var value = property.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static bool TryGetProperty(JsonElement item, out JsonElement value, params string[] names)
    {
        foreach (var name in names)
            if (item.TryGetProperty(name, out value))
                return true;
        if (item.ValueKind == JsonValueKind.Object)
            foreach (var property in item.EnumerateObject())
                if (names.Any(name => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    value = property.Value;
                    return true;
                }
        value = default;
        return false;
    }

    private static IEnumerable<string?> ReadCautions(JsonElement item)
    {
        if (!TryGetProperty(item, out var cautions, "cautions", "warnings", "notes")) return [];
        if (cautions.ValueKind == JsonValueKind.String) return [cautions.GetString()];
        return cautions.ValueKind == JsonValueKind.Array
            ? cautions.EnumerateArray()
                .Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString())
                .ToList()
            : [];
    }

    private static bool TryParseAdvice(string? value, out AiAdviceKind advice)
    {
        advice = value?.Trim().ToLowerInvariant() switch
        {
            "keep_running" or "keep" or "保留" or "建议保留" => AiAdviceKind.KeepRunning,
            "close_if_unused" or "close if unused" or "可考虑关闭" or "不使用时关闭" =>
                AiAdviceKind.CloseIfUnused,
            "unknown" or "uncertain" or "未知" or "不确定" => AiAdviceKind.Unknown,
            _ => (AiAdviceKind)(-1)
        };
        return Enum.IsDefined(advice);
    }

    private static bool TryParseConfidence(string? value, out RecommendationConfidence confidence)
    {
        confidence = value?.Trim().ToLowerInvariant() switch
        {
            "high" or "高" or "较高" => RecommendationConfidence.High,
            "medium" or "中" or "中等" => RecommendationConfidence.Medium,
            "low" or "低" or "较低" => RecommendationConfidence.Low,
            _ => (RecommendationConfidence)(-1)
        };
        return Enum.IsDefined(confidence);
    }

    private static bool ContainsForbiddenOutput(string value) =>
        ForbiddenOutputTerms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static string EnsureConditionalAdvice(string value, AiAdviceKind advice)
    {
        if (value.StartsWith("如果", StringComparison.Ordinal) ||
            value.StartsWith("若", StringComparison.Ordinal) ||
            value.StartsWith("如", StringComparison.Ordinal) ||
            value.Contains("未使用", StringComparison.Ordinal) ||
            value.Contains("不再需要", StringComparison.Ordinal))
            return value;
        return advice switch
        {
            AiAdviceKind.CloseIfUnused => $"如果当前不再使用，{value}",
            AiAdviceKind.KeepRunning => $"如果仍需使用，{value}",
            _ => $"如果无法确认用途，{value}"
        };
    }

    private static string SafeDefaultAdvice(AiAdviceKind advice) => advice switch
    {
        AiAdviceKind.CloseIfUnused => "如果当前不再使用，可以考虑关闭。",
        AiAdviceKind.KeepRunning => "如果仍需使用，建议继续保留。",
        _ => "如果无法确认用途，建议继续保留。"
    };
}
