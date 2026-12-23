// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Aegis.Application.Tests;

// Invented story: Marina says in December she worked on project Farol in January, then corrects it on Dec 20.
// Every test runs on a disposable database through NodePostgresTests.WithDatabase.
public sealed class MemoryClaimFoundationTests
{
    private const string BeforeClaimFoundation = "20261221120000_AddOwnerChatModel";
    private static readonly DateTimeOffset Jan1 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Feb1 = new(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Jan10 = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec1 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec10 = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec15 = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec20 = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec25 = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec30 = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
    private const string FirstText = "Marina trabalhou no projeto Farol em janeiro";
    private const string CorrectedText = "Marina não trabalhou no projeto Farol em janeiro";

    private static MemoryClaimAttributes Stated(string? timeText = null, MemoryBasis basis = MemoryBasis.Stated,
        Guid? attributed = null, string? attributedText = null) =>
        new(MemoryMode.Actual, MemoryCertainty.Firm, basis, attributed, attributedText, null, timeText, MemoryTimePrecision.Approximate);

    private static async Task<MemoryEntity> AddEntityAsync(AegisDbContext db, string name)
    {
        var entity = new MemoryEntity(name, "pessoa", Dec1);
        db.MemoryEntities.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private static MemoryParticipant Participant(Guid claimId, Guid? entityId, MemoryParticipantLink link, string? mention, DateTimeOffset at) =>
        new(claimId, entityId, "pessoa", mention, null, null, link, at);

    // Story part 1: a claim in December about January, then the December 20 correction (a new version of the same lineage).
    private static async Task<(MemoryRecord First, MemoryRecord Corrected)> CreateStoryAsync(MemoryClaimStore store, AegisDbContext db, MemoryEntity marina)
    {
        var first = new MemoryRecord(FirstText, Jan1, null, Dec1, Stated("em janeiro"));
        await store.CreateClaimAsync(first, [Participant(first.Id, marina.Id, MemoryParticipantLink.Resolved, "Marina", Dec1)], Dec1, CancellationToken.None);
        var corrected = await store.ReviseAsync(first.Id, MemorySupersessionKind.Correction, CorrectedText, Jan1, Feb1, Dec20, CancellationToken.None);
        return (first, corrected);
    }

    [NodePostgresTests.PostgresFact]
    public Task CorrectionAnswersWhatWasKnownInDecemberAndWhatWasValidInJanuary() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var (first, corrected) = await CreateStoryAsync(store, db, marina);

        // Question 1: what did the Aegis know on Dec 10 about January? The first claim, still positive.
        Assert.Equal(new[] { first.Id }, (await store.KnownAtAsync(Dec10, CancellationToken.None)).Select(x => x.Id));
        // What is known on Dec 25: only the correction.
        Assert.Equal(new[] { corrected.Id }, (await store.KnownAtAsync(Dec25, CancellationToken.None)).Select(x => x.Id));
        // Question 2: what was valid in January, given what is known now? Only the correction.
        Assert.Equal(new[] { corrected.Id }, (await store.ValidAtGivenKnownNowAsync(Jan10, CancellationToken.None)).Select(x => x.Id));
        // The entity's active claims in January follow the same rule.
        Assert.Equal(new[] { corrected.Id }, (await store.ActiveClaimsForEntitiesAsync([marina.Id], Jan10, CancellationToken.None)).Select(x => x.Id));

        var old = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == first.Id);
        Assert.Equal(MemoryStatus.Superseded, old.Status);
        Assert.Equal(MemorySupersessionKind.Correction, old.SupersessionKind);
        Assert.Equal(Dec20, old.SupersededAt);
        Assert.Equal(first.LineageId, corrected.LineageId);
        Assert.Equal(first.Id, corrected.LineageId);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task PendingMentionsNeverResolveButStayFindableAndProbableCounts() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var pending = new MemoryRecord("Ficou de mandar o orçamento para a moça do ateliê", null, null, Dec1,
            new(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        await store.CreateClaimAsync(pending, [Participant(pending.Id, null, MemoryParticipantLink.Pending, "a moça do ateliê", Dec1)], Dec1, CancellationToken.None);
        var probable = new MemoryRecord("Marina gosta de café", null, null, Dec1, Stated());
        await store.CreateClaimAsync(probable, [Participant(probable.Id, marina.Id, MemoryParticipantLink.Probable, "Marina", Dec1)], Dec1, CancellationToken.None);

        Assert.Equal(new[] { probable.Id }, (await store.ActiveClaimsForEntitiesAsync([marina.Id], Jan10, CancellationToken.None)).Select(x => x.Id));
        var found = await store.FindPendingByMentionAsync("  A MOÇA do   ateliê ", CancellationToken.None);
        Assert.Equal(new[] { pending.Id }, found.Select(x => x.ClaimId));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task MergedEntitiesShareClaimsAndCyclesAreRefused() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var other = await AddEntityAsync(db, "Marina do Ateliê");
        var claim = new MemoryRecord("Marina do Ateliê prefere reuniões curtas", null, null, Dec1, Stated());
        await store.CreateClaimAsync(claim, [Participant(claim.Id, other.Id, MemoryParticipantLink.Probable, "Marina do Ateliê", Dec1)], Dec1, CancellationToken.None);

        await store.MergeEntitiesAsync(other.Id, marina.Id, Dec1, CancellationToken.None);
        Assert.Equal(new[] { claim.Id }, (await store.ActiveClaimsForEntitiesAsync([marina.Id], Jan10, CancellationToken.None)).Select(x => x.Id));
        Assert.Equal(new[] { claim.Id }, (await store.ActiveClaimsForEntitiesAsync([other.Id], Jan10, CancellationToken.None)).Select(x => x.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.MergeEntitiesAsync(marina.Id, other.Id, Dec1, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.MergeEntitiesAsync(marina.Id, marina.Id, Dec1, CancellationToken.None));

        await store.MarkOwnerAsync(marina.Id, Dec1, CancellationToken.None);
        await Assert.ThrowsAsync<DbUpdateException>(() => store.MarkOwnerAsync(other.Id, Dec1, CancellationToken.None));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task ErasureRemovesEveryVersionTextButKeepsIdsDatesAndStatus() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var (first, corrected) = await CreateStoryAsync(store, db, marina);

        await store.EraseLineageAsync(corrected.Id, MemoryForgetReason.OwnerRequest, Dec30, CancellationToken.None);

        var rows = await db.MemoryRecords.AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => { Assert.Equal("", r.Content); Assert.NotNull(r.ForgottenAt); Assert.Null(r.Condition); Assert.Null(r.TimeText); });
        Assert.Equal(MemoryStatus.Superseded, rows[0].Status);
        Assert.Equal(Dec20, rows[0].SupersededAt);
        Assert.Equal(corrected.Id, rows[0].SupersededById);
        Assert.Equal(MemoryStatus.Forgotten, rows[1].Status);
        // The hash of the erased text no longer matches it.
        var original = MemoryText.Hash(MemoryText.Normalize(FirstText, MemoryText.MaxContentLength));
        Assert.DoesNotContain(rows, r => r.ContentHash == original);
        Assert.All(await db.MemoryParticipants.AsNoTracking().ToListAsync(), p => Assert.Null(p.Mention));
        // Every version gets its own projection delete.
        var deletes = await db.MemoryProjectionJobs.AsNoTracking()
            .Where(j => j.Operation == MemoryProjectionOperation.Delete && j.AggregateType == MemoryAggregateType.MemoryRecord)
            .Select(j => j.AggregateId).ToListAsync();
        Assert.Contains(first.Id, deletes);
        Assert.Contains(corrected.Id, deletes);
        // Erased claims keep their dates: they were known on Dec 10.
        Assert.Contains(first.Id, (await store.KnownAtAsync(Dec10, CancellationToken.None)).Select(x => x.Id));
        // Erasing again changes nothing.
        await store.EraseLineageAsync(first.Id, MemoryForgetReason.OwnerRequest, Dec30, CancellationToken.None);
        Assert.Equal(2, await db.MemoryRecords.CountAsync());
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task RestrictionsBlockLearningOnlyWhereTheyApply() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var tomas = await AddEntityAsync(db, "Tomás");
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.ForgetLimit, [marina.Id], null, Dec15, Dec1));
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotLearn, [tomas.Id], null, null, Dec1));
        await db.SaveChangesAsync();

