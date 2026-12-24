// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Invented stories only. memory_update on the claims path: who the memory is about, and how it changes.
public sealed class MemoryClaimCorrectionTests
{
    private static readonly DateTimeOffset Dec1 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec10 = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed record Story(Conversation Conversation, ChatMessage Message);

    private static MemoryClaimAttributes Stated() =>
        new(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);

    private static MemoryService ServiceFor(AegisDbContext db, AegisMetrics metrics) =>
        new(new MemoryStore(db), TimeProvider.System, metrics, automatic: new MemoryAutomaticOptions { ClaimsEnabled = true },
            claimStore: new MemoryClaimStore(db));

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private static ToolExecutionContext Context(Story story) => new(story.Conversation.Id, story.Message.Id, "corrige a memória");

    private static Task<AegisToolResult> Update(MemoryService service, Story story, object args) =>
        new MemoryUpdateTool(service).ExecuteAsync(Json(args), Context(story), Ct);

    private static async Task<Story> StoryAsync(AegisDbContext db)
    {
        var conversation = new Conversation();
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync(Ct);
        var message = new ChatMessage(conversation.Id, ChatRoles.User, "conversa inventada", Dec1);
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync(Ct);
        return new(conversation, message);
    }

    private static async Task<MemoryEntity> EntityAsync(AegisDbContext db, string name, string type = "pessoa")
    {
        var entity = new MemoryEntity(name, type, Dec1);
        db.MemoryEntities.Add(entity);
        await db.SaveChangesAsync(Ct);
        return entity;
    }

    private static async Task<MemoryRecord> ClaimAsync(AegisDbContext db, Story story, string text,
        IReadOnlyList<(Guid? EntityId, string Role, string? Mention, MemoryParticipantLink Link)> people,
        MemoryClaimAttributes? attributes = null, DateTimeOffset? validFrom = null, DateTimeOffset? validUntil = null)
    {
        var claim = new MemoryRecord(text, validFrom, validUntil, Dec1, attributes ?? Stated());
        var rows = people.Select(p => new MemoryParticipant(claim.Id, p.EntityId, p.Role, p.Mention, p.Mention is null ? null : text,
            story.Message.Id, p.Link, Dec1)).ToArray();
        await new MemoryClaimStore(db).CreateClaimAsync(claim, rows, Dec1, Ct);
        db.MemoryEvidences.Add(new MemoryEvidence(claim.Id, MemorySourceKind.UserStatement, story.Conversation.Id, story.Message.Id, Dec1, Dec1));
        await db.SaveChangesAsync(Ct);
        return claim;
    }

    // The owner can only correct what memory_search showed in this conversation.
    private static async Task ObserveAsync(AegisDbContext db, Story story, params MemoryRecord[] records)
    {
        await new MemoryStore(db).WriteAsync(async s =>
        {
            await s.ObserveAsync(story.Conversation.Id, records, "memory_search", DateTimeOffset.UtcNow, Ct);
            return 0;
        }, Ct);
    }

    private static string ErrorOf(AegisToolResult result)
    {
        using var doc = JsonDocument.Parse(result.Content);
        return doc.RootElement.GetProperty("error").GetString()!;
    }

    private static Guid NewMemoryId(AegisToolResult result)
    {
        Assert.True(result.Success, result.Content);
        using var doc = JsonDocument.Parse(result.Content);
        return doc.RootElement.GetProperty("memory").GetProperty("memoryId").GetGuid();
    }

    [Fact]
    public void NamesWithQualifierAreMatchedExactlyAndBareNamesReachTheirHomonyms()
    {
        Assert.True(MemoryClaimCorrection.Named("LIA", "LIA"));
        Assert.True(MemoryClaimCorrection.Named("LIA (PRIMA)", "LIA"));
        Assert.False(MemoryClaimCorrection.Named("LIA", "LIA (PRIMA)"));
        Assert.False(MemoryClaimCorrection.Named("LIA (OUTRA)", "LIA (PRIMA)"));
    }

