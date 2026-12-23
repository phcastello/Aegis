// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Aegis.Application.Chat;
using Aegis.Application.Llm;
using Aegis.Application.Memory;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Prompts;
using Aegis.Application.Runtime;
using Aegis.Application.Tools;
using Aegis.Application.Turns;
using Aegis.Application.Voice;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

/// <summary>ChatService with the parallel direction judge: the direct voice reply contract for hands-free turns.</summary>
public sealed class DirectVoiceChatTests
{
    [Fact]
    public async Task AnIgnoringJudgeYieldsOneIgnoredEventAndPersistsNothing()
    {
        var (chat, db, model) = Create([Reply("<fala>Oi.</fala>", null)], new Gate(false));

        var events = await Collect(chat.StreamMessageAsync(Request("Mãe, você viu minhas chaves?")));

        Assert.Equal(new[] { "ignored" }, events.Select(item => item.Type));
        Assert.Empty(model.Requests);
        Assert.Empty(db.Conversations);
        Assert.Empty(db.ChatMessages);
    }

    [Fact]
    public async Task AnAttendingJudgeOffersNoTerminalToolAndPersistsTheSpokenText()
    {
        var (chat, db, model) = Create([Reply("<fala>Tudo certo.</fala>", null)], new Gate(true));

        var events = await Collect(chat.StreamMessageAsync(Request("Quanto é dois mais dois?")));

        Assert.Equal("done", events[^1].Type);
        var first = model.Requests[0];
        var names = first.Tools.Select(tool => tool.Name).ToArray();
        Assert.DoesNotContain("hands_free_end", names);
        Assert.DoesNotContain(FinalSpeechSegments.ToolName, names);
        Assert.DoesNotContain(HandsFreeDirection.IgnoreToolName, names);

        var context = string.Join("\n", first.InputItems!.Select(item => item.GetRawText()));
        Assert.Contains("Formato da fala", context);
        Assert.DoesNotContain("Antes de responder, consultar", context);

        var assistant = db.ChatMessages.Single(message => message.Role == ChatRoles.Assistant);
        Assert.Equal("Tudo certo.", assistant.Content);
        Assert.DoesNotContain("<fala>", assistant.Content);
    }

    [Fact]
    public async Task AnUnavailableJudgeStillAnswersTheOwnerButHoldsItsLearning()
    {
        var (chat, db, _) = Create([Reply("<fala>Tudo certo.</fala>", null)], new Outcomes(VoiceDirectionOutcome.Unavailable), Memory(claims: true));
        var events = await Collect(chat.StreamMessageAsync(Request("Quanto é dois mais dois?")));
        Assert.Equal("done", events[^1].Type);
        Assert.Equal("Tudo certo.", db.ChatMessages.Single(message => message.Role == ChatRoles.Assistant).Content);
        Assert.Equal(MemoryExtractionStatus.Held, (await db.MemoryExtractionJobs.SingleAsync()).Status);
    }

    [Fact]
    public async Task RecalledLinesReachTheRequestOnlyAfterADirectedJudge()
    {
        var (chat, _, model) = await CreateRecall(new Outcomes(VoiceDirectionOutcome.Directed), seed: true);
        await Collect(chat.StreamMessageAsync(Request("Quais chás a Marta Viana gosta?")));
        Assert.Single(model.Requests);
        Assert.True(CarriesRecall(model));
    }

    [Fact]
    public async Task RecalledLinesAreAbsentWhenTheJudgeIsUnavailableOrNotDirected()
    {
        var (unavailable, _, unavailableModel) = await CreateRecall(new Outcomes(VoiceDirectionOutcome.Unavailable), seed: true);
        await Collect(unavailable.StreamMessageAsync(Request("Quais chás a Marta Viana gosta?")));
        Assert.Single(unavailableModel.Requests);
        Assert.False(CarriesRecall(unavailableModel));

        var (ignored, _, ignoredModel) = await CreateRecall(new Outcomes(VoiceDirectionOutcome.NotDirected), seed: true);
        var events = await Collect(ignored.StreamMessageAsync(Request("Quais chás a Marta Viana gosta?")));
        Assert.Equal("ignored", events[^1].Type);
        Assert.Empty(ignoredModel.Requests);
    }

