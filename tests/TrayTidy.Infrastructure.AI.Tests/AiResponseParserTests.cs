using System.Text.Json;
using TrayTidy.Infrastructure.AI;

namespace TrayTidy.Infrastructure.AI.Tests;

public sealed class AiResponseParserTests
{
    private readonly AiResponseParser _parser = new();
    private readonly Dictionary<string, string> _ids = new() { ["a1"] = "app-1", ["a2"] = "app-2" };

    [Fact]
    public void Valid_json_is_parsed()
    {
        var item = Assert.Single(_parser.Parse(Response(Item("a1")), _ids, "provider", AiTestData.Now));
        Assert.Equal("app-1", item.AppKey);
        Assert.Equal(TrayTidy.Core.AiAdviceKind.CloseIfUnused, item.Advice);
    }

    [Fact]
    public void Json_code_fence_is_supported()
    {
        var content = $"```json\n{Response(Item("a1"))}\n```";
        Assert.Single(_parser.Parse(content, _ids, "provider", AiTestData.Now));
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{}")]
    public void Invalid_json_or_shape_is_ignored(string content) =>
        Assert.Empty(_parser.Parse(content, _ids, "provider", AiTestData.Now));

    [Fact]
    public void Unknown_advice_value_is_safely_downgraded()
    {
        var insight = Assert.Single(_parser.Parse(Response(Item("a1", advice: "close_now")), _ids,
            "provider", AiTestData.Now));
        Assert.Equal(TrayTidy.Core.AiAdviceKind.Unknown, insight.Advice);
        Assert.DoesNotContain("关闭", insight.AdviceText, StringComparison.Ordinal);
    }

    [Fact]
    public void Keep_advice_with_conflicting_close_text_is_safely_replaced()
    {
        var insight = Assert.Single(_parser.Parse(Response(Item("a1", advice: "keep_running",
            adviceText: "建议关闭这个应用。")), _ids, "provider", AiTestData.Now));
        Assert.Equal(TrayTidy.Core.AiAdviceKind.KeepRunning, insight.Advice);
        Assert.DoesNotContain("关闭", insight.AdviceText, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_required_field_is_rejected()
    {
        var item = new { id = "a1", description = "用途", advice = "unknown", advice_text = "如果不确定就保留", confidence = "low", cautions = Array.Empty<string>() };
        Assert.Empty(_parser.Parse(Response(item), _ids, "provider", AiTestData.Now));
    }

    [Fact]
    public void Duplicate_id_rejects_every_duplicate_entry()
    {
        var content = JsonSerializer.Serialize(new { items = new[] { Item("a1"), Item("a1") } });
        Assert.Empty(_parser.Parse(content, _ids, "provider", AiTestData.Now));
    }

    [Fact]
    public void Unknown_id_is_ignored() =>
        Assert.Empty(_parser.Parse(Response(Item("unknown")), _ids, "provider", AiTestData.Now));

    [Fact]
    public void Oversized_text_and_cautions_are_truncated()
    {
        var item = Item("a1", identifiedName: new string('n', 300), description: new string('d', 900),
            adviceText: new string('a', 700), cautions: [new string('c', 400), "two", "three"]);
        var insight = Assert.Single(_parser.Parse(Response(item), _ids, "provider", AiTestData.Now));
        Assert.True(insight.IdentifiedName.Length <= AiResponseParser.IdentifiedNameLimit);
        Assert.True(insight.Description.Length <= AiResponseParser.DescriptionLimit);
        Assert.True(insight.AdviceText.Length <= AiResponseParser.AdviceTextLimit + 12);
        Assert.Equal(2, insight.Cautions.Count);
        Assert.All(insight.Cautions, value => Assert.True(value.Length <= AiResponseParser.CautionLimit));
    }

    [Fact]
    public void Invalid_advice_in_other_item_is_safely_downgraded()
    {
        var content = JsonSerializer.Serialize(new { items = new object[] { Item("a1"), Item("a2", advice: "unsafe") } });
        var insights = _parser.Parse(content, _ids, "provider", AiTestData.Now);
        Assert.Equal(2, insights.Count);
        Assert.Equal(TrayTidy.Core.AiAdviceKind.Unknown,
            Assert.Single(insights, item => item.AppKey == "app-2").Advice);
    }

    [Fact]
    public void Camel_case_aliases_and_optional_cautions_are_supported()
    {
        var content = JsonSerializer.Serialize(new
        {
            results = new[]
            {
                new
                {
                    requestId = "a1",
                    identifiedName = "Sample",
                    description = "示例用途。",
                    recommendation = "KEEP",
                    recommendationText = "建议保留。",
                    confidence = "MEDIUM"
                }
            }
        });

        var insight = Assert.Single(_parser.Parse(content, _ids, "provider", AiTestData.Now));
        Assert.Equal(TrayTidy.Core.AiAdviceKind.KeepRunning, insight.Advice);
        Assert.Empty(insight.Cautions);
    }

    [Fact]
    public void Prose_wrapped_json_is_supported()
    {
        var content = $"结果如下：{Response(Item("a1"))}，以上。";

        Assert.Single(_parser.Parse(content, _ids, "provider", AiTestData.Now));
    }

    private static string Response(object item) => JsonSerializer.Serialize(new { items = new[] { item } });

    private static object Item(
        string id,
        string advice = "close_if_unused",
        string identifiedName = "Sample",
        string description = "示例用途说明。",
        string adviceText = "如果当前不再使用，可以考虑关闭。",
        string[]? cautions = null) => new
        {
            id,
            identified_name = identifiedName,
            description,
            advice,
            advice_text = adviceText,
            confidence = "medium",
            cautions = cautions ?? ["先确认是否仍需使用"]
        };
}
