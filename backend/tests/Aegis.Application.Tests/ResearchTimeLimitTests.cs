// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Runtime.CompilerServices;
using System.Text.Json;
using Aegis.Application.Chat;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Application.Voice;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ResearchTimeLimitTests
{

    [Theory]
    [InlineData(true, false, 40, true)]
    [InlineData(true, true, 600, false)]
    [InlineData(false, false, 600, false)]
    public void VoiceResearchIs40SecondsAndAsksDeeperOnlyTheFirstTime(bool handsFree, bool deeper, int seconds, bool ask)
    {
        var limit = ResearchTimeLimit.For(handsFree, deeper);
        Assert.Equal(TimeSpan.FromSeconds(seconds), limit.Duration);
        Assert.Equal(ask, limit.AskDeeper);
    }

    [Fact]
    public void FindingsThatDidNotFitTheSpokenAnswerStayForTheFollowUp()
    {
        var (spoken, notes) = Aegis.Infrastructure.Chat.ResearchWorker.SplitNotes("Resumo curto.\n[[ANOTACOES]]\nOutros: A, B.");
        Assert.Equal("Resumo curto.", spoken);
        var metadata = ToolReceipts.MergeNotes(null, notes!);
        Assert.Contains("Outros: A, B.", ToolReceipts.DescribeNotes(metadata));
        Assert.Equal(("Só isso.", (string?)null), Aegis.Infrastructure.Chat.ResearchWorker.SplitNotes("Só isso."));
        Assert.Equal(("Achei tudo.", (string?)null), Aegis.Infrastructure.Chat.ResearchWorker.SplitNotes("[[ANOTACOES]]\nAchei tudo."));
        Assert.Null(ToolReceipts.DescribeNotes(null));
    }

    [Fact]
    public async Task WhenTheLimitEndsTheModelLosesResearchToolsAndKeepsItsFindingsAndAsks()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var model = new ScriptedModel(clock,
            (round, request) => round switch
            {
                1 => Lookup(clock, TimeSpan.FromMinutes(1)),
                2 => Lookup(clock, TimeSpan.FromMinutes(2)),
                _ => Answer("Encontrei a fonte A. Não confirmei o item B. Quer uma pesquisa mais aprofundada?")
            });
        var context = Context(new ResearchTimeLimit(TimeSpan.FromMinutes(2), AskDeeper: true));

        var (text, last) = await RunLastChunk(model, clock, context);

        Assert.Equal("Encontrei a fonte A. Não confirmei o item B. Quer uma pesquisa mais aprofundada?", text);
        Assert.Contains(context.Receipts, receipt => receipt.State == "limit");
        // Before the limit the research tools are offered; after it none is, and the lookup tool stays.
        Assert.Contains("delegate_web_research", ToolNames(model.Rounds[1]));
        Assert.Contains("request_web_search", ToolNames(model.Rounds[1]));
        var stopped = model.Rounds[2];
        Assert.Empty(ToolNames(stopped).Where(name => name is "request_web_search" or "delegate_web_research" or "read_public_page"));
        Assert.Contains("fake_lookup", ToolNames(stopped));
        Assert.Null(stopped.NativeSearchActionBudget);
        Assert.Contains(Notes(stopped), note => note.Contains("termine perguntando se o usuário quer uma pesquisa mais aprofundada", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALimitThatEndsWithoutAQuestionOnlyStopsTheResearchTools()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var model = new ScriptedModel(clock,
            (round, request) => round == 1 ? Lookup(clock, TimeSpan.FromMinutes(11)) : Answer("Parcial."));
        var context = Context(ResearchTimeLimit.For(handsFree: false, deeper: false));

        var (text, last) = await RunLastChunk(model, clock, context);

        Assert.Equal("Parcial.", text);
        Assert.Contains(context.Receipts, receipt => receipt.State == "limit");
        Assert.Empty(ToolNames(model.Rounds[1]).Where(name => name is "request_web_search" or "delegate_web_research"));
        var notes = Notes(model.Rounds[1]);
        Assert.Contains(notes, note => note.Contains("ferramentas de pesquisa web foram desligadas", StringComparison.Ordinal));
        Assert.DoesNotContain(notes, note => note.Contains("aprofundada", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ResearchToolsStayWhileTheLimitHasNotEnded()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var model = new ScriptedModel(clock,
            (round, request) => round == 1 ? Lookup(clock, TimeSpan.FromMinutes(1)) : Answer("Completo."));
        var context = Context(new ResearchTimeLimit(TimeSpan.FromMinutes(2), AskDeeper: true));

        var (text, last) = await RunLastChunk(model, clock, context);

        Assert.Equal("Completo.", text);
        Assert.DoesNotContain(context.Receipts, receipt => receipt.State == "limit");
        Assert.Contains("delegate_web_research", ToolNames(model.Rounds[1]));
        Assert.DoesNotContain(Notes(model.Rounds[1]), note => note.Contains("tempo de pesquisa", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeeperDelegationIsReadOnlyFromTheWebToolWithItsDepth()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var model = new ScriptedModel(clock, (round, request) => Delegation(
            new { intent = "Vou aprofundar.", brief = "Pedido, fontes já confirmadas e o que falta.", depth = "deeper" }));
        var context = Context(new ResearchTimeLimit(TimeSpan.FromMinutes(10), AskDeeper: false));

        var (text, last) = await RunLastChunk(model, clock, context);

        Assert.True(last.DelegateDeeper);
        Assert.Equal("Pedido, fontes já confirmadas e o que falta.", last.DelegatedResearchBrief);
    }

    [Fact]
    public async Task AFirstDelegationIsNotDeeper()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var model = new ScriptedModel(clock, (round, request) => Delegation(
            new { intent = "Vou pesquisar.", brief = "Pedido." }));

        var (text, last) = await RunLastChunk(model, clock, Context(ResearchTimeLimit.For(handsFree: true, deeper: false)));

        Assert.False(last.DelegateDeeper);
        Assert.Equal("Pedido.", last.DelegatedResearchBrief);
    }

    // A real research runs every search inside ONE round and has no client tool call: only the provider client can cut it.
    private static ToolExecutionContext NativeContext(ResearchTimeLimit limit, bool handsFree = false) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Pesquise duas coisas.", handsFree ? HandsFreeReply.Origin : null, AllowResearchDelegation: false)
        {
            ResearchLimit = limit
        };

    private static IEnumerable<ModelToolStreamChunk> StoppedRound(ManualTimeProvider clock, TimeSpan spent, string? narration = null)
    {
        clock.Advance(spent);
        if (narration is not null) yield return new ModelToolStreamChunk(narration, false, [], []);
        yield return Finished(null, []) with { ResearchStopped = true };
    }

    [Fact]
    public async Task ANativeRoundCutAtTheLimitRunsOneMoreRoundWithoutResearchAndKeepsTheReceipt()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var model = new ScriptedModel(clock, (round, request) => round == 1
            ? StoppedRound(clock, TimeSpan.FromMinutes(3), "Vou pesquisar.")
            : Answer("Achei a fonte A. Não confirmei o B."));
        var context = NativeContext(new ResearchTimeLimit(TimeSpan.FromMinutes(2), AskDeeper: false));

        var (text, _) = await RunLastChunk(model, clock, context);

        Assert.Equal(2, model.Rounds.Count);
        Assert.NotNull(model.Rounds[0].NativeSearchActionBudget);
        Assert.Equal(context.ResearchStopsAt, model.Rounds[0].ResearchStopsAt);
        Assert.Null(model.Rounds[1].NativeSearchActionBudget);
        Assert.Null(model.Rounds[1].ResearchStopsAt);
        Assert.Contains(Notes(model.Rounds[1]), note => note.Contains("ferramentas de pesquisa web foram desligadas", StringComparison.Ordinal));
        Assert.Contains(context.Receipts, receipt => receipt.State == "limit");
        Assert.Equal("Vou pesquisar.\n\nAchei a fonte A. Não confirmei o B.", text);
    }

    [Fact]
    public async Task ACutNativeRoundWithNoFinishedSearchStillGetsTheAnswerRound()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var model = new ScriptedModel(clock, (round, request) => round == 1
            ? StoppedRound(clock, TimeSpan.FromMinutes(11))
            : Answer("Não consegui confirmar nada a tempo."));

        var (text, _) = await RunLastChunk(model, clock, NativeContext(ResearchTimeLimit.For(false, false)));

        Assert.Equal("Não consegui confirmar nada a tempo.", text);
        Assert.Equal(2, model.Rounds.Count);
    }

    [Fact]
    public async Task ARoundThatFinishedItsFinalTextAfterTheLimitIsNotRepeated()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var model = new ScriptedModel(clock, (round, request) =>
        {
            clock.Advance(TimeSpan.FromMinutes(3));
            return Answer("Resposta completa.");
        });

        var (text, _) = await RunLastChunk(model, clock, NativeContext(new ResearchTimeLimit(TimeSpan.FromMinutes(2), AskDeeper: true)));

        Assert.Equal("Resposta completa.", text);
        Assert.Single(model.Rounds);
        Assert.DoesNotContain(Notes(model.Rounds[0]), note => note.Contains("tempo de pesquisa", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASpokenResearchCutInsideTheNativeRoundOffersTheDeeperOne()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var model = new ScriptedModel(clock, (round, request) => round switch
        {
            1 => GateCall(),
            2 => StoppedRound(clock, TimeSpan.FromMinutes(3)),
            _ => Answer("Achei a fonte A. Quer uma pesquisa mais aprofundada?")
        });
        var context = NativeContext(ResearchTimeLimit.For(handsFree: true, deeper: false), handsFree: true);

        var (text, _) = await RunLastChunk(model, clock, context);

        Assert.Equal(3, model.Rounds.Count);
        Assert.NotNull(model.Rounds[1].NativeSearchActionBudget);
        Assert.Null(model.Rounds[2].NativeSearchActionBudget);
        Assert.Contains(Notes(model.Rounds[2]), note => note.Contains("termine perguntando se o usuário quer uma pesquisa mais aprofundada", StringComparison.Ordinal));
        Assert.Contains(context.Receipts, receipt => receipt.State == "limit");
        Assert.Contains("aprofundada", text);
    }

    [Fact]
    public async Task TheNonStreamedPathAlsoRunsTheRoundWithoutResearchAfterACut()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-27T12:00:00Z"));
        var rounds = new List<ModelToolRequest>();
        var model = new ResponseModel(request =>
        {
            rounds.Add(request);
            if (rounds.Count == 1) clock.Advance(TimeSpan.FromMinutes(11));
            return new ModelToolResponse(rounds.Count == 1 ? "" : "Resposta parcial.", "fake", "fake", ModelPurpose.Chat, [], [], null, null,
                new LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, null, null, null), ResearchStopped: rounds.Count == 1);
        });
        var context = NativeContext(ResearchTimeLimit.For(false, false));

        var response = await Loop(model, clock).RunAsync(new ModelRequest("Instruções.", "Pesquise duas coisas."), context);

        Assert.Equal("Resposta parcial.", response.Content);
        Assert.Equal(2, rounds.Count);
        Assert.NotNull(rounds[0].ResearchStopsAt);
        Assert.Null(rounds[1].NativeSearchActionBudget);
        Assert.Contains(context.Receipts, receipt => receipt.State == "limit");
    }

    private static IEnumerable<ModelToolStreamChunk> GateCall()
    {
        yield return Finished(null, [new ModelToolCall("call_gate", "request_web_search", Empty())]);
    }

    private sealed class ResponseModel(Func<ModelToolRequest, ModelToolResponse> respond) : IAegisModelClient
    {
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(respond(request));

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static AegisToolLoop Loop(IAegisModelClient model, ManualTimeProvider clock) =>
        new(model, new AegisToolRegistry([new LookupTool()]), NullLogger<AegisToolLoop>.Instance,
            new AegisMetrics(), new WebSearchOptions(), clock: clock);

    private static ToolExecutionContext Context(ResearchTimeLimit limit) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Pesquise duas coisas.", AllowResearchDelegation: true)
        {
            ResearchLimit = limit
        };

    // Returns the streamed text and the final chunk (which carries the delegation or the completion).
    private static async Task<(string Text, ModelStreamChunk Last)> RunLastChunk(ScriptedModel model, ManualTimeProvider clock, ToolExecutionContext context)
    {
        var text = new System.Text.StringBuilder();
        ModelStreamChunk? last = null;
        await foreach (var chunk in Loop(model, clock).StreamAsync(new ModelRequest("Instruções.", "Pesquise duas coisas."), context))
        {
            text.Append(chunk.Content);
            last = chunk;
        }
        return (text.ToString(), last ?? throw new InvalidOperationException("A rodada não respondeu."));
    }

    private static IEnumerable<ModelToolStreamChunk> Lookup(ManualTimeProvider clock, TimeSpan spent)
    {
        clock.Advance(spent);
        yield return Finished(null, [new ModelToolCall(Guid.NewGuid().ToString("N"), "fake_lookup", Empty())]);
    }

    // Providers stream the text as deltas and close the round with a done chunk.
    private static IEnumerable<ModelToolStreamChunk> Answer(string text)
    {
        yield return new ModelToolStreamChunk(text, false, [], []);
        yield return Finished(null, []);
    }

    private static IEnumerable<ModelToolStreamChunk> Delegation(object arguments)
    {
        yield return Finished(null, [new ModelToolCall("call_delegate", ResearchDelegation.ToolName,
            JsonSerializer.SerializeToElement(arguments))]);
    }

    private static ModelToolStreamChunk Finished(string? content, IReadOnlyList<ModelToolCall> calls) =>
        new(content, true, calls, [], Provider: "fake", Model: "fake",
            AuditData: new LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, null, null, null));

    private static JsonElement Empty() => JsonSerializer.SerializeToElement(new { });

    private static IEnumerable<string> ToolNames(ModelToolRequest round) => round.Tools.Select(tool => tool.Name);

    private static IEnumerable<string> Notes(ModelToolRequest round) =>
        (round.InputItems ?? []).Where(item => item.TryGetProperty("role", out var role) && role.GetString() == "developer")
            .Select(item => item.GetProperty("content").GetString() ?? "");

    private sealed class LookupTool : IAegisTool
    {
        public string Name => "fake_lookup";
        public string Description => "Consulta um dado de teste.";
        public JsonElement ParametersSchema => Empty();
        public Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AegisToolResult(true, "{\"ok\":true}"));
    }

    private sealed class ScriptedModel(ManualTimeProvider clock, Func<int, ModelToolRequest, IEnumerable<ModelToolStreamChunk>> script) : IAegisModelClient
    {
        public List<ModelToolRequest> Rounds { get; } = [];

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Rounds.Add(request);
            foreach (var chunk in script(Rounds.Count, request)) yield return chunk;
        }
    }
}
