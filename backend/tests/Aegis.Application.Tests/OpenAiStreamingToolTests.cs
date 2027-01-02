// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Text;
using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Chat;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Application.Voice;
using Aegis.Infrastructure.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class OpenAiStreamingToolTests
{
    [Fact]
    public async Task StreamingFunctionCallAndAnswerUseExactlyTwoRequests()
    {
        var handler = new SequenceHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var model = new OpenAIResponsesClient(http, Options.Create(new OpenAIOptions { ApiKey = "fake" }),
            metrics, NullLogger<OpenAIResponsesClient>.Instance);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([new EchoTool()]),
            NullLogger<AegisToolLoop>.Instance, metrics);
        var chunks = new List<ModelStreamChunk>();

        const string style = "instrução de estilo da conversa";
        var request = new ModelRequest("prompt", "use a ferramenta", ReplyStyleInstructions: style);
        await foreach (var chunk in loop.StreamAsync(request,
            new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "use a ferramenta"))) chunks.Add(chunk);

        Assert.Equal(2, handler.Calls);
        Assert.Equal("Feito", string.Concat(chunks.Where(chunk => !chunk.IsDone).Select(chunk => chunk.Content)));
        Assert.Equal(new[] { "started", "completed" }, chunks.Where(chunk => chunk.ToolStatus is not null).Select(chunk => chunk.ToolStatus!.State));
        Assert.True(chunks[^1].IsDone);
        Assert.Contains("function_call_output", handler.Requests[1]);
        Assert.All(handler.Requests, body =>
        {
            using var payload = JsonDocument.Parse(body);
            Assert.Equal(style, payload.RootElement.GetProperty("instructions").GetString());
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedSegmentArrivesBeforeTerminalResponseAndChangedFinalValuesFail(bool changeFinal)
    {
        var handler = new SegmentsHandler(changeFinal);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var model = new OpenAIResponsesClient(http, Options.Create(new OpenAIOptions { ApiKey = "fake" }), metrics, NullLogger<OpenAIResponsesClient>.Instance);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance, metrics);
        await using var stream = loop.StreamAsync(new("prompt", "pedido"), new(Guid.NewGuid(), Guid.NewGuid(), "pedido", "hands_free", Guid.NewGuid(), true)).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("Pois é, o Dr. Silva chegou às 15:30.", stream.Current.FinalSpeechSegment);
        Assert.False(stream.Current.IsDone);
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("Quer mais alguma coisa?", stream.Current.FinalSpeechSegment);
        if (changeFinal)
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await stream.MoveNextAsync());
        else
        {
            Assert.True(await stream.MoveNextAsync());
            Assert.True(stream.Current.IsDone);
            Assert.Equal("continue", stream.Current.VoiceContinuation);
            Assert.False(await stream.MoveNextAsync());
        }
        using var payload = JsonDocument.Parse(handler.Body!);
        Assert.False(payload.RootElement.GetProperty("parallel_tool_calls").GetBoolean());
        Assert.True(payload.RootElement.GetProperty("tools")[0].GetProperty("strict").GetBoolean());
        Assert.Equal("low", payload.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
    }

    [Fact]
    public async Task FirstVoiceSegmentAcceptsBeforeCompletionAndUsesSingleFunctionContract()
    {
        var handler = new SegmentsHandler(false);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var model = new OpenAIResponsesClient(http, Options.Create(new OpenAIOptions {
            ApiKey = "fake", StoreResponses = true }), metrics, NullLogger<OpenAIResponsesClient>.Instance);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance, metrics);
        var accepted = 0;
        await using var stream = loop.StreamAsync(new("prompt", "pedido"),
            new(Guid.NewGuid(), Guid.NewGuid(), "pedido", "hands_free", Guid.NewGuid(), true,
                (_, _) => { accepted++; return Task.CompletedTask; })).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("Pois é, o Dr. Silva chegou às 15:30.", stream.Current.FinalSpeechSegment);
        Assert.Equal(1, accepted);
        Assert.True(await stream.MoveNextAsync());
        Assert.True(await stream.MoveNextAsync());
        Assert.True(stream.Current.IsDone);
        Assert.Equal(1, accepted);
        Assert.False(await stream.MoveNextAsync());
        using var payload = JsonDocument.Parse(handler.Body!);
        Assert.False(payload.RootElement.GetProperty("parallel_tool_calls").GetBoolean());
        Assert.False(payload.RootElement.GetProperty("store").GetBoolean());
        var tools = payload.RootElement.GetProperty("tools").EnumerateArray().ToArray();
        var ignore = Assert.Single(tools, tool => tool.GetProperty("name").GetString() == HandsFreeDirection.IgnoreToolName);
        Assert.True(ignore.GetProperty("strict").GetBoolean());
    }

    [Fact]
    public async Task LateIgnoreViolatesSingleFunctionContractAfterIrrevocableSegment()
    {
        var handler = new SegmentsHandler(false, lateIgnore: true);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var model = new OpenAIResponsesClient(http, Options.Create(new OpenAIOptions { ApiKey = "fake" }),
            metrics, NullLogger<OpenAIResponsesClient>.Instance);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance, metrics);
        var accepted = 0;
        await using var stream = loop.StreamAsync(new("prompt", "pedido"),
            new(Guid.NewGuid(), Guid.NewGuid(), "pedido", "hands_free", Guid.NewGuid(), true,
                (_, _) => { accepted++; return Task.CompletedTask; })).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        Assert.NotNull(stream.Current.FinalSpeechSegment);
        Assert.Equal(1, accepted);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await stream.MoveNextAsync());
        Assert.Equal(1, accepted);
    }



    [Fact]
    public async Task FailedPythonToolStreamRedactsPartialCodeFromAudit()
    {
        using var http = new HttpClient(new FailedPythonStreamHandler()) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var model = new OpenAIResponsesClient(http, Options.Create(new OpenAIOptions { ApiKey = "fake" }),
            metrics, NullLogger<OpenAIResponsesClient>.Instance);
        var failure = await Assert.ThrowsAsync<LlmRequestException>(async () =>
        {
            await foreach (var _ in model.RespondWithToolsStreamAsync(new(new("identidade", "Calcule."), [], 1))) { }
        });

        Assert.Equal("[python_tool_response_redacted]", failure.AuditData.ResponseBody);
        Assert.DoesNotContain("PRIVATE_SCRIPT", JsonSerializer.Serialize(failure.AuditData));
    }

    private sealed class FailedPythonStreamHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string body = """
                data: {"type":"response.output_item.added","item":{"type":"function_call","id":"s1","name": "run_python"}}

                data: {"type":"response.function_call_arguments.delta","item_id":"s1","delta":"PRIVATE_SCRIPT"}

                data: {"type":"error"}

                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body + "\n", Encoding.UTF8, "text/event-stream")
            });
        }
    }

    [Fact]
    public async Task DelegationAnnouncementIsReleasedFromTheArgumentDeltasBeforeTheBriefEnds()
    {
        var handler = new DelegationHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var model = new OpenAIResponsesClient(http, Options.Create(new OpenAIOptions { ApiKey = "fake" }), metrics, NullLogger<OpenAIResponsesClient>.Instance);
        var chunks = new List<ModelToolStreamChunk>();
        await foreach (var chunk in model.RespondWithToolsStreamAsync(
            new ModelToolRequest(new ModelRequest("prompt", "pedido"), [ResearchDelegation.Definition])))
            chunks.Add(chunk);
        var early = chunks.Where(c => c.EarlyIntent is not null).ToArray();
        Assert.Equal("Vou conferir o que dizem as fontes.", Assert.Single(early).EarlyIntent);
        Assert.True(chunks.IndexOf(early[0]) < chunks.FindIndex(c => c.IsDone));
    }

    private sealed class DelegationHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var args = JsonSerializer.Serialize(new { intent = "Vou conferir o que dizem as fontes.", brief = "Pesquise o que as fontes dizem." });
            var lines = new object[]
            {
                new { type = "response.output_item.added", item = new { type = "function_call", id = "item-1", name = ResearchDelegation.ToolName } },
                new { type = "response.function_call_arguments.delta", item_id = "item-1", delta = "{\"intent\":\"Vou conferir o que di" },
                new { type = "response.function_call_arguments.delta", item_id = "item-1", delta = "zem as fontes.\",\"brief\":\"Pesquise" },
                new { type = "response.function_call_arguments.delta", item_id = "item-1", delta = " o que as fontes dizem.\"}" },
                new { type = "response.completed", response = new { id = "response-1", model = "gpt-6-luna", output = new[] { new { type = "function_call",
                    call_id = "call-1", name = ResearchDelegation.ToolName, arguments = args } } } }
            };
            var body = string.Concat(lines.Select(line => "data: " + JsonSerializer.Serialize(line) + "\n\n"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") });
        }
    }

    private sealed class SegmentsHandler(bool changeFinal, bool lateIgnore = false) : HttpMessageHandler
    {
        public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var args = new { segments = new[] { "Pois é, o Dr. Silva chegou às 15:30.", "Quer mais alguma coisa?" }, continuation = "continue" };
            var lines = new List<object>
            {
                new { type = "response.output_item.added", item = new { type = "function_call", id = "item-1", name = FinalSpeechSegments.ToolName } },
                new { type = "response.function_call_arguments.delta", item_id = "item-1", delta = "{\"segments\":[\"Pois é, o Dr. Silva chegou às 15:30.\"," },
                new { type = "response.function_call_arguments.delta", item_id = "item-1", delta = "\"Quer mais alguma coisa?\"],\"continuation\":\"continue\"}" },
                new { type = "response.completed", response = new { id = "response-1", model = "gpt-6-luna", output = new[] { new { type = "function_call", call_id = "call-1", name = FinalSpeechSegments.ToolName,
                    arguments = JsonSerializer.Serialize(changeFinal ? new { segments = new[] { "Texto substituído.", "Quer mais alguma coisa?" }, continuation = "continue" } : args) } } } }
            };
            if (lateIgnore)
                lines.Insert(2, new { type = "response.output_item.added", item = new { type = "function_call", id = "item-2", name = HandsFreeDirection.IgnoreToolName } });
            var body = string.Concat(lines.Select(line => "data: " + JsonSerializer.Serialize(line) + "\n\n"));
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
        }
    }

    private sealed class EchoTool : IAegisTool
    {
        public string Name => "echo";
        public string Description => "Echo";
        public JsonElement ParametersSchema => JsonSerializer.SerializeToElement(new { type = "object" });
        public Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AegisToolResult(true, "{\"ok\":true}"));
    }

    private sealed class SequenceHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public List<string> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var body = Calls++ == 0
                ? "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"r1\",\"model\":\"gpt-6-luna\",\"output\":[{\"type\":\"function_call\",\"call_id\":\"c1\",\"name\":\"echo\",\"arguments\":\"{}\"}]}}\n\ndata: [DONE]\n\n"
                : "data: {\"type\":\"response.output_text.delta\",\"delta\":\"Feito\"}\n\ndata: {\"type\":\"response.completed\",\"response\":{\"id\":\"r2\",\"model\":\"gpt-6-luna\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"Feito\"}]}]}}\n\ndata: [DONE]\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/event-stream")
            };
        }
    }
}
