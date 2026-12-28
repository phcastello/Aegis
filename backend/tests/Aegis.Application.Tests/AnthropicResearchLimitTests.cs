// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Text;
using System.Text.Json;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Infrastructure.Models;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

/// <summary>The research limit inside one provider round: the provider runs every search in a single request, so the client must stop it.</summary>
public sealed class AnthropicResearchLimitTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    private static ModelToolRequest Round(DateTimeOffset? stopsAt) =>
        new(new("system", "pesquise"), [], NativeSearchActionBudget: 20, ResearchStopsAt: stopsAt);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManySearchesInOneRoundAreCutWhenTheLimitPassesWhileASearchRuns(bool streamed)
    {
        var clock = new ManualTimeProvider(Start);
        var http = Http(clock, _ => Frames(
            Message(), Text(0, "Vou pesquisar. "), Search(1, "srvtoolu_1", "primeira"), SearchResult(2, "srvtoolu_1", "Fonte A"),
            Search(3, "srvtoolu_2", "segunda"), SearchResult(4, "srvtoolu_2", "Fonte B"),
            // The third search starts and the provider goes quiet while it runs; the limit passes meanwhile.
            Open(5, "srvtoolu_3"), Hang(clock, Limit + TimeSpan.FromSeconds(1))));
        var (response, text) = await RunAsync(http, clock, streamed);

        Assert.True(response.ResearchStopped);
        Assert.Empty(response.ToolCalls);
        Assert.Equal(["text", "server_tool_use", "web_search_tool_result", "server_tool_use", "web_search_tool_result"], BlockTypes(response));
        Assert.DoesNotContain("srvtoolu_3", Replayed(response));
        // Both finished searches stay as sources; the third never produced a result.
        Assert.Equal(2, response.OutputItems.Count(item => item.GetProperty("type").GetString() == "web_search_call" && item.GetProperty("status").GetString() == "completed"));
        Assert.DoesNotContain(response.OutputItems, item => item.TryGetProperty("status", out var status) && status.GetString() == "in_progress");
        Assert.Contains("Vou pesquisar.", text);
        // What the stream reported is still counted.
        Assert.Contains("\"input_tokens\":4", response.AuditData.ResponseBody);
    }

    [Fact]
    public async Task ALimitThatPassesBeforeAnySearchFinishedStopsWithNothingToReplay()
    {
        var clock = new ManualTimeProvider(Start);
        var http = Http(clock, _ => Frames(Message(), Open(0, "srvtoolu_1"), Hang(clock, Limit + TimeSpan.FromSeconds(1))));

        var (response, _) = await RunAsync(http, clock, streamed: true);

        Assert.True(response.ResearchStopped);
        Assert.Empty(response.ToolCalls);
        // An assistant message without blocks cannot be replayed, so none is returned.
        Assert.DoesNotContain(response.OutputItems, item => item.GetProperty("type").GetString() == "anthropic_message");
    }

    [Fact]
    public async Task TextBeingWrittenWhenTheLimitPassesIsLetToFinish()
    {
        var clock = new ManualTimeProvider(Start);
        var http = Http(clock, _ => Frames(
            Message(), Search(0, "srvtoolu_1", "primeira"), SearchResult(1, "srvtoolu_1", "Fonte A"),
            TextStart(2), Act(() => clock.Advance(Limit + TimeSpan.FromMinutes(1))), TextDelta(2, "Resposta final."), Stop(2), End("end_turn")));

        var (response, text) = await RunAsync(http, clock, streamed: true);

        Assert.False(response.ResearchStopped);
        Assert.Equal("Resposta final.", text);
        Assert.Equal(1, http.Requests);
    }

    [Fact]
    public async Task AServerToolThatStartsAfterTheLimitCutsTheTextThatCameBefore()
    {
        var clock = new ManualTimeProvider(Start);
        var http = Http(clock, _ => Frames(
            Message(), TextStart(0), Act(() => clock.Advance(Limit + TimeSpan.FromMinutes(1))), TextDelta(0, "Vou buscar mais."), Stop(0),
            Open(1, "srvtoolu_1"), Hang(clock, TimeSpan.Zero)));

        var (response, _) = await RunAsync(http, clock, streamed: true);

        Assert.True(response.ResearchStopped);
        Assert.Equal(["text"], BlockTypes(response));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APausedTurnAfterTheLimitIsNotContinued(bool streamed)
    {
        var clock = new ManualTimeProvider(Start);
        var http = Http(clock, _ => Frames(
            Message(), Search(0, "srvtoolu_1", "primeira"), SearchResult(1, "srvtoolu_1", "Fonte A"),
            TextStart(2), Act(() => clock.Advance(Limit + TimeSpan.FromMinutes(1))), TextDelta(2, "Parcial."), Stop(2), End("pause_turn")));

        var (response, _) = await RunAsync(http, clock, streamed);

        Assert.Equal(1, http.Requests);
        Assert.True(response.ResearchStopped);
        Assert.Equal(["server_tool_use", "web_search_tool_result", "text"], BlockTypes(response));
    }

    [Fact]
    public async Task APausedTurnBeforeTheLimitStillContinues()
    {
        var clock = new ManualTimeProvider(Start);
        var http = Http(clock, index => index == 0
            ? Frames(Message(), Search(0, "srvtoolu_1", "primeira"), SearchResult(1, "srvtoolu_1", "Fonte A"), End("pause_turn"))
            : Frames(Message(), TextStart(0), TextDelta(0, "Pronto."), Stop(0), End("end_turn")));

        var (response, text) = await RunAsync(http, clock, streamed: true);

        Assert.Equal(2, http.Requests);
        Assert.False(response.ResearchStopped);
        Assert.Equal("Pronto.", text);
    }

    [Fact]
    public void WithoutTheSearchToolTheFoundSourcesGoAsPlainTextAndTheRoundEndsOnTheUser()
    {
        var blocks = JsonSerializer.SerializeToElement(new object[]
        {
            new { type = "text", text = "Vou pesquisar.", citations = new[] { new { url = "https://example.com/a" } } },
            new { type = "server_tool_use", id = "srvtoolu_1", name = "web_search", input = new { query = "primeira" } },
            new { type = "web_search_tool_result", tool_use_id = "srvtoolu_1", content = new[]
                { new { type = "web_search_result", url = "https://example.com/a", title = "Fonte A", encrypted_content = "segredo" } } }
        });
        var item = JsonSerializer.SerializeToElement(new { type = "anthropic_message", role = "assistant", content = blocks });
        var request = new ModelToolRequest(new("system", "pesquise"), [], InputItems: [item]);

        var payload = JsonSerializer.Serialize(AnthropicPayload.Create(request, new AnthropicOptions { ApiKey = "k" }, stream: false));

        Assert.DoesNotContain("server_tool_use", payload);
        Assert.DoesNotContain("web_search_tool_result", payload);
        Assert.DoesNotContain("segredo", payload);
        Assert.DoesNotContain("citations", payload);
        Assert.Contains("Fonte A", payload);
        Assert.Contains("https://example.com/a", payload);
        using var doc = JsonDocument.Parse(payload);
        var messages = doc.RootElement.GetProperty("messages");
        Assert.Equal("user", messages[messages.GetArrayLength() - 1].GetProperty("role").GetString());
    }

    private static async Task<(ModelToolResponse Response, string Text)> RunAsync(Handler http, ManualTimeProvider clock, bool streamed)
    {
        using var metrics = new AegisMetrics();
        var client = new AnthropicMessagesClient(new HttpClient(http) { BaseAddress = new Uri("https://api.anthropic.com/") },
            Options.Create(new AnthropicOptions { ApiKey = "test-key" }), metrics, clock: clock);
        var request = Round(clock.GetUtcNow() + Limit);
        if (!streamed)
        {
            var answer = await client.RespondWithToolsAsync(request);
            return (answer, answer.Content);
        }
        var text = new StringBuilder();
        ModelToolStreamChunk? last = null;
        await foreach (var chunk in client.RespondWithToolsStreamAsync(request))
        {
            text.Append(chunk.Content);
            if (chunk.IsDone) last = chunk;
        }
        var done = last ?? throw new InvalidOperationException("No final chunk.");
        return (new ModelToolResponse(text.ToString(), "anthropic", done.Model!, request.Request.Purpose, done.ToolCalls, done.OutputItems,
            done.ResponseId, done.MetadataJson, done.AuditData!, ResearchStopped: done.ResearchStopped), text.ToString());
    }

    private static string[] BlockTypes(ModelToolResponse response) =>
        ReplayedBlocks(response).Select(block => block.GetProperty("type").GetString()!).ToArray();

    private static string Replayed(ModelToolResponse response) => string.Concat(ReplayedBlocks(response).Select(block => block.GetRawText()));

    private static IEnumerable<JsonElement> ReplayedBlocks(ModelToolResponse response) =>
        response.OutputItems.First(item => item.GetProperty("type").GetString() == "anthropic_message").GetProperty("content").EnumerateArray();

    // --- a provider stream: frames, with steps that run code or stay silent where the real provider waits ---

    private static IEnumerable<object> Frames(params object[] steps) => steps.SelectMany(step => step is object[] many ? many : [step]);

    private static string Frame(object item) => "data: " + JsonSerializer.Serialize(item) + "\n\n";

    private static object Message() => Frame(new { type = "message_start", message = new { id = "msg_1", role = "assistant", model = "claude-test",
        usage = new { input_tokens = 4, output_tokens = 1 } } });

    private static object TextStart(int index) => Frame(new { type = "content_block_start", index, content_block = new { type = "text", text = "" } });

    private static object TextDelta(int index, string text) => Frame(new { type = "content_block_delta", index, delta = new { type = "text_delta", text } });

    private static object Stop(int index) => Frame(new { type = "content_block_stop", index });

    private static object[] Text(int index, string text) =>
        [TextStart(index), Frame(new { type = "content_block_delta", index, delta = new { type = "text_delta", text } }), Stop(index)];

    private static object Open(int index, string id) => Frame(new { type = "content_block_start", index,
        content_block = new { type = "server_tool_use", id, name = "web_search", input = new { } } });

    private static object[] Search(int index, string id, string query) =>
    [
        Open(index, id),
        Frame(new { type = "content_block_delta", index, delta = new { type = "input_json_delta", partial_json = $"{{\"query\":\"{query}\"}}" } }),
        Stop(index)
    ];

    private static object[] SearchResult(int index, string id, string title) =>
    [
        Frame(new { type = "content_block_start", index, content_block = new { type = "web_search_tool_result", tool_use_id = id, content = new[]
            { new { type = "web_search_result", url = "https://example.com/" + title.Replace(' ', '-'), title, encrypted_content = "segredo" } } } }),
        Stop(index)
    ];

    private static object[] End(string stop) =>
    [
        Frame(new { type = "message_delta", delta = new { stop_reason = stop }, usage = new { output_tokens = 9 } }),
        Frame(new { type = "message_stop" })
    ];

    private static Func<CancellationToken, Task> Act(Action action) => _ => { action(); return Task.CompletedTask; };

    // The provider is silent (a search runs); the limit passes while it is.
    private static Func<CancellationToken, Task> Hang(ManualTimeProvider clock, TimeSpan passes) => async token =>
    {
        _ = Task.Run(async () => { await Task.Delay(50); clock.Advance(passes); });
        await Task.Delay(Timeout.Infinite, token);
    };

    private static Handler Http(ManualTimeProvider clock, Func<int, IEnumerable<object>> script) => new(script);

    private sealed class Handler(Func<int, IEnumerable<object>> script) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var steps = script(Requests++);
            var content = new StreamContent(new StepStream(steps));
            content.Headers.ContentType = new("text/event-stream");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class StepStream(IEnumerable<object> steps) : Stream
    {
        private readonly IEnumerator<object> steps = steps.GetEnumerator();
        private byte[] buffer = [];
        private int offset;

        public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken ct = default)
        {
            while (offset >= buffer.Length)
            {
                if (!steps.MoveNext()) return 0;
                if (steps.Current is string frame) { buffer = Encoding.UTF8.GetBytes(frame); offset = 0; }
                else await ((Func<CancellationToken, Task>)steps.Current)(ct);
            }
            var count = Math.Min(destination.Length, buffer.Length - offset);
            buffer.AsMemory(offset, count).CopyTo(destination);
            offset += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] array, int start, int count, CancellationToken ct) => ReadAsync(array.AsMemory(start, count), ct).AsTask();
        public override int Read(byte[] array, int start, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] array, int start, int count) => throw new NotSupportedException();
    }
}