    [Fact]
    public async Task NothingFoundSendsTheSamePayloadAsTheFlagOff()
    {
        var request = Request("Quais chás a Marta Viana gosta?");
        var (withRecall, _, withModel) = await CreateRecall(new Outcomes(VoiceDirectionOutcome.Directed), seed: false);
        await Collect(withRecall.StreamMessageAsync(request));
        var (plain, _, plainModel) = Create([Reply("<fala>Hortelã.</fala>", null)], new Outcomes(VoiceDirectionOutcome.Directed), Memory(claims: true));
        await Collect(plain.StreamMessageAsync(request));
        Assert.False(CarriesRecall(withModel));
        Assert.Equal(JsonSerializer.Serialize(plainModel.Requests[0].InputItems), JsonSerializer.Serialize(withModel.Requests[0].InputItems));
    }

    [Fact]
    public async Task WithoutAParallelJudgeNoRecalledLinesAreAdded()
    {
        var (chat, _, model) = await CreateRecall(null, seed: true);
        await Collect(chat.StreamMessageAsync(Request("Quais chás a Marta Viana gosta?")));
        Assert.Single(model.Requests);
        Assert.False(CarriesRecall(model));
    }

    [Fact]
    public async Task ALateLocalReadIsDroppedAndTheTurnGoesOn()
    {
        var (chat, _, model) = await CreateRecall(new Outcomes(VoiceDirectionOutcome.Directed), seed: true, recallTimeoutMs: 0);
        var events = await Collect(chat.StreamMessageAsync(Request("Quais chás a Marta Viana gosta?")));
        Assert.Equal("done", events[^1].Type);
        Assert.False(CarriesRecall(model));
    }

    [Fact]
    public async Task WithoutTheClaimsFlagAnUnavailableTurnLearnsAsBefore()
    {
        var (chat, db, _) = Create([Reply("<fala>Tudo certo.</fala>", null)], new Outcomes(VoiceDirectionOutcome.Unavailable), Memory(claims: false));
        await Collect(chat.StreamMessageAsync(Request("Quanto é dois mais dois?")));
        Assert.Equal(MemoryExtractionStatus.Pending, (await db.MemoryExtractionJobs.SingleAsync()).Status);
    }

    [Fact]
    public async Task HandsFreeSpeechThatCannotBeIgnoredIsHeldUntilAPositiveSign()
    {
        var (chat, db, _) = Create([Reply("Tudo certo.", null)], gate: null, Memory(claims: true));
        var events = await Collect(chat.StreamMessageAsync(new SendMessageRequest
        {
            TurnId = Guid.NewGuid(), Origin = "hands_free", VoiceSessionId = Guid.NewGuid(), VoiceSegments = true,
            Content = "Quanto é dois mais dois?"
        }));
        Assert.Equal("done", events[^1].Type);
        // Nothing decided the direction, so this speech is not a positive sign for learning.
        Assert.Equal(MemoryExtractionStatus.Held, (await db.MemoryExtractionJobs.SingleAsync()).Status);
    }

