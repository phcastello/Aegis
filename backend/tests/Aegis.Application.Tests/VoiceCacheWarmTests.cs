// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Prompts;
using Aegis.Application.Tools;
using Aegis.Application.Voice;
using Aegis.Infrastructure.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

/// <summary>Pre-warm of the voice prompt cache: the warm request must share the cache prefix of the first direct voice request.</summary>
public sealed class VoiceCacheWarmTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheWarmRequestHasTheSamePrefixAsTheFirstDirectVoiceRequest(bool research)
    {
        var model = new CaptureModel();
        var warmer = new CaptureWarmer();
        var loop = new AegisToolLoop(model, new AegisToolRegistry([new StubTool()]), NullLogger<AegisToolLoop>.Instance,
            new AegisMetrics(), new WebSearchOptions(), warmer);
        var prompt = new ModelRequest("Instruções do sistema.", "pedido", InputItems: [UserItem("pedido")]);

        await using var chunks = loop.StreamAsync(prompt, Voice(research)).GetAsyncEnumerator();
        while (await chunks.MoveNextAsync()) { }
        await loop.WarmVoiceAsync(prompt, Voice(research));

        var real = Payload(Assert.Single(model.Requests), stream: true);
        var warm = Payload(warmer.Request!, stream: true); // WarmAsync builds the tools as a streamed request and only turns the body flag off
        var prefix = AnthropicPayload.Prefix(real);
        Assert.False(string.IsNullOrEmpty(prefix));
        Assert.Equal(prefix, AnthropicPayload.Prefix(warm));
    }

    [Fact]
    public async Task WithoutAWarmerTheWarmDoesNothing()
    {
        var model = new CaptureModel();
        var loop = new AegisToolLoop(model, new AegisToolRegistry([new StubTool()]), NullLogger<AegisToolLoop>.Instance, new AegisMetrics());

        await loop.WarmVoiceAsync(new ModelRequest("Instruções.", "pedido"), Voice(research: false));

        Assert.Empty(model.Requests);
    }

    [Fact]
    public async Task TheWarmPayloadAsksForNoOutputAndWritesOnlyTheSystemBreakpoint()
    {
        var handler = new CaptureHandler(HttpStatusCode.OK, "{\"usage\":{\"cache_creation_input_tokens\":5,\"cache_read_input_tokens\":0}}");
        var client = Client(handler);

        await client.WarmAsync(ToolRequest(), CancellationToken.None);

        var body = JsonNode.Parse(handler.Body!)!.AsObject();
        Assert.Equal(0, body["max_tokens"]!.GetValue<int>());
        Assert.False(body["stream"]!.GetValue<bool>());
        Assert.Null(body["cache_control"]);
        Assert.NotNull(body["system"]!.AsArray()[0]!.AsObject()["cache_control"]);
        Assert.NotNull(body["tools"]);
    }

    [Fact]
    public async Task AFailedWarmDoesNotThrow()
    {
        var client = Client(new CaptureHandler(HttpStatusCode.InternalServerError, "{}"));

        await client.WarmAsync(ToolRequest(), CancellationToken.None);
    }

    [Fact]
    public async Task TwoTriggersWithinAMinuteStartOneWarmAndALaterOneStartsAnother()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-16T12:00:00Z"));
        var loop = new CountingLoop();
        var trigger = Create(loop, clock);

        trigger.Trigger();
        trigger.Trigger();
        await loop.WaitForAsync(1);
        clock.Advance(TimeSpan.FromSeconds(30));
        trigger.Trigger();
        clock.Advance(TimeSpan.FromSeconds(31));
        trigger.Trigger();
        await loop.WaitForAsync(2);
        await Task.Delay(100);

        Assert.Equal(2, loop.Count);
    }

    [Fact]
    public async Task SimultaneousTriggersStartOneWarm()
    {
        var loop = new CountingLoop();
        var trigger = Create(loop, new ManualClock(DateTimeOffset.Parse("2026-12-16T12:00:00Z")));

        Parallel.For(0, 20, _ => trigger.Trigger());
        await loop.WaitForAsync(1);
        await Task.Delay(100);

        Assert.Equal(1, loop.Count);
    }

    [Fact]
    public async Task AFailingWarmIsSwallowed()
    {
        var loop = new CountingLoop();
        var trigger = Create(loop, new ManualClock(DateTimeOffset.Parse("2026-12-16T12:00:00Z")), new ThrowingPromptBuilder());

        trigger.Trigger();
        await Task.Delay(100);

        Assert.Equal(0, loop.Count);
    }

    private static ToolExecutionContext Voice(bool research) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "pedido", HandsFreeReply.Origin, Guid.NewGuid(), VoiceSegments: true,
            AcceptVoiceTurn: (_, _) => Task.CompletedTask, AllowResearchDelegation: research, AllowPythonDelegation: research)
        {
            DirectVoiceReply = true,
            VoiceDirection = Task.FromResult(VoiceDirectionOutcome.Directed)
        };

    private static JsonObject Payload(ModelToolRequest request, bool stream) =>
        JsonSerializer.SerializeToNode(AnthropicPayload.Create(request, new AnthropicOptions(), stream))!.AsObject();

    private static ModelToolRequest ToolRequest() =>
        new(new ModelRequest("Instruções.", "pedido", InputItems: [UserItem("pedido")]),
            [new ModelToolDefinition("reminder_list", "Lista lembretes.", JsonSerializer.SerializeToElement(new { type = "object" }))]);

    private static JsonElement UserItem(string text) => JsonSerializer.SerializeToElement(new { role = "user", content = text });

    private static AnthropicMessagesClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.test/") },
            Options.Create(new AnthropicOptions { ApiKey = "test-key" }), new AegisMetrics(), null,
            NullLogger<AnthropicMessagesClient>.Instance);

    private static VoiceWarmTrigger Create(IAegisToolLoop loop, TimeProvider clock, IPromptBuilder? prompts = null)
    {
        var services = new ServiceCollection();
        services.AddScoped<VoiceTurnWarmer>();
        services.AddScoped<IPromptBuilder>(_ => prompts ?? new FakePromptBuilder());
        services.AddScoped<IAegisToolLoop>(_ => loop);
        var provider = services.BuildServiceProvider();
        return new VoiceWarmTrigger(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<VoiceWarmTrigger>.Instance, clock);
    }

    private sealed class CaptureModel : IAegisModelClient
    {
        public List<ModelToolRequest> Requests { get; } = [];

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(
            ModelToolRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            yield return new ModelToolStreamChunk("<fala>Oi.</fala>", false, [], []);
            yield return new ModelToolStreamChunk(null, true, [], [], Provider: "fake", Model: "fake", Purpose: ModelPurpose.Chat,
                AuditData: new Aegis.Application.Llm.LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, "{}", null, null));
        }
    }

    private sealed class CaptureWarmer : IModelCacheWarmer
    {
        public ModelToolRequest? Request { get; private set; }

        public Task WarmAsync(ModelToolRequest request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.CompletedTask;
        }
    }

    private sealed class CaptureHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class CountingLoop : IAegisToolLoop
    {
        private int count;

        public int Count => Volatile.Read(ref count);

        public Task<ModelToolResponse> RunAsync(ModelRequest request, ToolExecutionContext context, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<ModelStreamChunk> StreamAsync(ModelRequest request, ToolExecutionContext context, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WarmVoiceAsync(ModelRequest request, ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        }

        public async Task WaitForAsync(int expected)
        {
            for (var attempt = 0; attempt < 500 && Count < expected; attempt++) await Task.Delay(10);
        }
    }

    private sealed class FakePromptBuilder : IPromptBuilder
    {
        public Task<PromptBuildResult> BuildPromptAsync(IReadOnlyList<Aegis.Domain.Entities.ChatMessage> recentHistory, string currentUserMessage,
            string? pendingActionState = null, CancellationToken cancellationToken = default, string? automaticMemoryContext = null) =>
            Task.FromResult(new PromptBuildResult("Instruções do sistema.", null, []));
    }

    private sealed class ThrowingPromptBuilder : IPromptBuilder
    {
        public Task<PromptBuildResult> BuildPromptAsync(IReadOnlyList<Aegis.Domain.Entities.ChatMessage> recentHistory, string currentUserMessage,
            string? pendingActionState = null, CancellationToken cancellationToken = default, string? automaticMemoryContext = null) =>
            throw new InvalidOperationException("falha de teste");
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;

        public override DateTimeOffset GetUtcNow() => current;

        public void Advance(TimeSpan by) => current += by;
    }

    private sealed class StubTool : IAegisTool
    {
        public string Name => "reminder_list";
        public string Description => "Ferramenta de teste";
        public JsonElement ParametersSchema => JsonSerializer.SerializeToElement(new { type = "object" });

        public Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AegisToolResult(true, "{\"ok\":true}"));
    }
}
