using System.Net;
using System.Text;
using System.Text.Json;
using TrayTidy.Core;
using TrayTidy.Infrastructure.AI;

namespace TrayTidy.Infrastructure.AI.Tests;

public sealed class OpenAiCompatibleApplicationAdvisorTests
{
    [Fact]
    public async Task Bearer_header_is_set_and_local_app_key_is_not_sent()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(Response()));
        var advisor = CreateAdvisor(handler);
        var credential = Guid.NewGuid().ToString("N");
        var result = await advisor.AnalyzeAsync([Request()], Settings(), credential);

        Assert.Equal(AiAdvisorFailureKind.None, result.FailureKind);
        Assert.Equal("Bearer", handler.AuthorizationScheme);
        Assert.Equal(credential, handler.AuthorizationParameter);
        Assert.DoesNotContain("local-private-app-key", handler.RequestBody, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Users", handler.RequestBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Empty_api_key_does_not_set_authorization()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(Response()));
        await CreateAdvisor(handler).AnalyzeAsync([Request()], Settings(), string.Empty);
        Assert.Null(handler.AuthorizationScheme);
    }

    [Fact]
    public async Task External_cancellation_is_propagated()
    {
        var handler = new RecordingHandler(async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Response();
        });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateAdvisor(handler).AnalyzeAsync([Request()], Settings(), null, cancellation.Token));
    }

    [Fact]
    public async Task Timeout_returns_a_safe_failure()
    {
        var handler = new RecordingHandler(async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Response();
        });
        var result = await CreateAdvisor(handler).AnalyzeAsync([Request()], Settings() with
        {
            RequestTimeoutSeconds = 5
        }, null);
        Assert.Equal(AiAdvisorFailureKind.Timeout, result.FailureKind);
    }

    [Fact]
    public async Task Non_success_status_does_not_throw()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)));
        var result = await CreateAdvisor(handler).AnalyzeAsync([Request()], Settings(), null);
        Assert.Equal(AiAdvisorFailureKind.HttpError, result.FailureKind);
        Assert.Equal(502, result.HttpStatusCode);
    }

    [Fact]
    public async Task Oversized_response_is_rejected_without_exposing_content()
    {
        var sensitiveMarker = Guid.NewGuid().ToString("N");
        var oversizedResponse = sensitiveMarker + new string('x', OpenAiCompatibleApplicationAdvisor.MaximumResponseBytes);
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(oversizedResponse)
        }));
        var result = await CreateAdvisor(handler).AnalyzeAsync([Request()], Settings(), null);
        Assert.Equal(AiAdvisorFailureKind.ResponseTooLarge, result.FailureKind);
        Assert.DoesNotContain(sensitiveMarker, result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Disabled_ai_never_invokes_http()
    {
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("HTTP must not be called"));
        var result = await CreateAdvisor(handler).AnalyzeAsync([Request()], Settings() with { Enabled = false }, null);
        Assert.Equal(AiAdvisorFailureKind.Disabled, result.FailureKind);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Connection_test_validates_the_same_schema_as_analysis()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(Response()));

        var result = await CreateAdvisor(handler).TestConnectionAsync(Settings(), null);

        Assert.Equal(AiConnectionTestResult.Success, result);
        Assert.Contains("applications", handler.RequestBody!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connection_test_rejects_content_without_analysis_items()
    {
        var envelope = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = "{\"ok\":true}" } } }
        });
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/json")
        }));

        var result = await CreateAdvisor(handler).TestConnectionAsync(Settings(), null);

        Assert.Equal(AiConnectionTestResult.ProtocolIncompatible, result);
    }

    [Fact]
    public async Task Analysis_rejects_a_partial_items_response()
    {
        var first = Request();
        var second = first with
        {
            AppKey = "second-local-app-key",
            Descriptor = first.Descriptor with { RequestId = "a2", DisplayName = "Second" }
        };
        var handler = new RecordingHandler(_ => Task.FromResult(Response()));

        var result = await CreateAdvisor(handler).AnalyzeAsync([first, second], Settings(), null);

        Assert.Equal(AiAdvisorFailureKind.InvalidResponse, result.FailureKind);
        Assert.Empty(result.Insights);
    }

    [Fact]
    public async Task Streaming_response_is_reassembled_before_parsing()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(StreamingResponse()));

        var result = await CreateAdvisor(handler).AnalyzeAsync([Request()], Settings(), null);

        Assert.Equal(AiAdvisorFailureKind.None, result.FailureKind);
        Assert.Single(result.Insights);
        Assert.Contains("\"stream\":true", handler.RequestBody!, StringComparison.Ordinal);
        Assert.Contains("\"max_tokens\":8192", handler.RequestBody!, StringComparison.Ordinal);
        Assert.Contains("\"response_format\":{\"type\":\"json_object\"}", handler.RequestBody!,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task SiliconFlow_v4_flash_disables_unneeded_thinking()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(StreamingResponse()));
        var settings = Settings() with
        {
            EndpointUrl = "https://api.siliconflow.cn/v1/chat/completions",
            Model = "deepseek-ai/DeepSeek-V4-Flash",
            AllowRemoteEndpoint = true
        };

        var result = await CreateAdvisor(handler).AnalyzeAsync([Request()], settings, "credential");

        Assert.Equal(AiAdvisorFailureKind.None, result.FailureKind);
        Assert.Contains("\"enable_thinking\":false", handler.RequestBody!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Error_inside_successful_sse_response_is_reported_as_http_failure()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(StreamingErrorResponse()));

        var result = await CreateAdvisor(handler).AnalyzeAsync([Request()], Settings(), null);

        Assert.Equal(AiAdvisorFailureKind.HttpError, result.FailureKind);
    }

    [Fact]
    public async Task Streaming_wire_overhead_does_not_count_as_assistant_content()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(StreamingResponseWithLargeWireOverhead()));

        var result = await CreateAdvisor(handler).AnalyzeAsync([Request()], Settings(), null);

        Assert.Equal(AiAdvisorFailureKind.None, result.FailureKind);
        Assert.Single(result.Insights);
    }

    [Fact]
    public async Task Oversized_streaming_assistant_content_is_rejected()
    {
        var oversizedContent = new string('x', OpenAiCompatibleApplicationAdvisor.MaximumResponseBytes + 1);
        var eventStream = "data: " + JsonSerializer.Serialize(new
        {
            choices = new[] { new { delta = new { content = oversizedContent } } }
        }) + "\n\ndata: [DONE]\n\n";
        var handler = new RecordingHandler(_ => Task.FromResult(EventStreamResponse(eventStream)));

        var result = await CreateAdvisor(handler).AnalyzeAsync([Request()], Settings(), null);

        Assert.Equal(AiAdvisorFailureKind.ResponseTooLarge, result.FailureKind);
    }

    private static OpenAiCompatibleApplicationAdvisor CreateAdvisor(HttpMessageHandler handler) => new(
        new HttpClient(handler), new EndpointValidator(), new AiResponseParser());

    private static AiAdvisorSettings Settings() => new()
    {
        Enabled = true,
        EndpointUrl = "http://localhost:11434/v1/chat/completions",
        Model = "local-model",
        RequestTimeoutSeconds = 30
    };

    private static AiApplicationRequest Request() => new("local-private-app-key", new AiApplicationDescriptor
    {
        RequestId = "a1",
        DisplayName = "Sample",
        ExecutableFileName = "sample.exe",
        ProcessFileNames = ["sample.exe"],
        ProcessCount = 1,
        MemoryBucket = "100_to_499_mb",
        AgeBucket = "1_to_5_hours",
        LocalRecommendationLevel = "optional"
    });

    private static HttpResponseMessage Response()
    {
        var modelContent = ModelContent();
        var envelope = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = modelContent } } }
        });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope, Encoding.UTF8, "application/json") };
    }

    private static HttpResponseMessage StreamingResponse()
    {
        var modelContent = ModelContent();
        var midpoint = modelContent.Length / 2;
        var chunks = new[] { modelContent[..midpoint], modelContent[midpoint..] }
            .Select(content => "data: " + JsonSerializer.Serialize(new
            {
                choices = new[] { new { delta = new { content } } }
            }));
        var eventStream = string.Join("\n\n", chunks) + "\n\ndata: [DONE]\n\n";
        return EventStreamResponse(eventStream);
    }

    private static HttpResponseMessage StreamingResponseWithLargeWireOverhead()
    {
        var overheadEvent = "data: " + JsonSerializer.Serialize(new
        {
            choices = Array.Empty<object>(),
            padding = new string('p', 1024)
        }) + "\n\n";
        var eventStream = string.Concat(Enumerable.Repeat(overheadEvent, 300));
        var modelContent = ModelContent();
        eventStream += "data: " + JsonSerializer.Serialize(new
        {
            choices = new[] { new { delta = new { content = modelContent } } }
        }) + "\n\ndata: [DONE]\n\n";
        Assert.True(Encoding.UTF8.GetByteCount(eventStream) >
            OpenAiCompatibleApplicationAdvisor.MaximumResponseBytes);
        return EventStreamResponse(eventStream);
    }

    private static HttpResponseMessage StreamingErrorResponse()
    {
        var eventStream = "data: {\"code\":429,\"message\":\"rate limited\"}\n\ndata: [DONE]\n\n";
        return EventStreamResponse(eventStream);
    }

    private static HttpResponseMessage EventStreamResponse(string eventStream)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(eventStream, Encoding.UTF8)
        };
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
        return response;
    }

    private static string ModelContent() => JsonSerializer.Serialize(new
    {
        items = new[]
            {
                new
                {
                    id = "a1", identified_name = "Sample", description = "示例用途。",
                    advice = "unknown", advice_text = "如果无法确认用途，建议保留。",
                    confidence = "low", cautions = Array.Empty<string>()
                }
            }
    });

    private sealed class RecordingHandler(Func<CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public string? RequestBody { get; private set; }
        public string? AuthorizationScheme { get; private set; }
        public string? AuthorizationParameter { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            AuthorizationScheme = request.Headers.Authorization?.Scheme;
            AuthorizationParameter = request.Headers.Authorization?.Parameter;
            return await response(cancellationToken);
        }
    }
}
