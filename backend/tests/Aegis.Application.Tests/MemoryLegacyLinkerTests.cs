// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Invented stories only. Legacy records are written directly, as the old extractor wrote them, on a disposable database.
public sealed class MemoryLegacyLinkerTests
{
    private static readonly DateTimeOffset Dec1 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec20 = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private static async Task<MemoryEntity> EntityAsync(AegisDbContext db, string name, string type = "pessoa")
    {
        var entity = new MemoryEntity(name, type, Dec1);
        db.MemoryEntities.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private static async Task<MemoryRecord> LegacyAsync(AegisDbContext db, string text)
    {
        var record = new MemoryRecord(text, null, null, Dec1);
        db.MemoryRecords.Add(record);
        await db.SaveChangesAsync();
        return record;
    }

    private static MemoryLegacyLinker Linker(AegisDbContext db) => new(db, TimeProvider.System);

    private static MemoryClaimQuery Query(string text) => new([text], [], null, Dec20, null, 10, 4000);

    [NodePostgresTests.PostgresFact]
    public Task LegacyRecordGainsItsEntityAndStaysBasisless() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var lia = await EntityAsync(db, "Lia Ferreira");
        var record = await LegacyAsync(db, "Lia Ferreira mora em Goiânia");

        await Linker(db).RunAsync("", 50, CancellationToken.None);

        var participant = await db.MemoryParticipants.SingleAsync(p => p.ClaimId == record.Id);
        Assert.Equal(lia.Id, participant.EntityId);
        Assert.Equal(MemoryParticipantLink.Probable, participant.Link);
        var stored = await db.MemoryRecords.SingleAsync(r => r.Id == record.Id);
        Assert.Null(stored.Basis);
        Assert.Equal("Lia Ferreira mora em Goiânia", stored.Content);

        var retriever = new MemoryClaimRetriever(new MemoryStore(db), new MemoryClaimRetrieverOptions(), TimeProvider.System);
        var byEntity = await retriever.SearchAsync(Query("Lia Ferreira"), CancellationToken.None);
        Assert.Equal("found", byEntity.Status);
        Assert.Contains(byEntity.Items, x => x.Id == record.Id);
        var byText = await retriever.SearchAsync(Query("Lia Ferreira mora"), CancellationToken.None);
        Assert.Contains(byText.Items, x => x.Id == record.Id);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task RelationEvidenceLinksBothEntitiesWithoutNameInText() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var a = await EntityAsync(db, "Marta Quintela");
        var b = await EntityAsync(db, "Horto Verde", "lugar");
        var record = await LegacyAsync(db, "ela cuida do jardim");
        var relation = new MemoryRelation(a.Id, "trabalha_em", b.Id, null, null, Dec1);
        db.MemoryRelations.Add(relation);
        await db.SaveChangesAsync();
        db.MemoryRelationEvidences.Add(new MemoryRelationEvidence(relation.Id, record.Id, Dec1));
        await db.SaveChangesAsync();

        await Linker(db).RunAsync("", 50, CancellationToken.None);

        var ids = (await db.MemoryParticipants.Where(p => p.ClaimId == record.Id).Select(p => p.EntityId).ToArrayAsync()).OrderBy(x => x).ToArray();
        Assert.Equal(new Guid?[] { a.Id, b.Id }.OrderBy(x => x).ToArray(), ids);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task OnlyActiveBasislessRecordsAndWholeWordsAreLinked() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        await EntityAsync(db, "Lia Ferreira");
        await EntityAsync(db, "Nando");
        var forgotten = await LegacyAsync(db, "Lia Ferreira gosta de chá");
        forgotten.Forget(Dec20);
        var withBasis = new MemoryRecord("Lia Ferreira viajou", null, null, Dec1, new MemoryClaimAttributes(
            MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        db.MemoryRecords.Add(withBasis);
        var partial = await LegacyAsync(db, "Fernando chegou tarde");
        await db.SaveChangesAsync();

        await Linker(db).RunAsync("", 50, CancellationToken.None);

        Assert.Empty(await db.MemoryParticipants.ToArrayAsync());
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task SharedNameBecomesPendingAndNeverResolved() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        await EntityAsync(db, "Tiago", "pessoa");
        await EntityAsync(db, "Tiago", "animal");
        var record = await LegacyAsync(db, "Tiago dorme cedo");

        await Linker(db).RunAsync("", 50, CancellationToken.None);

        var participant = Assert.Single(await db.MemoryParticipants.Where(p => p.ClaimId == record.Id).ToArrayAsync());
        Assert.Equal(MemoryParticipantLink.Pending, participant.Link);
        Assert.Null(participant.EntityId);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task RecordWithResolvedParticipantIsNeverGuessedAt() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        await EntityAsync(db, "Lia Ferreira");
        var marta = await EntityAsync(db, "Marta Quintela");
        var record = await LegacyAsync(db, "Lia Ferreira mora em Goiânia");
        db.MemoryParticipants.Add(new MemoryParticipant(record.Id, marta.Id, "sujeito", null, null, null, MemoryParticipantLink.Resolved, Dec1));
        await db.SaveChangesAsync();

        await Linker(db).RunAsync("", 50, CancellationToken.None);

        var participant = Assert.Single(await db.MemoryParticipants.Where(p => p.ClaimId == record.Id).ToArrayAsync());
        Assert.Equal(marta.Id, participant.EntityId);
        Assert.Equal(MemoryParticipantLink.Resolved, participant.Link);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task RerunAddsNothingAndOwnerIsMarkedOnce()=> NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var lia = await EntityAsync(db, "Lia Ferreira");
        var record = await LegacyAsync(db, "Lia Ferreira gosta de chá");

        var first = await Linker(db).RunAsync("Lia Ferreira", 1, CancellationToken.None);
        var second = await Linker(db).RunAsync("Lia Ferreira", 1, CancellationToken.None);

        Assert.Equal(1, first.Participants);
        Assert.Equal(1, first.Owners);
        Assert.Equal(0, second.Participants);
        Assert.Equal(0, second.Owners);
        Assert.Equal(1, await db.MemoryParticipants.CountAsync(p => p.ClaimId == record.Id));
        Assert.True((await db.MemoryEntities.SingleAsync(e => e.Id == lia.Id)).IsOwner);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task FlagOffOnCorrectForgetOffKeepsCorrectionAndForgetting() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        await EntityAsync(db, "Lia Ferreira");
        var corrected = await LegacyAsync(db, "Lia Ferreira trabalha em casa");
        var forgotten = await LegacyAsync(db, "Lia Ferreira gosta de chá");
        var legacy = new MemoryStore(db);
        Assert.Contains(await legacy.SearchAsync("Lia Ferreira", 10, Dec20, CancellationToken.None), x => x.Id == forgotten.Id);

        // Flag on: the linker runs, then the owner corrects one memory and forgets the other.
        await Linker(db).RunAsync("Lia Ferreira", 50, CancellationToken.None);
        var store = new MemoryClaimStore(db);
        var revision = await store.ReviseAsync(corrected.Id, MemorySupersessionKind.Correction,
            "Lia Ferreira trabalha no escritório", null, null, Dec20, CancellationToken.None);
        await store.EraseLineageAsync(forgotten.Id, MemoryForgetReason.OwnerRequest, Dec20, CancellationToken.None);
        var forgottenLinks = await db.MemoryParticipants.CountAsync(p => p.ClaimId == forgotten.Id);
        await Linker(db).RunAsync("Lia Ferreira", 50, CancellationToken.None);
        Assert.Equal(forgottenLinks, await db.MemoryParticipants.CountAsync(p => p.ClaimId == forgotten.Id));

        // Flag off again: the old reader sees the same rows.
        var after = await new MemoryStore(db).SearchAsync("Lia Ferreira", 10, Dec20, CancellationToken.None);
        Assert.DoesNotContain(after, x => x.Id == forgotten.Id);
        Assert.DoesNotContain(after, x => x.Content.Contains("em casa"));
        Assert.Contains(after, x => x.Id == revision.Id && x.Content == "Lia Ferreira trabalha no escritório");
        Assert.Equal(MemoryStatus.Forgotten, (await db.MemoryRecords.SingleAsync(r => r.Id == forgotten.Id)).Status);
    }, null);
}
