// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Application.Voice;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

/// <summary>Streaming tool loop with the direct voice reply contract (text in &lt;fala&gt;, the turn ends with plain text).</summary>
public sealed class DirectVoiceReplyTests
{
    private const string ResearchToolName = "delegate_web_research";
    private const string EndToolName = "hands_free_end";

    [Fact]
    public async Task TaggedSentencesAreSpokenBeforeTheModelStreamCompletes()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([new Round(["<fala>Olá. ", "Tudo bem?</fala>"], Done([]),
            stage => events.Enqueue(stage))]);
        var chunks = await Run(CreateLoop(model), Voice(events), events);

        Assert.Equal(new[] { "Olá.", "Tudo bem?" }, Segments(chunks));
        Assert.Equal("close", chunks[^1].VoiceContinuation);
        Assert.True(chunks[^1].IsDone);
        Assert.Equal(1, Count(events, "accept"));
        Assert.True(IndexOf(events, "accept") < IndexOf(events, "segment:Olá."));
        Assert.True(IndexOf(events, "segment:Olá.") < IndexOf(events, "completed"));
    }

    [Fact]
    public async Task ScratchTextBeforeAToolCallIsNeverSpoken()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([
            new Round(["Vou consultar os lembretes."], Done([Call("reminder_list")])),
            new Round(["<fala>Você tem um lembrete.</fala>"], Done([]))]);
        var chunks = await Run(CreateLoop(model, new RecordingTool("reminder_list", events)), Voice(events), events);

        Assert.Equal(new[] { "Você tem um lembrete." }, Segments(chunks));
        Assert.Equal(2, model.Requests.Count);
        Assert.Equal(new[] { "accept", "tool", "segment:Você tem um lembrete.", "finished" }, events.ToArray());
        Assert.Equal("close", chunks[^1].VoiceContinuation);
    }

    [Fact]
    public async Task ADecisionThatSaysIgnoreProducesOneIgnoredChunkAndRunsNoTool()
    {
        var events = new ConcurrentQueue<string>();
        var judge = new TaskCompletionSource<VoiceDirectionOutcome>();
        var model = new ScriptedModel([new Round([], Done([Call("reminder_list")]), stage =>
        {
            events.Enqueue(stage);
            judge.SetResult(VoiceDirectionOutcome.NotDirected);
        })]);
        var chunks = await Run(CreateLoop(model, new RecordingTool("reminder_list", events)), Voice(events, judge.Task), events);

        var ignored = Assert.Single(chunks);
        Assert.True(ignored.Ignored);
        Assert.Equal(0, Count(events, "accept"));
        Assert.Equal(0, Count(events, "tool"));
    }

    [Fact]
    public async Task AnAlreadyIgnoredDecisionNeverCallsTheModel()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([new Round(["<fala>Oi.</fala>"], Done([]))]);
        var chunks = await Run(CreateLoop(model), Voice(events, Task.FromResult(VoiceDirectionOutcome.NotDirected)), events);

        Assert.True(Assert.Single(chunks).Ignored);
        Assert.Empty(model.Requests);
        Assert.Equal(0, Count(events, "accept"));
    }

    [Fact]
    public async Task APendingDecisionHoldsSpeechUntilItCompletesTrue()
    {
        var events = new ConcurrentQueue<string>();
        var judge = new TaskCompletionSource<VoiceDirectionOutcome>();
        var secondDelta = new TaskCompletionSource();
        var model = new ScriptedModel([new Round(["<fala>Olá. ", "Tudo bem?</fala>"], Done([]),
            stage =>
            {
                events.Enqueue(stage);
                if (stage == "delta1") secondDelta.SetResult();
            })]);
        var run = Run(CreateLoop(model), Voice(events, judge.Task), events);

        await secondDelta.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(100);
        Assert.False(run.IsCompleted);
        Assert.DoesNotContain(events, e => e.StartsWith("segment:", StringComparison.Ordinal));

        judge.SetResult(VoiceDirectionOutcome.Directed);
        var chunks = await run;
        Assert.Equal(new[] { "Olá.", "Tudo bem?" }, Segments(chunks));
    }

    [Fact]
    public async Task WithAJudgeNoRequestOffersTheIgnoreToolAndTheToolListStaysFixed()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([
            new Round([], Done([Call("reminder_list")])),
            new Round(["<fala>Pronto.</fala>"], Done([]))]);
        await Run(CreateLoop(model, new RecordingTool("reminder_list", events)), Voice(events, Task.FromResult(VoiceDirectionOutcome.Directed)), events);

        var first = ToolNames(model.Requests[0]);
        Assert.DoesNotContain(HandsFreeDirection.IgnoreToolName, first);
        Assert.Equal(first, ToolNames(model.Requests[1]));
    }

    [Fact]
    public async Task WithoutAJudgeTheInRequestDecisionStillOffersIgnoreWithTheTaggedContract()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([new Round(["<fala>Oi.</fala>"], Done([]))]);
        await Run(CreateLoop(model), Voice(events), events);

        var names = ToolNames(model.Requests[0]);
        Assert.Contains(HandsFreeDirection.IgnoreToolName, names);
        Assert.DoesNotContain(EndToolName, names);
        Assert.DoesNotContain(FinalSpeechSegments.ToolName, names);
    }

    [Fact]
    public async Task ForgottenTagSpeaksTheWholeTextWhenTheEndCallArrives()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([new Round(["Olá. Tudo bem."], Done([]))]);
        var chunks = await Run(CreateLoop(model), Voice(events), events);

        Assert.Equal(new[] { "Olá. Tudo bem." }, Segments(chunks));
        Assert.Equal("close", chunks[^1].VoiceContinuation);
    }

    [Fact]
    public async Task TextWithoutTagAndWithoutCallIsSpokenAndClosesTheTurn()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([new Round(["Olá."], Done([]))]);
        var chunks = await Run(CreateLoop(model), Voice(events), events);

        Assert.Equal(new[] { "Olá." }, Segments(chunks));
        Assert.Equal(HandsFreeReply.Close, chunks[^1].VoiceContinuation);
    }


    [Fact]
    public async Task ResearchDelegationAfterSpeechDoesNotThrowOrSpeakAnotherIntent()
    {
        var events = new ConcurrentQueue<string>();
        var delegation = new ModelToolCall("call_1", ResearchToolName, JsonSerializer.SerializeToElement(new
        {
            intent = "Vou pesquisar a previsão.", brief = "Pesquisar a previsão do tempo de amanhã."
        }));
        var model = new ScriptedModel([new Round(["<fala>Vou pesquisar.</fala>"], Done([delegation]))]);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance,
            new AegisMetrics(), new WebSearchOptions());
        var chunks = await Run(loop, Voice(events, research: true), events);

        Assert.Equal(new[] { "Vou pesquisar." }, Segments(chunks));
        Assert.NotNull(chunks[^1].DelegatedResearchBrief);
    }

    [Fact]
    public async Task WithoutDirectReplyTheTerminalToolIsStillTheSegmentedOne()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([new Round(["Oi."], Done([]))]);
        await Run(CreateLoop(model), Voice(events, direct: false), events);

        var names = ToolNames(model.Requests[0]);
        Assert.Contains(FinalSpeechSegments.ToolName, names);
        Assert.DoesNotContain(EndToolName, names);
    }

    [Fact]
    public async Task ContinueMarkAfterTheCloseTagKeepsListeningAndIsNeverSpoken()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([new Round(["<fala>Primeira. Segunda?</fala><continua/>"], Done([]))]);
        var chunks = await Run(CreateLoop(model), Voice(events), events);

        Assert.Equal(new[] { "Primeira.", "Segunda?" }, Segments(chunks));
        Assert.Equal("continue", chunks[^1].VoiceContinuation);
        Assert.All(Segments(chunks), segment => Assert.DoesNotContain("<", segment));
    }

    [Fact]
    public async Task ADirectTurnOffersNoTerminalTool()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([new Round(["<fala>Oi.</fala>"], Done([]))]);
        await Run(CreateLoop(model), Voice(events), events);

        var names = ToolNames(model.Requests[0]);
        Assert.DoesNotContain(EndToolName, names);
        Assert.DoesNotContain(FinalSpeechSegments.ToolName, names);
        Assert.DoesNotContain(HandsFreeReply.ToolName, names);
    }

    [Fact]
    public async Task ADirectTurnWithWebSearchSpeaksOnlyTheTaggedSentences()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([
            new Round([], Done([Call("request_web_search")])),
            new Round(["Vou pesquisar agora.", "<fala>Resposta um. Resposta dois.</fala>"], Done([]))]);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance,
            new AegisMetrics(), new WebSearchOptions());
        var chunks = await Run(loop, Voice(events), events);

        Assert.Equal(new[] { "Resposta um.", "Resposta dois." }, Segments(chunks));
        var guidance = DeveloperTexts(model.Requests[1]);
        Assert.Contains(guidance, text => text.Contains("Evite ler URLs em voz alta.", StringComparison.Ordinal));
        Assert.DoesNotContain(guidance, text => text.Contains("sem função terminal de fala", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VoiceIntentInTheGateRoundIsSpokenBeforeTheSearchRoundStarts()
    {
        var events = new ConcurrentQueue<string>();
        var model = new ScriptedModel([
            new Round(["<fala>Vou conferir a previsão.</fala>"], Done([Call("request_web_search")])),
            new Round(["<fala>Amanhã fica ensolarado.</fala>"], Done([]), _ => events.Enqueue("round2"))]);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance,
            new AegisMetrics(), new WebSearchOptions());
        var chunks = await Run(loop, Voice(events), events);

        Assert.Equal(new[] { "Vou conferir a previsão.", "Amanhã fica ensolarado." }, Segments(chunks));
        Assert.True(IndexOf(events, "segment:Vou conferir a previsão.") < IndexOf(events, "round2"));
    }

    [Fact]
    public async Task TextIntentBeforeADelegationIsAnnouncedOnlyOnce()
    {
        var delegation = new ModelToolCall("call_1", ResearchToolName, JsonSerializer.SerializeToElement(new
        {
            intent = "Vou pesquisar a previsão.", brief = "Pesquisar a previsão do tempo de amanhã."
        }));
        var model = new ScriptedModel([new Round(["Vou pesquisar a previsão."], Done([delegation]))]);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance,
            new AegisMetrics(), new WebSearchOptions());
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "pedido", AllowResearchDelegation: true);
        var chunks = await Run(loop, context, new ConcurrentQueue<string>());

        Assert.Equal("Vou pesquisar a previsão.", string.Concat(chunks.Where(chunk => chunk.Content is not null).Select(chunk => chunk.Content)));
    }

    [Fact]
    public async Task TextDelegationWithoutEarlierTextAnnouncesItsIntentOnce()
    {
        var delegation = new ModelToolCall("call_1", ResearchToolName, JsonSerializer.SerializeToElement(new
        {
            intent = "Vou pesquisar a previsão.", brief = "Pesquisar a previsão do tempo de amanhã."
        }));
        var model = new ScriptedModel([new Round([], Done([delegation]))]);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance,
            new AegisMetrics(), new WebSearchOptions());
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "pedido", AllowResearchDelegation: true);
        var chunks = await Run(loop, context, new ConcurrentQueue<string>());

        Assert.Equal("Vou pesquisar a previsão.", string.Concat(chunks.Where(chunk => chunk.Content is not null).Select(chunk => chunk.Content)));
    }

    [Fact]
    public async Task WhitespaceBeforeADelegationStillAnnouncesTheIntent()
    {
        var delegation = new ModelToolCall("call_1", ResearchToolName, JsonSerializer.SerializeToElement(new
        {
            intent = "Vou pesquisar a previsão.", brief = "Pesquisar a previsão do tempo de amanhã."
        }));
        var model = new ScriptedModel([new Round(["\n\n"], Done([delegation]))]);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance,
            new AegisMetrics(), new WebSearchOptions());
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "pedido", AllowResearchDelegation: true);
        var chunks = await Run(loop, context, new ConcurrentQueue<string>());

        Assert.Equal("Vou pesquisar a previsão.", string.Concat(chunks.Where(chunk => chunk.Content is not null).Select(chunk => chunk.Content)).Trim());
    }

    private static string[] DeveloperTexts(ModelToolRequest request) => request.InputItems!
        .Where(item => item.TryGetProperty("role", out var role) && role.GetString() == "developer")
        .Select(item => item.GetProperty("content").GetString()!)
        .ToArray();

    private static string[] ToolNames(ModelToolRequest request) => request.Tools.Select(tool => tool.Name).ToArray();

    private static int Count(IEnumerable<string> events, string value) => events.Count(e => e == value);

    private static int IndexOf(IEnumerable<string> events, string value) => events.ToList().IndexOf(value);

    private static IEnumerable<string> Segments(IEnumerable<ModelStreamChunk> chunks) =>
        chunks.Where(chunk => chunk.FinalSpeechSegment is not null).Select(chunk => chunk.FinalSpeechSegment!);

    private static AegisToolLoop CreateLoop(ScriptedModel model, params IAegisTool[] tools) =>
        new(model, new AegisToolRegistry(tools), NullLogger<AegisToolLoop>.Instance, new AegisMetrics());

    private static ToolExecutionContext Voice(ConcurrentQueue<string> events, Task<VoiceDirectionOutcome>? judge = null, bool direct = true, bool research = false) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "pedido", Origin: HandsFreeReply.Origin, VoiceSessionId: Guid.NewGuid(),
            VoiceSegments: true, AcceptVoiceTurn: (_, _) => { events.Enqueue("accept"); return Task.CompletedTask; },
            AllowResearchDelegation: research)
        {
            DirectVoiceReply = direct,
            VoiceDirection = judge
        };

    private static async Task<List<ModelStreamChunk>> Run(AegisToolLoop loop, ToolExecutionContext context, ConcurrentQueue<string> events)
    {
        var chunks = new List<ModelStreamChunk>();
        await foreach (var chunk in loop.StreamAsync(new ModelRequest("prompt", "pedido"), context))
        {
            if (chunk.FinalSpeechSegment is { } segment) events.Enqueue("segment:" + segment);
            chunks.Add(chunk);
        }
        events.Enqueue("finished");
        return chunks;
    }

    private static ModelToolCall Call(string name) =>
        new("call_1", name, JsonSerializer.SerializeToElement(new { }));

    private static ModelToolStreamChunk Done(IReadOnlyList<ModelToolCall> calls) =>
        new(null, true, calls, [], Provider: "fake", Model: "fake", Purpose: ModelPurpose.Chat,
            AuditData: new LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, "{}", null, null));

    private sealed record Round(IReadOnlyList<string> Deltas, ModelToolStreamChunk Completed, Action<string>? Hook = null);

    private sealed class ScriptedModel(IReadOnlyList<Round> rounds) : IAegisModelClient
    {
        public List<ModelToolRequest> Requests { get; } = [];

        public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(
            ModelToolRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var round = rounds[Requests.Count];
            Requests.Add(request);
            for (var index = 0; index < round.Deltas.Count; index++)
            {
                round.Hook?.Invoke("delta" + index);
                yield return new ModelToolStreamChunk(round.Deltas[index], false, [], []);
            }
            round.Hook?.Invoke("completed");
            yield return round.Completed;
        }

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingTool(string name, ConcurrentQueue<string> events) : IAegisTool
    {
        public string Name => name;
        public string Description => "Ferramenta de teste";
        public JsonElement ParametersSchema => JsonSerializer.SerializeToElement(new { type = "object" });

        public Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            events.Enqueue("tool");
            return Task.FromResult(new AegisToolResult(true, "{\"ok\":true}"));
        }
    }
}