        Assert.False(await store.MayLearnFromSourceAsync([marina.Id], Dec10, CancellationToken.None));
        Assert.True(await store.MayLearnFromSourceAsync([marina.Id], Dec20, CancellationToken.None));
        Assert.False(await store.MayLearnFromSourceAsync([marina.Id, tomas.Id], Dec20, CancellationToken.None));
        Assert.False(await store.MayLearnFromSourceAsync([tomas.Id], Dec20, CancellationToken.None));
        // An entity merged into a restricted one carries the restriction.
        var alias = await AddEntityAsync(db, "Tomás do Ateliê");
        await store.MergeEntitiesAsync(alias.Id, tomas.Id, Dec1, CancellationToken.None);
        Assert.False(await store.MayLearnFromSourceAsync([alias.Id], Dec20, CancellationToken.None));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task ExcludedMessagesAreRecordedOnce() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var conversation = new Conversation("Teste de contexto");
        db.Conversations.Add(conversation);
        var message = new ChatMessage(conversation.Id, "user", "Mensagem a deixar de ir ao modelo");
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync();

        await store.ExcludeFromContextAsync([message.Id, message.Id], "forgotten", Dec1, CancellationToken.None);
        await store.ExcludeFromContextAsync([message.Id], "forgotten", Dec1, CancellationToken.None);
        Assert.True(await store.IsContextExcludedAsync(message.Id, CancellationToken.None));
        Assert.False(await store.IsContextExcludedAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(1, await db.MemoryContextExclusions.CountAsync());
    }, null);

    // Same text as fact and as a report never share an identity; the same claim always does.
    [Fact]
    public void ReportedClaimNeverMergesWithTheSameTextStatedAsFact()
    {
        var marina = new MemoryClaimParticipantKey(Guid.Parse("00000000-0000-0000-0000-000000000001"), "pessoa", null);
        var tomas = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var fact = MemoryClaimIdentity.Hash(FirstText, [marina], Stated());
        var reported = MemoryClaimIdentity.Hash(FirstText, [marina], Stated(basis: MemoryBasis.Reported, attributed: tomas, attributedText: "Tomás contou"));
        var repeated = MemoryClaimIdentity.Hash(FirstText, [marina], Stated());
        Assert.NotEqual(fact, reported);
        Assert.Equal(fact, repeated);
        // Each attribute alone separates claims: basis, certainty and mode.
        Assert.NotEqual(fact, MemoryClaimIdentity.Hash(FirstText, [marina], Stated(basis: MemoryBasis.Impression)));
        Assert.NotEqual(fact, MemoryClaimIdentity.Hash(FirstText, [marina],
            new(MemoryMode.Actual, MemoryCertainty.Tentative, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Approximate)));
        Assert.NotEqual(fact, MemoryClaimIdentity.Hash(FirstText, [marina],
            new(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Approximate)));
    }

    [NodePostgresTests.PostgresFact]
    public Task MigrationKeepsLegacyRowsAndErasesThemWithoutLineage() => NodePostgresTests.WithDatabase(async create =>
    {
        // Rows are written with the schema before this migration, then the migration runs.
        await using var db = create();
        var activeId = Guid.NewGuid();
        var supersededId = Guid.NewGuid();
        var entityId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO memory_records (\"Id\",\"Content\",\"ContentHash\",\"Status\",\"Revision\",\"ValidFrom\",\"ValidUntil\",\"CreatedAt\",\"UpdatedAt\") VALUES ({activeId},'Texto antigo ativo','h-active','Active',1,NULL,NULL,{Dec1},{Dec1})");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO memory_records (\"Id\",\"Content\",\"ContentHash\",\"Status\",\"Revision\",\"ValidFrom\",\"ValidUntil\",\"CreatedAt\",\"UpdatedAt\",\"SupersededAt\",\"SupersededById\") VALUES ({supersededId},'Texto antigo substituído','h-old','Superseded',2,NULL,NULL,{Dec1},{Dec1},{Dec10},{activeId})");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO memory_entities (\"Id\",\"CanonicalName\",\"NormalizedName\",\"Revision\",\"CreatedAt\",\"UpdatedAt\") VALUES ({entityId},'Entidade antiga','ENTIDADE ANTIGA',1,{Dec1},{Dec1})");

        await db.GetService<IMigrator>().MigrateAsync();

        await using var after = create();
        var active = await after.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == activeId);
        Assert.Equal("Texto antigo ativo", active.Content);
        Assert.Equal(MemoryStatus.Active, active.Status);
        Assert.Null(active.LineageId);
        Assert.Null(active.Mode);
        Assert.Null(active.Basis);
        Assert.False((await after.MemoryEntities.AsNoTracking().SingleAsync(x => x.Id == entityId)).IsOwner);

        // A pre-migration pair is one claim: erasing the active row erases its predecessor, reached through SupersededById.
        await new MemoryClaimStore(after).EraseLineageAsync(activeId, MemoryForgetReason.OwnerRequest, Dec30, CancellationToken.None);
        await using var check = create();
        Assert.Equal("", (await check.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == supersededId)).Content);
        Assert.Equal("", (await check.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == activeId)).Content);
    }, BeforeClaimFoundation);

    // Forgetting a version logically keeps its text; erasing later must still remove it and keep the first forgetting date.
    [NodePostgresTests.PostgresFact]
    public Task ErasingAVersionForgottenBeforeRemovesItsText() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var (first, corrected) = await CreateStoryAsync(store, db, marina);
        var active = await db.MemoryRecords.SingleAsync(x => x.Id == corrected.Id);
        active.Forget(Dec15);
        await db.SaveChangesAsync();

        await store.EraseLineageAsync(corrected.Id, MemoryForgetReason.OwnerRequest, Dec30, CancellationToken.None);

        var rows = await db.MemoryRecords.AsNoTracking().ToListAsync();
        Assert.All(rows, r => Assert.Equal("", r.Content));
        var forgotten = rows.Single(x => x.Id == corrected.Id);
        Assert.Equal(Dec15, forgotten.ForgottenAt);
        Assert.Equal(MemoryForgetReason.OwnerRequest, forgotten.ForgetReason);
        Assert.DoesNotContain(rows, r => r.ContentHash == MemoryText.Hash(MemoryText.Normalize(CorrectedText, MemoryText.MaxContentLength)));
    }, null);

    // Versions written by the older correction path have their own lineage and are linked only by SupersededById.
    [NodePostgresTests.PostgresFact]
    public Task ErasingReachesVersionsLinkedOnlyBySupersession() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var old = new MemoryRecord(FirstText, Jan1, null, Dec1, Stated("em janeiro"));
        await store.CreateClaimAsync(old, [Participant(old.Id, marina.Id, MemoryParticipantLink.Resolved, "Marina", Dec1)], Dec1, CancellationToken.None);
        var replacement = new MemoryRecord(CorrectedText, Jan1, Feb1, Dec20, Stated("em janeiro"));
        db.MemoryRecords.Add(replacement);
        old.Supersede(replacement.Id, Dec20, MemorySupersessionKind.Correction);
        await db.SaveChangesAsync();

        await store.EraseLineageAsync(old.Id, MemoryForgetReason.OwnerRequest, Dec30, CancellationToken.None);

        var rows = await db.MemoryRecords.AsNoTracking().ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("", r.Content));
    }, null);

    // The database allows one active version per lineage.
    [NodePostgresTests.PostgresFact]
    public Task OnlyOneActiveVersionPerLineageIsStored() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var (first, _) = await CreateStoryAsync(store, db, marina);
        var lineage = first.Id;

        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO memory_records (\"Id\",\"Content\",\"ContentHash\",\"Status\",\"Revision\",\"LineageId\",\"CreatedAt\",\"UpdatedAt\") VALUES ({Guid.NewGuid()},'Outra versão ativa','h-other','Active',1,{lineage},{Dec1},{Dec1})"));
    }, null);

    // A revision that closes a period: the old version stays in what was known, the new one carries the end.
    [NodePostgresTests.PostgresFact]
    public Task RevisionThatClosesAPeriodKeepsWhatWasKnown() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var first = new MemoryRecord(FirstText, Jan1, null, Dec1, Stated("em janeiro"));
        await store.CreateClaimAsync(first, [Participant(first.Id, marina.Id, MemoryParticipantLink.Resolved, "Marina", Dec1)], Dec1, CancellationToken.None);

        var closed = await store.ReviseAsync(first.Id, MemorySupersessionKind.Revision, null, Jan1, Dec15, Dec20, CancellationToken.None);

        Assert.Equal(new[] { first.Id }, (await store.KnownAtAsync(Dec10, CancellationToken.None)).Select(x => x.Id));
        Assert.Equal(new[] { closed.Id }, (await store.KnownAtAsync(Dec25, CancellationToken.None)).Select(x => x.Id));
        Assert.Equal(new[] { closed.Id }, (await store.ValidAtGivenKnownNowAsync(Dec10, CancellationToken.None)).Select(x => x.Id));
        Assert.Empty(await store.ValidAtGivenKnownNowAsync(Dec20, CancellationToken.None));
        Assert.Equal(FirstText, closed.Content);
        var old = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == first.Id);
        Assert.Equal(MemorySupersessionKind.Revision, old.SupersessionKind);
    }, null);

    // Intentions stay retrievable before their ValidFrom; actual claims still wait for it.
    [NodePostgresTests.PostgresFact]
    public Task UpcomingIntentionIsRetrievableBeforeItsValidFrom() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var plan = new MemoryRecord("Pretende convidar a amiga para o jantar de sábado", Dec25, null, Dec1,
            new(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        await store.CreateClaimAsync(plan, [Participant(plan.Id, marina.Id, MemoryParticipantLink.Resolved, "Marina", Dec1)], Dec1, CancellationToken.None);
        var actual = new MemoryRecord("Marina se mudou em dezembro", Dec25, null, Dec1, Stated());
        await store.CreateClaimAsync(actual, [Participant(actual.Id, marina.Id, MemoryParticipantLink.Resolved, "Marina", Dec1)], Dec1, CancellationToken.None);

        var visible = (await store.ActiveClaimsForEntitiesAsync([marina.Id], Dec10, CancellationToken.None)).Select(x => x.Id).ToArray();
        Assert.Contains(plan.Id, visible);
        Assert.DoesNotContain(actual.Id, visible);
    }, null);

    // Erasing removes the texts that the context keeps: references and cached search results.
    [NodePostgresTests.PostgresFact]
    public Task ErasureClearsContextCopiesOfTheText() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var conversation = new Conversation("Teste de cópias");
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var claim = new MemoryRecord(FirstText, Jan1, null, Dec1, Stated("em janeiro"));
        await store.CreateClaimAsync(claim, [Participant(claim.Id, marina.Id, MemoryParticipantLink.Resolved, "Marina", Dec1)], Dec1, CancellationToken.None);
        await new MemoryStore(db).ObserveAsync(conversation.Id, [claim], "memory_search", Dec1, CancellationToken.None);
        Assert.Contains(await db.ToolContextEntries.AsNoTracking().ToListAsync(), e => e.DataJson.Contains("projeto Farol"));

        await store.EraseLineageAsync(claim.Id, MemoryForgetReason.OwnerRequest, Dec30, CancellationToken.None);

        var entries = await db.ToolContextEntries.AsNoTracking().Where(x => x.ConversationId == conversation.Id).ToListAsync();
        Assert.DoesNotContain(entries, e => e.DataJson.Contains("projeto Farol"));
        Assert.DoesNotContain(entries, e => e.EntryType == "memory_reference" && e.Key == claim.Id.ToString());
    }, null);

    // Revision keeps the participant's relation on the old version and the evidence on the new one.
    [NodePostgresTests.PostgresFact]
    public Task RevisionCarriesEvidenceAndForgetsRelationsOnlyTheOldVersionSupported() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var farol = await AddEntityAsync(db, "Projeto Farol");
        var conversation = new Conversation("Teste de evidência");
        db.Conversations.Add(conversation);
        var message = new ChatMessage(conversation.Id, "user", "Marina trabalhou no projeto Farol em janeiro");
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync();
        var claim = new MemoryRecord(FirstText, Jan1, null, Dec1, Stated("em janeiro"));
        await store.CreateClaimAsync(claim, [Participant(claim.Id, marina.Id, MemoryParticipantLink.Resolved, "Marina", Dec1)], Dec1, CancellationToken.None);
        db.MemoryEvidences.Add(new MemoryEvidence(claim.Id, MemorySourceKind.UserStatement, conversation.Id, message.Id, Dec1, Dec1));
        var relation = new MemoryRelation(marina.Id, "WORKED_ON", farol.Id, null, null, Dec1);
        db.MemoryRelations.Add(relation);
        db.MemoryRelationEvidences.Add(new MemoryRelationEvidence(relation.Id, claim.Id, Dec1));
        await db.SaveChangesAsync();

        var revised = await store.ReviseAsync(claim.Id, MemorySupersessionKind.Correction, CorrectedText, Jan1, Feb1, Dec20, CancellationToken.None);

        Assert.Equal(MemoryStatus.Forgotten, (await db.MemoryRelations.AsNoTracking().SingleAsync(r => r.Id == relation.Id)).Status);
        var evidence = await db.MemoryEvidences.AsNoTracking().Where(e => e.MemoryId == revised.Id).ToListAsync();
        Assert.Equal(message.Id, Assert.Single(evidence).SourceMessageId);
    }, null);

    // A revision of a version without provenance keeps the provenance unknown.
    [NodePostgresTests.PostgresFact]
    public Task RevisionKeepsUnknownProvenanceUnknown() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var claim = new MemoryRecord(FirstText, Jan1, null, Dec1);
        await store.CreateClaimAsync(claim, [Participant(claim.Id, marina.Id, MemoryParticipantLink.Resolved, "Marina", Dec1)], Dec1, CancellationToken.None);

        var revised = await store.ReviseAsync(claim.Id, MemorySupersessionKind.Correction, CorrectedText, Jan1, Feb1, Dec20, CancellationToken.None);

        Assert.Null(revised.Mode);
        Assert.Null(revised.Certainty);
        Assert.Null(revised.Basis);
    }, null);

    // A revision can name a different person and different attributes, as in "it was not her, it was him".
    [NodePostgresTests.PostgresFact]
    public Task RevisionCanReplaceParticipantsAndAttributes() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var tomas = await AddEntityAsync(db, "Tomás");
        var (_, corrected) = await CreateStoryAsync(store, db, marina);
        var attributes = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Tentative, MemoryBasis.Reported, tomas.Id, "Tomás contou", null, "em janeiro", MemoryTimePrecision.Approximate);
        var participants = new[] { new MemoryParticipant(corrected.Id, tomas.Id, "pessoa", "Tomás", "Tomás trabalhou no projeto Farol em janeiro", null, MemoryParticipantLink.Resolved, Dec20) };

        var revised = await store.ReviseAsync(corrected.Id, MemorySupersessionKind.Correction, CorrectedText, Jan1, Feb1, Dec30, CancellationToken.None, attributes, participants);

        Assert.Equal(MemoryBasis.Reported, revised.Basis);
        Assert.Equal(tomas.Id, revised.AttributedEntityId);
        var people = await db.MemoryParticipants.AsNoTracking().Where(p => p.ClaimId == revised.Id).ToListAsync();
        Assert.Equal(new[] { tomas.Id }, people.Select(p => p.EntityId!.Value));
    }, null);

    // Restrictions of a merged pair stay on both sides after separating them.
    [NodePostgresTests.PostgresFact]
    public Task SeparatingEntitiesKeepsRestrictionsOnBothSides() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var aliasOfMarina = await AddEntityAsync(db, "Marina do Ateliê");
        var tomas = await AddEntityAsync(db, "Tomás");
        var aliasOfTomas = await AddEntityAsync(db, "Tomás do Ateliê");
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotLearn, [marina.Id], null, null, Dec1));
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotLearn, [aliasOfTomas.Id], null, null, Dec1));
        await db.SaveChangesAsync();
        await store.MergeEntitiesAsync(aliasOfMarina.Id, marina.Id, Dec1, CancellationToken.None);
        await store.MergeEntitiesAsync(aliasOfTomas.Id, tomas.Id, Dec1, CancellationToken.None);
        Assert.False(await store.MayLearnFromSourceAsync([aliasOfMarina.Id], Dec20, CancellationToken.None));
        Assert.False(await store.MayLearnFromSourceAsync([tomas.Id], Dec20, CancellationToken.None));

        // Restriction on the side that stays canonical: the separated entity keeps it.
        await store.UnmergeEntityAsync(aliasOfMarina.Id, Dec25, CancellationToken.None);
        Assert.False(await store.MayLearnFromSourceAsync([aliasOfMarina.Id], Dec30, CancellationToken.None));
        Assert.False(await store.MayLearnFromSourceAsync([marina.Id], Dec30, CancellationToken.None));

        // Restriction on the merged entity: the canonical one keeps it after separation.
        await store.UnmergeEntityAsync(aliasOfTomas.Id, Dec25, CancellationToken.None);
        Assert.False(await store.MayLearnFromSourceAsync([aliasOfTomas.Id], Dec30, CancellationToken.None));
        Assert.False(await store.MayLearnFromSourceAsync([tomas.Id], Dec30, CancellationToken.None));
    }, null);

    // A link made after the merge goes back to probable on separation; a link made before the merge stays resolved, even when a later revision copied it.
    [NodePostgresTests.PostgresFact]
    public Task LinksMadeAfterAMergeReturnToProbableOnSeparation() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var alias = await AddEntityAsync(db, "Marina do Ateliê");
        var before = new MemoryRecord("Marina do Ateliê gosta de café", null, null, Dec1, Stated());
        await store.CreateClaimAsync(before, [Participant(before.Id, alias.Id, MemoryParticipantLink.Resolved, "Marina do Ateliê", Dec1)], Dec1, CancellationToken.None);
        await store.MergeEntitiesAsync(alias.Id, marina.Id, Dec10, CancellationToken.None);
        var after = new MemoryRecord("Marina prefere reuniões curtas", null, null, Dec15, Stated());
        await store.CreateClaimAsync(after, [Participant(after.Id, marina.Id, MemoryParticipantLink.Resolved, "Marina", Dec15)], Dec15, CancellationToken.None);
        var revised = await store.ReviseAsync(before.Id, MemorySupersessionKind.Revision, "Marina do Ateliê gosta de café sem açúcar", null, null, Dec20, CancellationToken.None);

        await store.UnmergeEntityAsync(alias.Id, Dec25, CancellationToken.None);

        var links = await db.MemoryParticipants.AsNoTracking().ToListAsync();
        Assert.Equal(MemoryParticipantLink.Resolved, links.Single(p => p.ClaimId == revised.Id).Link);
        Assert.Equal(MemoryParticipantLink.Probable, links.Single(p => p.ClaimId == after.Id).Link);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task MergingAnAlreadyMergedEntityIsRefused() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await AddEntityAsync(db, "Marina");
        var alias = await AddEntityAsync(db, "Marina do Ateliê");
        var other = await AddEntityAsync(db, "Marina Costa");
        await store.MergeEntitiesAsync(alias.Id, marina.Id, Dec1, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.MergeEntitiesAsync(alias.Id, other.Id, Dec1, CancellationToken.None));
        Assert.Equal(marina.Id, (await db.MemoryEntities.AsNoTracking().SingleAsync(x => x.Id == alias.Id)).MergedIntoId);
    }, null);

    // The hand-written or generated snapshot must match the model, or the next migration would carry a diff.
    [Fact]
    public void SnapshotMatchesTheModel()
    {
        using var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseNpgsql("Host=unused;Database=unused").Options);
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel mutable) snapshot = mutable.FinalizeModel();
        snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshot.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
        Assert.Empty(differences);
    }
}
