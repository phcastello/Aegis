// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Memory;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Application.Turns;
using Aegis.Application.Voice;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Section 8 (forgetting and restrictions by entity). Invented stories only.
public sealed class MemoryForgetEntityTests
{
    private static readonly DateTimeOffset Dec1 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static MemoryClaimAttributes Stated() =>
        new(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private sealed record World(AegisDbContext Db, MemoryService Service, MemoryEntity Marlo, MemoryEntity Zelia, Conversation Conversation,
        ChatMessage Asked, MemoryClaimStore Claims);

    private static async Task<World> BuildAsync(AegisDbContext db, AegisMetrics metrics)
    {
        var claims = new MemoryClaimStore(db);
        var marlo = new MemoryEntity("Marlo", "pessoa", Dec1);
        var zelia = new MemoryEntity("Zelia", "pessoa", Dec1);
        var conversation = new Conversation();
        db.MemoryEntities.AddRange(marlo, zelia);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var asked = new ChatMessage(conversation.Id, ChatRoles.User, "Esqueça tudo do Marlo", Dec1);
        db.ChatMessages.Add(asked);
        await db.SaveChangesAsync();
        async Task Claim(string text, params MemoryEntity[] who)
        {
            var claim = new MemoryRecord(text, null, null, Dec1, Stated());
            await claims.CreateClaimAsync(claim, who.Select(e => new MemoryParticipant(claim.Id, e.Id, "pessoa", e.CanonicalName, null,
                asked.Id, MemoryParticipantLink.Resolved, Dec1)).ToArray(), Dec1, default);
        }
        await Claim("Marlo coleciona selos antigos", marlo);
        await Claim("Marlo e Zelia remam aos sábados", marlo, zelia);
        await Claim("Zelia cultiva orquídeas", zelia);
        var service = new MemoryService(new MemoryStore(db), TimeProvider.System, metrics,
            automatic: new MemoryAutomaticOptions { ClaimsEnabled = true }, claimStore: claims);
        return new(db, service, marlo, zelia, conversation, asked, claims);
    }

    private static string Confirmation(AegisToolResult result)
    {
        using var json = JsonDocument.Parse(result.Content);
        return json.RootElement.GetProperty("confirmation").GetString()!;
    }

    private static async Task<ChatMessage> LaterAnswerAsync(World w)
    {
        var answer = new ChatMessage(w.Conversation.Id, ChatRoles.User, "Sim, pode apagar", DateTimeOffset.UtcNow.AddMinutes(2));
        w.Db.ChatMessages.Add(answer);
        await w.Db.SaveChangesAsync();
        return answer;
    }

    [NodePostgresTests.PostgresFact]
    public Task ForgetEntityReportsReachThenErasesOnlyAfterALaterConfirmation() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        using var metrics = new AegisMetrics();
        var w = await BuildAsync(db, metrics);
        var tool = new MemoryForgetEntityTool(w.Service, db, TimeProvider.System);
        var context = new ToolExecutionContext(w.Conversation.Id, w.Asked.Id, "Esqueça tudo do Marlo");

        var prepared = await tool.ExecuteAsync(Json(new { name = "Marlo" }), context);
        using (var json = JsonDocument.Parse(prepared.Content))
        {
            Assert.Equal("needs_confirmation", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, json.RootElement.GetProperty("claims").GetInt32());
            Assert.Equal(1, json.RootElement.GetProperty("sharedWithOthers").GetInt32());
        }
        Assert.DoesNotContain(await db.MemoryRecords.AsNoTracking().ToListAsync(), x => x.Content == "");

        // Same turn: the request message is older than the preparation, so the confirmation is refused and nothing goes.
        var sameTurn = await tool.ExecuteAsync(Json(new { entityId = w.Marlo.Id, confirmation = Confirmation(prepared) }), context);
        Assert.False(sameTurn.Success);
        Assert.Equal(0, await db.MemoryRestrictions.CountAsync());

        var answer = await LaterAnswerAsync(w);
        var done = await tool.ExecuteAsync(Json(new { entityId = w.Marlo.Id, confirmation = Confirmation(prepared) }),
            new ToolExecutionContext(w.Conversation.Id, answer.Id, answer.Content));
        Assert.True(done.Success, done.Content);
        db.ChangeTracker.Clear();
        var contents = await db.MemoryRecords.Select(x => x.Content).ToListAsync();
        Assert.Equal(2, contents.Count(x => x == ""));
        Assert.Contains("Zelia cultiva orquídeas", contents);
        Assert.True(await db.MemoryRestrictions.AnyAsync(x => x.Kind == MemoryRestrictionKind.ForgetLimit && x.EntityIds.Contains(w.Marlo.Id)));
        Assert.True(await db.MemoryContextExclusions.AnyAsync(x => x.MessageId == w.Asked.Id));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task AChangedSetOrAnAmbiguousNameChangesNothingAndAsksAgain() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        using var metrics = new AegisMetrics();
        var w = await BuildAsync(db, metrics);
        var tool = new MemoryForgetEntityTool(w.Service, db, TimeProvider.System);
        var context = new ToolExecutionContext(w.Conversation.Id, w.Asked.Id, "x");
        var prepared = await tool.ExecuteAsync(Json(new { name = "Marlo" }), context);
        var extra = new MemoryRecord("Marlo mora perto do rio", null, null, Dec1, Stated());
        await w.Claims.CreateClaimAsync(extra, [new MemoryParticipant(extra.Id, w.Marlo.Id, "pessoa", "Marlo", null, null, MemoryParticipantLink.Resolved, Dec1)], Dec1, default);
        var answer = await LaterAnswerAsync(w);

        var again = await tool.ExecuteAsync(Json(new { entityId = w.Marlo.Id, confirmation = Confirmation(prepared) }),
            new ToolExecutionContext(w.Conversation.Id, answer.Id, answer.Content));
        using (var json = JsonDocument.Parse(again.Content))
        {
            Assert.Equal("reach_changed_ask_again", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(3, json.RootElement.GetProperty("claims").GetInt32());
        }
        db.ChangeTracker.Clear();
        Assert.DoesNotContain(await db.MemoryRecords.ToListAsync(), x => x.Content == "");

        db.MemoryEntities.Add(new MemoryEntity("Zelia", "cachorro", Dec1));
        await db.SaveChangesAsync();
        var ambiguous = await tool.ExecuteAsync(Json(new { name = "Zelia" }), context);
        Assert.Contains("ambiguous", ambiguous.Content);
        Assert.DoesNotContain("orquídeas", ambiguous.Content);
        Assert.DoesNotContain(await db.MemoryRecords.ToListAsync(), x => x.Content == "");
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task DoNotMentionSilencesAutomaticRecallButNotADirectQuestionAndDoNotLearnBlocksIngestion() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        using var metrics = new AegisMetrics();
        var w = await BuildAsync(db, metrics);
        var retriever = new MemoryClaimRetriever(new MemoryStore(db), new MemoryClaimRetrieverOptions(), TimeProvider.System);
        var tool = new MemoryRestrictEntityTool(w.Service);
        var context = new ToolExecutionContext(w.Conversation.Id, w.Asked.Id, "x");
        Assert.Contains("selos", (await retriever.BuildAutomaticContextResultAsync("e o Marlo?", [], default)).Text);

        Assert.True((await tool.ExecuteAsync(Json(new { name = "Marlo", mode = "do_not_mention" }), context)).Success);
        Assert.True((await tool.ExecuteAsync(Json(new { name = "Marlo", mode = "do_not_learn" }), context)).Success);

        var automatic = await retriever.BuildAutomaticContextResultAsync("e o Marlo?", [], default);
        Assert.DoesNotContain("selos", automatic.Text);
        Assert.DoesNotContain("remam", automatic.Text);
        var direct = await retriever.SearchAsync(new(["Marlo"], [], "Marlo", null, null, 5, 3500), default);
        Assert.Contains(direct.Items, x => x.Line.Contains("selos"));
        Assert.False(await w.Claims.MayLearnFromSourceAsync([w.Marlo.Id], DateTimeOffset.UtcNow, default));

        Assert.True((await tool.ExecuteAsync(Json(new { name = "Marlo", mode = "lift" }), context)).Success);
        Assert.Contains("selos", (await retriever.BuildAutomaticContextResultAsync("e o Marlo?", [], default)).Text);
        Assert.True(await w.Claims.MayLearnFromSourceAsync([w.Marlo.Id], DateTimeOffset.UtcNow, default));
    }, null);

