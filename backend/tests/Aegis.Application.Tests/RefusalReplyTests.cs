// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Application.Voice;
using Aegis.Infrastructure.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

/// <summary>A provider refusal in an owner-facing turn: another model says it in the chat, with a fixed last resort.</summary>
public sealed class RefusalReplyClientTests
{
    private const string LastResortCyber = "Não consigo atender a este pedido. Recusa de segurança (categoria: cyber). " +
        "Se quiser, reformule ou peça outra coisa.";
    private const string Reply = "Não vou ajudar com isso.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusalBeforeTextIsSaidByTheVoiceModelWithTheOriginalRequestAndReason(bool stream)
    {
        var handler = new Handler((i, body) => i == 0
            ? Message(body.GetProperty("stream").GetBoolean(), "refusal", "cyber", "claude-opus-5-6")
            : Message(false, "end_turn", null, "claude-sonnet-5-6", new { type = "text", text = Reply }));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var client = Claude(http, metrics);
        var (answer, audit) = stream ? await Stream(client, Owner) : await Once(client, Owner);

        Assert.Equal(2, handler.Count);
        var second = handler.Bodies[1];
        Assert.True(handler.Bodies[0].TryGetProperty("tools", out _));
        Assert.False(second.TryGetProperty("tools", out _));
        Assert.Equal("claude-sonnet-5-6", second.GetProperty("model").GetString());
        Assert.Equal("low", second.GetProperty("output_config").GetProperty("effort").GetString());
        var sent = second.GetRawText();
        Assert.Contains("pedido original", sent);
        Assert.Contains("Categoria informada pela API: cyber", sent);
        Assert.Contains(Encoded("Explicação de teste."), sent);
        Assert.Equal(Reply, answer);
        Assert.Contains("\"stop_category\":\"cyber\"", audit.ResponseBody);
    }

    [Fact]
    public async Task PartialTextStaysAndTheRefusalFollowsAsANewParagraph()
    {
        var handler = new Handler((i, body) => i == 0
            ? Message(body.GetProperty("stream").GetBoolean(), "refusal", "cyber", "claude-opus-5-6",
                new { type = "text", text = "Parte da resposta." })
            : Message(false, "end_turn", null, "claude-sonnet-5-6", new { type = "text", text = Reply }));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var (answer, _) = await Stream(Claude(http, metrics), Owner);

        Assert.Equal("Parte da resposta.\n\n" + Reply, answer);
        Assert.Contains(Encoded("Texto já mostrado antes da recusa: Parte da resposta."), handler.Bodies[1].GetRawText());
    }

    [Fact]
    public async Task ToolCallsOfARefusedMessageAreNeverRunOrReplayed()
    {
        var handler = new Handler((i, body) => i == 0
            ? Message(body.GetProperty("stream").GetBoolean(), "refusal", "cyber", "claude-opus-5-6",
                new { type = "tool_use", id = "u1", name = "echo", input = new { } })
            : Message(false, "end_turn", null, "claude-sonnet-5-6", new { type = "text", text = Reply }));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var chunks = new List<ModelToolStreamChunk>();
        await foreach (var chunk in Claude(http, metrics).RespondWithToolsStreamAsync(Owner)) chunks.Add(chunk);

        var done = chunks[^1];
        Assert.Empty(done.ToolCalls);
        var items = JsonSerializer.Serialize(done.OutputItems);
        Assert.DoesNotContain("function_call", items);
        Assert.DoesNotContain("tool_use", items);
    }

    [Fact]
    public async Task ASecondRefusalGivesTheLastResultWithTheCategory()
    {
        var handler = new Handler((i, body) => i == 0
            ? Message(false, "refusal", "cyber", "claude-opus-5-6")
            : Message(false, "refusal", "bio", "claude-sonnet-5-6"));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var (answer, _) = await Once(Claude(http, metrics), Owner);

        Assert.Equal(LastResortCyber, answer);
        Assert.Equal(2, handler.Count);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("timeout")]
    [InlineData("empty")]
    public async Task AFailedOrEmptySecondReplyGivesTheSameLastResort(string kind)
    {
        var handler = new Handler((i, body) =>
        {
            if (i == 0) return Message(false, "refusal", "cyber", "claude-opus-5-6");
            return kind switch
            {
                "status" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("secret") },
                "timeout" => throw new TaskCanceledException("timed out"),
                _ => Message(false, "end_turn", null, "claude-sonnet-5-6"),
            };
        });
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var (answer, _) = await Once(Claude(http, metrics), Owner);