    [Fact]
    public void TextWithSwappedNameEqualsNewTextOnlyWhenNothingElseChanged()
    {
        var swap = new[] { new MemoryClaimSwap(null, "Rute Lima", Guid.Empty, "Rute Souza") };
        Assert.True(MemoryClaimCorrection.SameAfterSwaps("Rute Lima mora em Curitiba", "Rute Souza mora em Curitiba", swap));
        Assert.False(MemoryClaimCorrection.SameAfterSwaps("Rute Lima mora em Curitiba", "Rute Souza mora em Recife", swap));
    }

    [Fact]
    public void OneForOneChangeKeepsMentionOnlyWhenItDoesNotCarryTheLeftName()
    {
        var lima = new MemoryEntity("Rute Lima", "pessoa", Dec1);
        var souza = new MemoryEntity("Rute Souza", "pessoa", Dec1);
        var claim = Guid.NewGuid();
        var names = new Dictionary<Guid, string> { [lima.Id] = "Rute Lima" };
        var carrying = new MemoryParticipant(claim, lima.Id, "pessoa", "a Rute Lima", null, null, MemoryParticipantLink.Resolved, Dec1);
        var contextual = new MemoryParticipant(claim, lima.Id, "pessoa", "a prima", null, null, MemoryParticipantLink.Resolved, Dec1);

        var (rowsCarrying, swapsCarrying) = MemoryClaimCorrection.Reconcile([], [carrying], [(souza, null)], names, Dec1);
        var (rowsContextual, _) = MemoryClaimCorrection.Reconcile([], [contextual], [(souza, null)], names, Dec1);

        Assert.Equal("Rute Souza", rowsCarrying.Single().Mention);
        Assert.Equal("a prima", rowsContextual.Single().Mention);
        Assert.Equal(lima.Id, swapsCarrying.Single().FromEntityId);
    }

    [NodePostgresTests.PostgresFact]
    public Task SwappedPersonWithSameFirstNameMovesLinkRelationAndRetrieval() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var lima = await EntityAsync(db, "Rute Lima");
        var souza = await EntityAsync(db, "Rute Souza");
        var curitiba = await EntityAsync(db, "Curitiba", "lugar");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Rute Lima mora em Curitiba", [(lima.Id, "pessoa", "Rute Lima", MemoryParticipantLink.Resolved), (curitiba.Id, "lugar", "Curitiba", MemoryParticipantLink.Resolved)]);
        await new MemoryClaimStore(db).AddRelationAsync(lima.Id, "MORA_EM", curitiba.Id, null, null, claim.Id, Dec1, Ct);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Rute Souza mora em Curitiba" });