    [Fact]
    public async Task ExcludedMessagesNeverReachTheInterruptionClassifier()
    {
        var options = new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AegisDbContext(options);
        await db.Database.EnsureCreatedAsync();
        using var metrics = new AegisMetrics();
        using var registry = new ActiveTurnRegistry(metrics);
        var conversation = new Conversation();
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var kept = new ChatMessage(conversation.Id, ChatRoles.Assistant, "resposta comum sobre o tempo", Dec1);
        var hidden = new ChatMessage(conversation.Id, ChatRoles.Assistant, "texto esquecido sobre selos", Dec1.AddMinutes(1));
        db.ChatMessages.AddRange(kept, hidden);
        db.MemoryContextExclusions.Add(new MemoryContextExclusion(hidden.Id, "owner_forget", Dec1));
        await db.SaveChangesAsync();
        var model = new Capture();
        var judge = new VoiceInterruptionDecisionService(model, registry, db, new VoiceInterruptionReceipts(TimeProvider.System),
            new MemoryService(new MemoryStore(db), TimeProvider.System, metrics));

        await judge.ClassifyAsync(new VoiceInterruptionRequest(Guid.NewGuid(), conversation.Id, "espera"), null, default);

        Assert.NotNull(model.Input);
        Assert.Contains("resposta comum", model.Input);
        Assert.DoesNotContain("selos", model.Input);
    }

    private sealed class Capture : IAegisModelClient
    {
        private static readonly LlmRequestAuditData Audit = new("fake", "fake", true, 1, "{}", 200, "{}", null, null);
        public string? Input;
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Input = request.Request.Input;
            return Task.FromResult(new ModelToolResponse("", "fake", "fake", ModelPurpose.Chat, [], [], null, null, Audit));
        }
        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