        Assert.Equal(LastResortCyber, answer);
        Assert.DoesNotContain("secret", answer);
    }

    [Fact]
    public async Task WhenTheRefusingModelIsTheVoiceModelTheChatModelAnswers()
    {
        var handler = new Handler((i, body) => i == 0
            ? Message(false, "refusal", "cyber", "claude-sonnet-5-6")
            : Message(false, "end_turn", null, "claude-opus-5-6", new { type = "text", text = Reply }));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var (answer, _) = await Once(Claude(http, metrics), Owner);

        Assert.Equal(Reply, answer);
        Assert.Equal("claude-opus-5-6", handler.Bodies[1].GetProperty("model").GetString());
        Assert.Equal("low", handler.Bodies[1].GetProperty("output_config").GetProperty("effort").GetString());
    }

    [Fact]
    public async Task NormalOwnerTurnsMakeNoExtraCall()
    {
        var handler = new Handler((_, _) => Message(false, "end_turn", null, "claude-opus-5-6", new { type = "text", text = "Oi." }));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var (answer, _) = await Once(Claude(http, metrics), Owner);

        Assert.Equal("Oi.", answer);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task BackgroundRefusalKeepsThePartialAnswerAndNeverCallsAgain()
    {
        var handler = new Handler((_, _) => Message(false, "refusal", "cyber", "claude-opus-5-6",
            new { type = "text", text = "Parcial" }, new { type = "tool_use", id = "u1", name = "echo", input = new { } }));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var client = Claude(http, metrics);
        var response = await client.RespondWithToolsAsync(new ModelToolRequest(new ModelRequest("sys", "pedido"), []));

        Assert.Equal("Parcial", response.Content);
        Assert.Empty(response.ToolCalls);
        Assert.Equal(1, handler.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusalThatCutsAToolInputOffIsStillAnsweredAndNoToolRuns(bool closeBlock)
    {
        var handler = new Handler((i, _) => i == 0
            ? Raw(CutToolStream(closeBlock, "refusal"))
            : Message(false, "end_turn", null, "claude-sonnet-5-6", new { type = "text", text = Reply }));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var chunks = new List<ModelToolStreamChunk>();
        await foreach (var chunk in Claude(http, metrics).RespondWithToolsStreamAsync(Owner)) chunks.Add(chunk);

        Assert.Equal(2, handler.Count);
        Assert.Empty(chunks[^1].ToolCalls);
        Assert.Equal(Reply, chunks[^1].Refusal!.Reply);
        Assert.Equal("Antes.", string.Concat(chunks.Where(chunk => !chunk.IsDone).Select(chunk => chunk.Content)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MalformedToolInputStillFailsWhenTheMessageIsNotARefusal(bool closeBlock)
    {
        var handler = new Handler((_, _) => Raw(CutToolStream(closeBlock, "tool_use")));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        await Assert.ThrowsAsync<LlmRequestException>(async () =>
        {
            await foreach (var chunk in Claude(http, metrics).RespondWithToolsStreamAsync(Owner)) { }
        });
        Assert.Equal(1, handler.Count);
    }

    [Theory]
    [InlineData("claude-sonnet-5-6-20261001", "claude-opus-5-6")]
    [InlineData("claude-sonnet-5-6", "claude-sonnet-5-6-20261001")]
    public async Task ADatedOrAliasedVoiceModelIsNeverAskedAgain(string refusing, string requested)
    {
        var handler = new Handler((i, _) => i == 0
            ? Message(false, "refusal", "cyber", refusing)
            : Message(false, "end_turn", null, "claude-opus-5-6", new { type = "text", text = Reply }));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        var request = new ModelToolRequest(new ModelRequest("sys", "pedido original") { AnswerRefusals = true, Model = requested }, []);
        var (answer, _) = await Once(Claude(http, metrics), request);

        Assert.Equal(Reply, answer);
        Assert.Equal("claude-opus-5-6", handler.Bodies[1].GetProperty("model").GetString());
    }

    [Fact]
    public void TheRefusalReplyWaitIsShorterForVoiceThanForText()
    {
        Assert.Equal(TimeSpan.FromSeconds(8), AnthropicMessagesClient.RefusalReplyTimeoutFor(true));
        Assert.Equal(TimeSpan.FromSeconds(30), AnthropicMessagesClient.RefusalReplyTimeoutFor(false));
    }

    [Fact]
    public async Task AnOpenBlockStillFailsWhenTheMessageIsNotARefusal()
    {
        var handler = new Handler((_, _) => Raw(CutToolStream(false, "tool_use", "{}")));
        using var metrics = new AegisMetrics();
        using var http = handler.Client();
        await Assert.ThrowsAsync<LlmRequestException>(async () =>
        {
            await foreach (var chunk in Claude(http, metrics).RespondWithToolsStreamAsync(Owner)) { }
        });
    }

    // Text, then a tool whose input is cut off inside an unterminated JSON string; the block stop is optional.
    private static string CutToolStream(bool closeBlock, string stop, string partial = "{\"code\":\"import so")
    {
        var data = new StringBuilder();
        void Frame(object item) => data.Append("data: ").Append(JsonSerializer.Serialize(item)).Append("\n\n");
        Frame(new { type = "message_start", message = new { id = "msg_1", role = "assistant", model = "claude-opus-5-6", usage = new { input_tokens = 4, output_tokens = 1 } } });
        Frame(new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } });
        Frame(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = "Antes." } });
        Frame(new { type = "content_block_stop", index = 0 });
        Frame(new { type = "content_block_start", index = 1, content_block = new { type = "tool_use", id = "u1", name = "echo", input = new { } } });
        Frame(new { type = "content_block_delta", index = 1, delta = new { type = "input_json_delta", partial_json = partial } });
        if (closeBlock) Frame(new { type = "content_block_stop", index = 1 });
        Frame(new { type = "message_delta", delta = new { stop_reason = stop }, usage = new { output_tokens = 2 } });
        Frame(new { type = "message_stop" });
        return data.ToString();
    }

    private static HttpResponseMessage Raw(string sse) =>
        new(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };

    // The owner's chat always names its model; without a name the request would go to the background model.
    private static readonly ModelToolRequest Owner = new(new ModelRequest("sys", "pedido original", Model: "claude-opus-5-6") { AnswerRefusals = true },
        [new ModelToolDefinition("echo", "Eco", JsonSerializer.SerializeToElement(new { type = "object" }))]);

    private static async Task<(string? Answer, LlmRequestAuditData Audit)> Stream(AnthropicMessagesClient client, ModelToolRequest request)
    {
        ModelToolStreamChunk? done = null;
        var text = new StringBuilder();
        await foreach (var chunk in client.RespondWithToolsStreamAsync(request))
        {
            if (chunk.IsDone) done = chunk;
            else text.Append(chunk.Content);
        }
        var refusal = done!.Refusal!;
        // The owner sees the streamed text and the reply; the saved message is their concatenation.
        return (text.Length > 0 ? text + "\n\n" + refusal.Reply : refusal.Reply, done.AuditData!);
    }

    private static async Task<(string? Answer, LlmRequestAuditData Audit)> Once(AnthropicMessagesClient client, ModelToolRequest request)
    {
        var response = await client.RespondWithToolsAsync(request);
        return (response.Content, response.AuditData);
    }

    // Raw JSON escapes non-ASCII text, so the check compares the escaped form.
    private static string Encoded(string text) => System.Text.Encodings.Web.JavaScriptEncoder.Default.Encode(text);

    private static AnthropicMessagesClient Claude(HttpClient http, AegisMetrics metrics) =>
        new(http, Options.Create(new AnthropicOptions { ApiKey = "test-key", VoiceModel = "claude-sonnet-5-6", ChatModel = "claude-opus-5-6",
            VoiceReasoningEffort = "low", ChatReasoningEffort = "high" }), metrics);

    private static HttpResponseMessage Message(bool stream, string stop, string? category, string model, params object[] blocks)
    {
        var usage = new { input_tokens = 4, output_tokens = 1 };
        object details = new { type = "refusal", category, explanation = "Explicação de teste." };
        var data = new StringBuilder();
        void Frame(object item) => data.Append("data: ").Append(JsonSerializer.Serialize(item)).Append("\n\n");
        Frame(new { type = "message_start", message = new { id = "msg_1", role = "assistant", model, usage } });
        for (var i = 0; i < blocks.Length; i++)
        {
            Frame(new { type = "content_block_start", index = i, content_block = blocks[i] });
            Frame(new { type = "content_block_stop", index = i });
        }
        object delta = category is null ? new { stop_reason = stop } : new { stop_reason = stop, stop_details = details };
        Frame(new { type = "message_delta", delta, usage });
        Frame(new { type = "message_stop" });
        var json = JsonSerializer.Serialize(new { id = "msg_1", role = "assistant", model, content = blocks, stop_reason = stop,
            stop_details = category is null ? null : details, usage });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stream ? data.ToString() : json,
            Encoding.UTF8, stream ? "text/event-stream" : "application/json") };
    }

    private sealed class Handler(Func<int, JsonElement, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Count { get; private set; }
        public List<JsonElement> Bodies { get; } = [];
        public HttpClient Client() => new(this) { BaseAddress = new Uri("https://api.anthropic.com/") };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://api.anthropic.com/v1/messages", request.RequestUri!.ToString());
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Bodies.Add(doc.RootElement.Clone());
            return reply(Count++, doc.RootElement);
        }
    }
}

