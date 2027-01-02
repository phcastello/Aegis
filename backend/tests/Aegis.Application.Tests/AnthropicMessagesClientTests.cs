// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Text;
using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Infrastructure.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class AnthropicMessagesClientTests
{
    private static readonly ModelToolRequest Search = new(new("system", "private request"), [], NativeSearchActionBudget: 20);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausedSearchResumesWithEvidenceAndNoPrivateDataInAudit(bool stream)
    {
        var handler = new Handler((index, body) =>
        {
            Assert.Equal(stream, body.GetProperty("stream").GetBoolean());
            var messages = body.GetProperty("messages");
            Assert.Equal(index + 1, messages.GetArrayLength());
            Assert.Equal(20, body.GetProperty("tools")[0].GetProperty("max_uses").GetInt32());
            if (index == 0)
                return Reply(stream, "pause_turn",
                    new { type = "thinking", thinking = "private notes", signature = "opaque" },
                    new { type = "server_tool_use", name = "web_search", id = "srvtoolu_1", input = new { query = "news" } });
            Assert.Equal("opaque", messages[1].GetProperty("content")[0].GetProperty("signature").GetString());
            return Reply(stream, "end_turn",
                new { type = "web_search_tool_result", tool_use_id = "srvtoolu_1", content = new[]
                    { new { type = "web_search_result", url = "https://example.com/news", title = "Report", encrypted_content = "secret" } } },
                new { type = "text", text = "Resultado", citations = new[]
                    { new { type = "web_search_result_location", url = "https://example.com/news", title = "Report", encrypted_index = "secret" } } });
        });
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var client = Claude(http, metrics);
        LlmRequestAuditData audit;
        string? metadata;
        IReadOnlyList<JsonElement> items;
        if (stream)
        {
            var chunks = new List<ModelToolStreamChunk>();
            await foreach (var chunk in client.RespondWithToolsStreamAsync(Search)) chunks.Add(chunk);
            Assert.True(chunks[^1].IsDone);
            Assert.Equal("Resultado", string.Concat(chunks.Select(c => c.Content)));
            Assert.Contains(chunks, c => c.ToolStatus?.State == "completed");
            audit = chunks[^1].AuditData!;
            metadata = chunks[^1].MetadataJson;
            items = chunks[^1].OutputItems;
        }
        else
        {
            var answer = await client.RespondWithToolsAsync(Search);
            Assert.Equal("Resultado", answer.Content);
            audit = answer.AuditData;
            metadata = answer.MetadataJson;
            items = answer.OutputItems;
        }
        Assert.Single(items, item => item.GetProperty("type").GetString() == "web_search_call");
        Assert.Equal(2, handler.Count);
        Assert.Contains("https://example.com/news", metadata);
        using var data = JsonDocument.Parse(metadata!);
        Assert.Equal(8, data.RootElement.GetProperty("usage").GetProperty("input_tokens").GetInt64());
        Assert.Equal("anthropic", audit.Provider);
        foreach (var value in new[] { "private", "opaque", "secret", "test-key" })
            Assert.DoesNotContain(value, audit.RequestPayloadJson + audit.ResponseBody + metadata);
    }

    [Fact]
    public async Task RealToolLoopReplaysTheSignedResponseAndOneToolResult()
    {
        var handler = new Handler((i, body) =>
        {
            if (i == 0) return Reply(false, "tool_use",
                new { type = "thinking", thinking = "private", signature = "signed" },
                new { type = "tool_use", name = "echo", id = "u1", input = new { } });
            var messages = body.GetProperty("messages");
            Assert.Equal(3, messages.GetArrayLength());
            Assert.Equal("assistant", messages[1].GetProperty("role").GetString());
            Assert.Equal("signed", messages[1].GetProperty("content")[0].GetProperty("signature").GetString());
            var result = Assert.Single(messages[2].GetProperty("content").EnumerateArray());
            Assert.Equal("u1", result.GetProperty("tool_use_id").GetString());
            Assert.Equal("tool_result", result.GetProperty("type").GetString());
            Assert.Equal("ok", result.GetProperty("content").GetString());
            return Reply(false, "end_turn", new { type = "text", text = "Feito" });
        });
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var loop = new AegisToolLoop(Claude(http, metrics), new AegisToolRegistry([new Echo()]),
            NullLogger<AegisToolLoop>.Instance, metrics);
        var response = await loop.RunAsync(new("sys", "pedido"), new(Guid.NewGuid(), Guid.NewGuid(), "pedido"));
        Assert.Equal("Feito", response.Content);
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task OpeningSearchRemovesIncompatibleThinkingAndKeepsTheToolResult()
    {
        var handler = new Handler((i, body) =>
        {
            var tools = body.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToArray();
            if (i == 0)
            {
                Assert.Contains("request_web_search", tools);
                Assert.DoesNotContain("web_search", tools);
                return Reply(false, "tool_use", new { type = "thinking", thinking = "private", signature = "signed" },
                    new { type = "tool_use", name = "request_web_search", id = "gate", input = new { } });
            }
            Assert.Contains("web_search", tools);
            Assert.DoesNotContain("request_web_search", tools);
            var messages = body.GetProperty("messages");
            var call = Assert.Single(messages[1].GetProperty("content").EnumerateArray());
            Assert.Equal("gate", call.GetProperty("id").GetString());
            Assert.Equal("gate", messages[2].GetProperty("content")[0].GetProperty("tool_use_id").GetString());
            // A request with a research limit is read as a stream, so the client can stop it.
            return Reply(body.GetProperty("stream").GetBoolean(), "end_turn", new { type = "text", text = "Resultado" });
        });
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var loop = new AegisToolLoop(Claude(http, metrics), new AegisToolRegistry([]),
            NullLogger<AegisToolLoop>.Instance, metrics, new WebSearchOptions());
        var response = await loop.RunAsync(new("sys", "pedido"),
            new(Guid.NewGuid(), Guid.NewGuid(), "pedido", AllowResearchDelegation: true));
        Assert.Equal("Resultado", response.Content);
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task DoesNotRetryOrExposeServerDetailsIfAPausedSearchFails()
    {
        var handler = new Handler((i, _) => i == 0
            ? Reply(false, "pause_turn", new { type = "text", text = "draft" })
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("secret") });
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var error = await Assert.ThrowsAsync<LlmRequestException>(() => Claude(http, metrics).RespondWithToolsAsync(Search));
        Assert.False(ProviderFailure.IsTransient(error, default));
        Assert.Equal(503, error.AuditData.HttpStatusCode);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(error.AuditData));
    }

    [Fact]
    public async Task MissingStreamEndFailsInsteadOfAcceptingPartialText()
    {
        var handler = new Handler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("data: {\"type\":\"ping\"}\n\n", Encoding.UTF8, "text/event-stream") });
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        await using var e = Claude(http, metrics).RespondWithToolsStreamAsync(Search).GetAsyncEnumerator();
        await Assert.ThrowsAsync<LlmRequestException>(() => e.MoveNextAsync().AsTask());
    }

    private static AnthropicMessagesClient Claude(HttpClient http, AegisMetrics metrics) =>
        new(http, Options.Create(new AnthropicOptions { ApiKey = "test-key" }), metrics);

    private static HttpResponseMessage Reply(bool stream, string stop, params object[] blocks)
    {
        var usage = new { input_tokens = 4, cache_read_input_tokens = 2, output_tokens = 1 };
        var data = new StringBuilder();
        void Frame(object item) => data.Append("data: ").Append(JsonSerializer.Serialize(item)).Append("\n\n");
        Frame(new { type = "message_start", message = new { id = "msg_1", role = "assistant", usage } });
        for (var i = 0; i < blocks.Length; i++)
        {
            Frame(new { type = "content_block_start", index = i, content_block = blocks[i] });
            Frame(new { type = "content_block_stop", index = i });
        }
        Frame(new { type = "message_delta", delta = new { stop_reason = stop }, usage });
        Frame(new { type = "message_stop" });
        var json = JsonSerializer.Serialize(new { id = "msg_1", role = "assistant", content = blocks, stop_reason = stop, usage });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stream ? data.ToString() : json,
            Encoding.UTF8, stream ? "text/event-stream" : "application/json") };
    }

    private sealed class Handler(Func<int, JsonElement, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Count { get; private set; }
        public HttpClient Client() => new(this) { BaseAddress = new Uri("https://api.anthropic.com/") };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://api.anthropic.com/v1/messages", request.RequestUri!.ToString());
            Assert.Equal("test-key", Assert.Single(request.Headers.GetValues("x-api-key")));
            Assert.Equal("2026-10-21", Assert.Single(request.Headers.GetValues("anthropic-version")));
            Assert.Null(request.Headers.Authorization);
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            return reply(Count++, doc.RootElement);
        }
    }

    private sealed class Echo : IAegisTool
    {
        public string Name => "echo";
        public string Description => "Teste";
        public JsonElement ParametersSchema => JsonSerializer.SerializeToElement(new { type = "object", properties = new { } });
        public Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default)
            => Task.FromResult(new AegisToolResult(true, "ok"));
    }
}