    [Fact]
    public async Task APositiveLaterTurnReleasesTheHeldSpeechOfTheSameConversation()
    {
        var (chat, db, _) = Create([Reply("<fala>Primeira.</fala>", null), Reply("<fala>Segunda.</fala>", null)],
            new Outcomes(VoiceDirectionOutcome.Unavailable, VoiceDirectionOutcome.Directed), Memory(claims: true));
        var first = await Collect(chat.StreamMessageAsync(Request("Primeira pergunta.")));
        var conversation = first.First(item => item.ConversationId is not null).ConversationId;
        await Collect(chat.StreamMessageAsync(Request("Segunda pergunta.", conversation)));
        var jobs = await db.MemoryExtractionJobs.ToListAsync();
        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, job => Assert.Equal(MemoryExtractionStatus.Pending, job.Status));
    }

    [Fact]
    public async Task AnUnavailableTurnWithoutAPositiveSignalStaysHeld()
    {
        var (chat, db, _) = Create([Reply("<fala>Primeira.</fala>", null), Reply("<fala>Segunda.</fala>", null)],
            new Outcomes(VoiceDirectionOutcome.Unavailable, VoiceDirectionOutcome.Unavailable), Memory(claims: true));
        var first = await Collect(chat.StreamMessageAsync(Request("Primeira pergunta.")));
        var conversation = first.First(item => item.ConversationId is not null).ConversationId;
        await Collect(chat.StreamMessageAsync(Request("Segunda pergunta.", conversation)));
        var jobs = await db.MemoryExtractionJobs.ToListAsync();
        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, job => Assert.Equal(MemoryExtractionStatus.Held, job.Status));
    }

    [Fact]
    public async Task ATypedMessageReleasesTheHeldSpeechOfTheConversation()
    {
        var (chat, db, _) = Create([Reply("<fala>Primeira.</fala>", null), Reply("Resposta digitada.", null)],
            new Outcomes(VoiceDirectionOutcome.Unavailable), Memory(claims: true));
        var first = await Collect(chat.StreamMessageAsync(Request("Primeira pergunta.")));
        var conversation = first.First(item => item.ConversationId is not null).ConversationId;
        await chat.SendMessageAsync(new SendMessageRequest { ConversationId = conversation, Content = "Digitado." });
        var jobs = await db.MemoryExtractionJobs.ToListAsync();
        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, job => Assert.Equal(MemoryExtractionStatus.Pending, job.Status));
    }

    [Fact]
    public async Task WithoutAJudgeTheSegmentedContractIsUnchanged()
    {
        var segments = new ModelToolCall("call_1", FinalSpeechSegments.ToolName, JsonSerializer.SerializeToElement(new
        {
            segments = new[] { "Oi." }, continuation = "close"
        }));
        var (chat, _, model) = Create([Reply(null, segments)], gate: null);

        await Collect(chat.StreamMessageAsync(Request("Oi")));

        var names = model.Requests[0].Tools.Select(tool => tool.Name).ToArray();
        Assert.Contains(FinalSpeechSegments.ToolName, names);
        Assert.DoesNotContain("hands_free_end", names);
    }

    [NodePostgresTests.PostgresFact]
    public Task RecallOnARealDatabaseWithAParallelJudgeCompletesAndCarriesTheLine() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (chat, _, model) = await CreateRecall(new SlowDirected(), seed: true, database: db);

        var events = await Collect(chat.StreamMessageAsync(Request("O que a Marta Viana gosta de beber?")));

        Assert.Equal("done", events[^1].Type);
        Assert.True(CarriesRecall(model));
    });

    private static SendMessageRequest Request(string content, Guid? conversation = null) => new()
    {
        TurnId = Guid.NewGuid(), Origin = "hands_free", VoiceSessionId = Guid.NewGuid(),
        VoiceSegments = true, AllowSilentIgnore = true, Content = content, ConversationId = conversation
    };

    private static MemoryAutomaticOptions Memory(bool claims) => new() { Enabled = true, ClaimsEnabled = claims };

    // Hands-free recall fixture: one claim about an invented person, optionally seeded, read through a local-only retriever.
    private static async Task<(ChatService Chat, AegisDbContext Db, ScriptedModel Model)> CreateRecall(
        IVoiceDirectionGate? gate, bool seed, int recallTimeoutMs = 5000, AegisDbContext? database = null)
    {
        var db = database ?? new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var now = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        var entity = new MemoryEntity("Marta Viana", "pessoa", now);
        db.MemoryEntities.Add(entity);
        await db.SaveChangesAsync();
        if (seed)
        {
            var claim = new MemoryRecord("Marta Viana prefere chá de hortelã.", null, null, now,
                new(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
            await new MemoryClaimStore(db).CreateClaimAsync(claim, [new MemoryParticipant(claim.Id, entity.Id, "pessoa", entity.CanonicalName,
                null, null, MemoryParticipantLink.Resolved, now)], now, CancellationToken.None);
        }
        var retriever = new MemoryClaimRetriever(new MemoryStore(db), new MemoryClaimRetrieverOptions { LocalRecallTimeoutMs = recallTimeoutMs }, TimeProvider.System);
        var metrics = new AegisMetrics();
        var registry = new ActiveTurnRegistry(metrics);
        var voice = DispatchProxy.Create<IVoiceService, Proxy>();
        ((Proxy)(object)voice).Call = (_, args) => Task.FromResult(registry.Register((Guid)args![0]!, (Guid)args[1]!));
        var titles = DispatchProxy.Create<IConversationTitleJobQueue, Proxy>();
        ((Proxy)(object)titles).Call = (_, _) => ValueTask.CompletedTask;
        var model = new ScriptedModel([Reply("<fala>Hortelã.</fala>", null)]);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance, metrics);
        var chat = new ChatService(db, new PromptBuilder(new Runtime()), loop, titles, registry, voice, voiceDirection: gate,
            automaticMemory: Memory(claims: true), claims: retriever);
        return (chat, db, model);
    }

    private static bool CarriesRecall(ScriptedModel model) =>
        JsonSerializer.Serialize(model.Requests[0].InputItems).Contains("recuperada automaticamente");

    private static ModelToolResponse Reply(string? content, ModelToolCall? call) => new(
        content ?? "", "fake", "fake", ModelPurpose.Chat, call is null ? [] : [call], [], null, null,
        new LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, "{}", null, null));

    private static (ChatService Chat, AegisDbContext Db, ScriptedModel Model) Create(
        IReadOnlyList<ModelToolResponse> responses, IVoiceDirectionGate? gate, MemoryAutomaticOptions? memory = null)
    {
        var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var metrics = new AegisMetrics();
        var registry = new ActiveTurnRegistry(metrics);
        var voice = DispatchProxy.Create<IVoiceService, Proxy>();
        ((Proxy)(object)voice).Call = (_, args) => Task.FromResult(registry.Register((Guid)args![0]!, (Guid)args[1]!));
        var titles = DispatchProxy.Create<IConversationTitleJobQueue, Proxy>();
        ((Proxy)(object)titles).Call = (_, _) => ValueTask.CompletedTask;
        var model = new ScriptedModel(responses);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance, metrics);
        var chat = new ChatService(db, new PromptBuilder(new Runtime()), loop, titles, registry, voice, voiceDirection: gate,
            automaticMemory: memory);
        return (chat, db, model);
    }

    private static async Task<List<ChatStreamEvent>> Collect(IAsyncEnumerable<ChatStreamEvent> events)
    {
        var result = new List<ChatStreamEvent>();
        await foreach (var item in events) result.Add(item);
        return result;
    }

    private sealed class Gate(bool attend) : IVoiceDirectionGate
    {
        public Task<VoiceDirectionOutcome> AttendAsync(IReadOnlyList<(string Role, string Content)> recent, string utterance, CancellationToken cancellationToken) =>
            Task.FromResult(attend ? VoiceDirectionOutcome.Directed : VoiceDirectionOutcome.NotDirected);
    }

    private sealed class SlowDirected : IVoiceDirectionGate
    {
        public async Task<VoiceDirectionOutcome> AttendAsync(IReadOnlyList<(string Role, string Content)> recent, string utterance, CancellationToken cancellationToken)
        {
            await Task.Delay(200, cancellationToken);
            return VoiceDirectionOutcome.Directed;
        }
    }

    private sealed class Outcomes(params VoiceDirectionOutcome[] outcomes) : IVoiceDirectionGate
    {
        private int next;

        public Task<VoiceDirectionOutcome> AttendAsync(IReadOnlyList<(string Role, string Content)> recent, string utterance, CancellationToken cancellationToken) =>
            Task.FromResult(outcomes[next++]);
    }

    private sealed class ScriptedModel(IReadOnlyList<ModelToolResponse> responses) : IAegisModelClient
    {
        public List<ModelToolRequest> Requests { get; } = [];

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(responses[Requests.Count - 1]);
        }

        public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(
            ModelToolRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await RespondWithToolsAsync(request, cancellationToken);
            if (response.Content.Length > 0) yield return new(response.Content, false, [], []);
            yield return new(null, true, response.ToolCalls, response.OutputItems, response.ResponseId, response.Provider,
                response.Model, response.Purpose, response.MetadataJson, response.AuditData);
        }
    }

    public class Proxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Call { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args);
    }

    private sealed class Runtime : IRuntimeContextProvider
    {
        public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default) => Task.FromResult("Horário atual");
    }
}