/// <summary>The streaming tool loop with a refusal from the model: text order, voice paths and tool rounds.</summary>
public sealed class RefusalReplyLoopTests
{
    private const string Refusal = "Não vou ajudar com isso.";

    [Fact]
    public async Task TypedChatShowsTheStreamedTextThenTheRefusalAsANewParagraph()
    {
        var model = new ScriptedModel([new Round(["Parte ", "da resposta."], Refused())]);
        var chunks = await Run(CreateLoop(model), new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "pedido"));

        Assert.Equal("Parte da resposta.\n\n" + Refusal, string.Concat(chunks.Select(chunk => chunk.Content)));
        Assert.True(chunks[^1].IsDone);
        Assert.DoesNotContain(chunks, chunk => chunk.ToolStatus is not null || chunk.WebResearchSources is not null);
    }

    [Fact]
    public async Task ARefusalAfterAToolRoundKeepsTheEarlierTextAndRunsNoTool()
    {
        var events = new List<string>();
        var model = new ScriptedModel([
            new Round([], Done([new ModelToolCall("call_1", "echo", JsonSerializer.SerializeToElement(new { }))])),
            new Round(["Antes. "], Refused())]);
        var loop = CreateLoop(model, new RecordingTool("echo", events));
        var chunks = await Run(loop, new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "pedido"));

        Assert.Equal(new[] { "tool" }, events);
        Assert.Equal("Antes. \n\n" + Refusal, string.Concat(chunks.Select(chunk => chunk.Content)));
    }

    [Fact]
    public async Task DirectVoiceSpeaksTheRefusalThroughTheSpokenPath()
    {
        var model = new ScriptedModel([new Round([], Refused())]);
        var chunks = await Run(CreateLoop(model), Voice(direct: true));

        Assert.Equal(new[] { Refusal }, chunks.Where(chunk => chunk.FinalSpeechSegment is not null).Select(chunk => chunk.FinalSpeechSegment!));
        Assert.True(chunks[^1].IsDone);
    }

    [Fact]
    public async Task SegmentedHandsFreeSpeaksTheRefusalAsSegments()
    {
        var model = new ScriptedModel([new Round([], Refused())]);
        var chunks = await Run(CreateLoop(model), Voice(direct: false));

        Assert.Equal(new[] { Refusal }, chunks.Where(chunk => chunk.FinalSpeechSegment is not null).Select(chunk => chunk.FinalSpeechSegment!));
    }

    private static AegisToolLoop CreateLoop(ScriptedModel model, params IAegisTool[] tools) =>
        new(model, new AegisToolRegistry(tools), NullLogger<AegisToolLoop>.Instance, new AegisMetrics());

    private static ToolExecutionContext Voice(bool direct) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "pedido", Origin: HandsFreeReply.Origin, VoiceSessionId: Guid.NewGuid(),
            VoiceSegments: true, AcceptVoiceTurn: (_, _) => Task.CompletedTask)
        { DirectVoiceReply = direct };

    private static async Task<List<ModelStreamChunk>> Run(AegisToolLoop loop, ToolExecutionContext context)
    {
        var chunks = new List<ModelStreamChunk>();
        await foreach (var chunk in loop.StreamAsync(new ModelRequest("prompt", "pedido"), context)) chunks.Add(chunk);
        return chunks;
    }

    private static ModelToolStreamChunk Refused() => Done([], new ModelRefusal("cyber", Refusal));

    private static ModelToolStreamChunk Done(IReadOnlyList<ModelToolCall> calls, ModelRefusal? refusal = null) =>
        new(null, true, calls, [], Provider: "fake", Model: "fake", Purpose: ModelPurpose.Chat,
            AuditData: new LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, "{}", null, null), Refusal: refusal);

    private sealed record Round(IReadOnlyList<string> Deltas, ModelToolStreamChunk Completed);

    private sealed class ScriptedModel(IReadOnlyList<Round> rounds) : IAegisModelClient
    {
        public List<ModelToolRequest> Requests { get; } = [];

        public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(
            ModelToolRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var round = rounds[Requests.Count];
            Requests.Add(request);
            foreach (var delta in round.Deltas) yield return new ModelToolStreamChunk(delta, false, [], []);
            yield return round.Completed;
        }

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingTool(string name, List<string> events) : IAegisTool
    {
        public string Name => name;
        public string Description => "Ferramenta de teste";
        public JsonElement ParametersSchema => JsonSerializer.SerializeToElement(new { type = "object" });
        public Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            events.Add("tool");
            return Task.FromResult(new AegisToolResult(true, "{\"ok\":true}"));
        }
    }
}