        var newId = NewMemoryId(result);
        using var doc = JsonDocument.Parse(result.Content);
        Assert.Equal("corrected", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("relationsKept").GetInt32());
        db.ChangeTracker.Clear();
        var rows = await db.MemoryParticipants.AsNoTracking().Where(p => p.ClaimId == newId).ToArrayAsync(Ct);
        Assert.Contains(rows, p => p.EntityId == souza.Id && p.Link == MemoryParticipantLink.Resolved);
        Assert.DoesNotContain(rows, p => p.EntityId == lima.Id);
        Assert.True(await db.MemoryRelations.AnyAsync(r => r.SubjectEntityId == souza.Id && r.Predicate == "MORA_EM" &&
            r.ObjectEntityId == curitiba.Id && r.Status == MemoryStatus.Active, Ct));
        var store = new MemoryClaimStore(db);
        Assert.Empty(await store.ActiveClaimsForEntitiesAsync([lima.Id], DateTimeOffset.UtcNow, Ct));
        Assert.Contains(await store.ActiveClaimsForEntitiesAsync([souza.Id], DateTimeOffset.UtcNow, Ct), c => c.Id == newId);
    });

    [NodePostgresTests.PostgresFact]
    public Task PendingPersonBecomesTheRightPerson() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Dora mora em Recife", [(null, "pessoa", "minha prima", MemoryParticipantLink.Pending)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Dora mora em Recife", people = new[] { new { name = "Dora" } } });

        var newId = NewMemoryId(result);
        db.ChangeTracker.Clear();
        var rows = await db.MemoryParticipants.AsNoTracking().Where(p => p.ClaimId == newId).ToArrayAsync(Ct);
        var linked = Assert.Single(rows);
        Assert.Equal(dora.Id, linked.EntityId);
        Assert.Equal(MemoryParticipantLink.Resolved, linked.Link);
        Assert.Equal("minha prima", linked.Mention);
    });

    [NodePostgresTests.PostgresFact]
    public Task ProjectOrganizationAnimalAndObjectAreCorrectedTheSameWay() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        (string Type, string Old, string New)[] kinds =
        [
            ("projeto", "Projeto Aurora", "Projeto Boreal"),
            ("organizacao", "Clínica Sol", "Clínica Lua"),
            ("animal", "Bolinha", "Mel"),
            ("objeto", "Violão Azul", "Violão Verde"),
        ];
        using var metrics = new AegisMetrics();
        foreach (var (type, oldName, newName) in kinds)
        {
            var before = await EntityAsync(db, oldName, type);
            var after = await EntityAsync(db, newName, type);
            var story = await StoryAsync(db);
            var claim = await ClaimAsync(db, story, $"{oldName} está atrasado", [(before.Id, "tema", oldName, MemoryParticipantLink.Resolved)]);
            await ObserveAsync(db, story, claim);

            var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = $"{newName} está atrasado" });

            var newId = NewMemoryId(result);
            db.ChangeTracker.Clear();
            var ids = await db.MemoryParticipants.AsNoTracking().Where(p => p.ClaimId == newId).Select(p => p.EntityId).ToArrayAsync(Ct);
            Assert.Equal(new Guid?[] { after.Id }, ids);
        }
    });

    [NodePostgresTests.PostgresFact]
    public Task HomonymWithoutEntityIdWritesNothingAndListsCandidates() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var first = await EntityAsync(db, "Rute");
        await EntityAsync(db, "Rute");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Rute gosta de café", [(first.Id, "pessoa", "Rute", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Rute gosta de chá" });

        Assert.False(result.Success);
        Assert.Equal("memory_identity_ambiguous", ErrorOf(result));
        using var doc = JsonDocument.Parse(result.Content);
        Assert.Equal(2, doc.RootElement.GetProperty("candidates").GetArrayLength());
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.MemoryRecords.CountAsync(x => x.Status == MemoryStatus.Active, Ct));
        Assert.Equal("Rute gosta de café", (await db.MemoryRecords.AsNoTracking().FirstAsync(x => x.Id == claim.Id, Ct)).Content);
    });

    [NodePostgresTests.PostgresFact]
    public Task EntityIdResolvesHomonymAndUnknownIdIsRefused() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var first = await EntityAsync(db, "Rute");
        await EntityAsync(db, "Rute");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Rute gosta de café", [(first.Id, "pessoa", "Rute", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();
        var service = ServiceFor(db, metrics);

        var unknown = await Update(service, story, new { memoryId = claim.Id, content = "Rute gosta de chá", people = new[] { new { name = "Rute", entityId = Guid.NewGuid() } } });
        Assert.Equal("memory_entity_not_found", ErrorOf(unknown));

        var result = await Update(service, story, new { memoryId = claim.Id, content = "Rute gosta de chá", people = new[] { new { name = "Rute", entityId = first.Id } } });
        var newId = NewMemoryId(result);
        db.ChangeTracker.Clear();
        Assert.Equal(new Guid?[] { first.Id }, await db.MemoryParticipants.AsNoTracking().Where(p => p.ClaimId == newId).Select(p => p.EntityId).ToArrayAsync(Ct));
    });

    [NodePostgresTests.PostgresFact]
    public Task OmittedAttributesStayAndSameTextKeepsRelation() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var recife = await EntityAsync(db, "Recife", "lugar");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Dora mora em Recife", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved), (recife.Id, "lugar", "Recife", MemoryParticipantLink.Resolved)]);
        await new MemoryClaimStore(db).AddRelationAsync(dora.Id, "MORA_EM", recife.Id, null, null, claim.Id, Dec1, Ct);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Dora mora em Recife", condition = "por enquanto" });

        var newId = NewMemoryId(result);
        using var doc = JsonDocument.Parse(result.Content);
        Assert.Equal(1, doc.RootElement.GetProperty("relationsKept").GetInt32());
        db.ChangeTracker.Clear();
        var next = await db.MemoryRecords.AsNoTracking().FirstAsync(x => x.Id == newId, Ct);
        Assert.Equal(MemoryMode.Actual, next.Mode);
        Assert.Equal(MemoryCertainty.Firm, next.Certainty);
        Assert.Equal(MemoryBasis.Stated, next.Basis);
        Assert.Equal("por enquanto", next.Condition);
        Assert.True(await db.MemoryRelations.AnyAsync(r => r.SubjectEntityId == dora.Id && r.Predicate == "MORA_EM" && r.Status == MemoryStatus.Active, Ct));
    });

    [NodePostgresTests.PostgresFact]
    public Task RelatedListsTheSisterOfTheSameMessageOnly() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var lima = await EntityAsync(db, "Rute Lima");
        await EntityAsync(db, "Rute Souza");
        var story = await StoryAsync(db);
        var otherStory = await StoryAsync(db);
        var target = await ClaimAsync(db, story, "Rute Lima chegou ontem", [(lima.Id, "pessoa", "Rute Lima", MemoryParticipantLink.Resolved)]);
        var sister = await ClaimAsync(db, story, "Rute Lima viaja amanhã", [(lima.Id, "pessoa", "Rute Lima", MemoryParticipantLink.Resolved)]);
        await ClaimAsync(db, otherStory, "Rute Lima trabalha no hospital", [(lima.Id, "pessoa", "Rute Lima", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, target);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = target.Id, content = "Rute Souza chegou ontem" });

        Assert.True(result.Success, result.Content);
        using var doc = JsonDocument.Parse(result.Content);
        var related = doc.RootElement.GetProperty("related").EnumerateArray().Select(x => x.GetProperty("memoryId").GetGuid()).ToArray();
        Assert.Equal(new[] { sister.Id }, related);
    });

    [NodePostgresTests.PostgresFact]
    public Task UpdateKeepsTheOldVersionAsRevision() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Dora mora em Recife", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Dora mora em Olinda", change = "update" });

        NewMemoryId(result);
        db.ChangeTracker.Clear();
        Assert.Equal(MemorySupersessionKind.Revision, (await db.MemoryRecords.AsNoTracking().FirstAsync(x => x.Id == claim.Id, Ct)).SupersessionKind);
    });

    [NodePostgresTests.PostgresFact]
    public Task RestrictedPersonRefusesWithoutWriting() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var lima = await EntityAsync(db, "Rute Lima");
        var souza = await EntityAsync(db, "Rute Souza");
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotLearn, [souza.Id], null, null, Dec1));
        await db.SaveChangesAsync(Ct);
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Rute Lima mora em Curitiba", [(lima.Id, "pessoa", "Rute Lima", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Rute Souza mora em Curitiba" });

        Assert.Equal("memory_restricted", ErrorOf(result));
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.MemoryRecords.CountAsync(x => x.Status == MemoryStatus.Active, Ct));
    });

    [NodePostgresTests.PostgresFact]
    public Task IntendedWithPastPeriodStaysCorrectable() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var story = await StoryAsync(db);
        var intention = new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);
        var claim = await ClaimAsync(db, story, "Dora vai morar em Recife", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved)],
            intention, Dec1, Dec10);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Dora vai morar em Recife em janeiro" });

        NewMemoryId(result);
    });

    [NodePostgresTests.PostgresFact]
    public Task SecondCorrectionOfTheSameMemoryIsRefusedWithoutDuplicating() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Dora mora em Recife", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();
        var service = ServiceFor(db, metrics);

        NewMemoryId(await Update(service, story, new { memoryId = claim.Id, content = "Dora mora em Olinda" }));
        var second = await Update(service, story, new { memoryId = claim.Id, content = "Dora mora em Belém" });

        Assert.Equal("memory_not_active", ErrorOf(second));
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.MemoryRecords.CountAsync(x => x.Status == MemoryStatus.Active, Ct));
    });

    [NodePostgresTests.PostgresFact]
    public Task WasCorrectedAwayRecognisesOnlyTheSourceMessageOfACorrection() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Dora mora em Recife", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();
        NewMemoryId(await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Dora mora em Olinda" }));
        var store = new MemoryClaimStore(db);

        Assert.True(await store.WasCorrectedAwayAsync(claim.ContentHash, [], story.Message.Id, Ct));
        Assert.False(await store.WasCorrectedAwayAsync(claim.ContentHash, [], Guid.NewGuid(), Ct));
    });

    // The first reading said the wrong person, the owner fixed it, and a slow or repeated reading of the same message arrives with other words.
    [NodePostgresTests.PostgresFact]
    public Task ALateReadingNeverBringsBackThePersonTheOwnerRemoved() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora"); var nina = await EntityAsync(db, "Nina");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Dora mora em Recife", [(dora.Id, "pessoa", "ela", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();
        NewMemoryId(await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Nina mora em Recife", people = new[] { new { name = "Nina" } } }));
        db.ChangeTracker.Clear();
        var message = story.Message;
        var source = new MemoryExtractionSource(message.ConversationId, message.Id, message.Content, message.CreatedAt, []);
        async Task<MemoryExtractionSummary> Read(MemoryEntity who, string text) => await MemoryClaimIngestionTests.Ingestion(db).ApplyAsync(source,
            new("Teodora", message.Id, message.Content, message.CreatedAt, [], [], [new("e1", who, [])]),
            new([new(text, message.Content, "new", null, "actual", "firm", "stated", null, null, null, new(null, null, null, "unknown"),
                [new("a", "pessoa", who.CanonicalName, null, null, "known", "e1", message.Content, message.Id.ToString())], null, [])]), Ct);
        Assert.Contains("corrected_away", (await Read(dora, "Dora está morando no Recife.")).SkipReasons!.Keys);
        Assert.Equal(1, (await Read(nina, "Nina gosta de Recife.")).Created);
    });

    [NodePostgresTests.PostgresFact]
    public Task TextChangeBeyondNamesDropsTheRelationAndSaysSo() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var recife = await EntityAsync(db, "Recife", "lugar");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Dora mora em Recife", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved), (recife.Id, "lugar", "Recife", MemoryParticipantLink.Resolved)]);
        await new MemoryClaimStore(db).AddRelationAsync(dora.Id, "MORA_EM", recife.Id, null, null, claim.Id, Dec1, Ct);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Dora mora em Recife desde criança" });

        NewMemoryId(result);
        using var doc = JsonDocument.Parse(result.Content);
        Assert.Equal(0, doc.RootElement.GetProperty("relationsKept").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("relationsDropped").GetInt32());
        db.ChangeTracker.Clear();
        Assert.False(await db.MemoryRelations.AnyAsync(r => r.SubjectEntityId == dora.Id && r.Status == MemoryStatus.Active, Ct));
    });

    [NodePostgresTests.PostgresFact]
    public Task UnknownNameCreatesTheEntityAndReportedByChangesTheBasis() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var lima = await EntityAsync(db, "Rute Lima");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Rute Lima chegou ontem", [(lima.Id, "pessoa", "Rute Lima", MemoryParticipantLink.Resolved)]);
        var sister = await ClaimAsync(db, story, "Rute Lima viaja amanhã", [(lima.Id, "pessoa", "Rute Lima", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Tina Prado chegou ontem",
            people = new[] { new { name = "Tina Prado" } }, reportedBy = "o vizinho", basis = "reported" });

        var newId = NewMemoryId(result);
        using var doc = JsonDocument.Parse(result.Content);
        var root = doc.RootElement;
        Assert.Equal("Rute Lima", root.GetProperty("before").GetProperty("people")[0].GetProperty("name").GetString());
        Assert.Equal("Tina Prado", root.GetProperty("after").GetProperty("people")[0].GetProperty("name").GetString());
        var changed = root.GetProperty("changed").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("people", changed);
        Assert.Contains("basis", changed);
        db.ChangeTracker.Clear();
        var tina = await db.MemoryEntities.AsNoTracking().SingleAsync(e => e.CanonicalName == "Tina Prado", Ct);
        Assert.True(await db.MemoryParticipants.AnyAsync(p => p.ClaimId == newId && p.EntityId == tina.Id, Ct));
        Assert.True(await db.MemoryProjectionJobs.AnyAsync(j => j.AggregateId == tina.Id && j.ProjectionTarget == MemoryProjectionTarget.Graph, Ct));
        var next = await db.MemoryRecords.AsNoTracking().FirstAsync(x => x.Id == newId, Ct);
        Assert.Equal(MemoryBasis.Reported, next.Basis);
        Assert.Equal("o vizinho", next.AttributedText);
        // The sister claim was listed as related, so the owner can correct it in the same conversation.
        Assert.True(await new MemoryStore(db).WasObservedAsync(story.Conversation.Id, sister.Id, DateTimeOffset.UtcNow, Ct));
    });

    [NodePostgresTests.PostgresFact]
    public Task UnchangedWhenNothingDiffers() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Dora mora em Recife", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();

        var result = await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Dora mora em Recife" });

        Assert.True(result.Success, result.Content);
        using var doc = JsonDocument.Parse(result.Content);
        Assert.Equal("unchanged", doc.RootElement.GetProperty("status").GetString());
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.MemoryRecords.CountAsync(Ct));
    });

    [NodePostgresTests.PostgresFact]
    public Task ANewDateDropsTheExpressionOfTheOldOne() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var story = await StoryAsync(db);
        var plan = await ClaimAsync(db, story, "Dora vai se mudar", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved)],
            new(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, "março de 2027", MemoryTimePrecision.Approximate),
            DateTimeOffset.Parse("2027-03-01T00:00:00-03:00"), DateTimeOffset.Parse("2027-04-01T00:00:00-03:00"));
        await ObserveAsync(db, story, plan);
        using var metrics = new AegisMetrics();
        var id = NewMemoryId(await Update(ServiceFor(db, metrics), story, new { memoryId = plan.Id, content = "Dora vai se mudar",
            validFrom = "2027-04-10T00:00:00-03:00", validUntil = "2027-04-11T00:00:00-03:00" }));
        db.ChangeTracker.Clear();
        var next = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == id, Ct);
        Assert.Equal("planejado; previsto em 2027-04-10", MemoryTimePhrase.ForModel(next, Dec10, null));
        Assert.Equal("Previsto em 10 abr 2027", MemoryTimePhrase.ForMap(next, Dec10, null));
    });

    [NodePostgresTests.PostgresFact]
    public Task APlanEndedByMistakeIsOpenedAgain() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var story = await StoryAsync(db);
        var store = new MemoryClaimStore(db);
        var plan = await ClaimAsync(db, story, "Dora vai se mudar", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved)],
            new(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        var told = await ClaimAsync(db, story, "Dora desistiu", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Resolved)]);
        await store.AddEffectAsync(told.Id, plan.Id, MemoryClaimEffect.Abandons, Dec10, Ct);
        var closed = await store.ReviseAsync(plan.Id, MemorySupersessionKind.Revision, null, null, Dec10, Dec10, Ct);
        await db.SaveChangesAsync(Ct);
        Assert.Single(await store.IntentionOutcomesAsync([closed.Id], Ct));
        await ObserveAsync(db, story, closed);
        using var metrics = new AegisMetrics();
        var id = NewMemoryId(await Update(ServiceFor(db, metrics), story, new { memoryId = closed.Id, content = "Dora vai se mudar", mode = "intended" }));
        db.ChangeTracker.Clear();
        Assert.Empty(await store.IntentionOutcomesAsync([id], Ct));
        Assert.Null((await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == id, Ct)).ValidUntil);
    });

    [NodePostgresTests.PostgresFact]
    public Task NamingAProbablePersonConfirmsHimAndNamingTheOwnerAddsNobody() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var dora = await EntityAsync(db, "Dora");
        var owner = await EntityAsync(db, "Otto");
        owner.MarkOwner(Dec1);
        var story = await StoryAsync(db);
        var claim = await ClaimAsync(db, story, "Dora jantou com Otto", [(dora.Id, "pessoa", "Dora", MemoryParticipantLink.Probable), (owner.Id, "declarant", null, MemoryParticipantLink.Resolved)]);
        await ObserveAsync(db, story, claim);
        using var metrics = new AegisMetrics();
        var id = NewMemoryId(await Update(ServiceFor(db, metrics), story, new { memoryId = claim.Id, content = "Dora jantou com Otto",
            people = new[] { new { name = "Dora" }, new { name = "Otto" } } }));
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.MemoryEntities.CountAsync(Ct));
        var rows = await db.MemoryParticipants.AsNoTracking().Where(x => x.ClaimId == id).ToArrayAsync(Ct);
        Assert.Equal(2, rows.Length);
        Assert.All(rows, x => Assert.Equal(MemoryParticipantLink.Resolved, x.Link));
    });
}
