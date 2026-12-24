// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Xunit;

namespace Aegis.Application.Tests;

// Verifier stories from domains absent in the retrieval tests. Invented names; claims seeded through the store.
public sealed class MemoryClaimVerificationTests
{
    private static readonly DateTimeOffset Dec1 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec5 = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec10 = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec20 = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec28 = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Jan1 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Mar1 = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static MemoryClaimAttributes Stated() =>
        new(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);

    private static async Task<MemoryEntity> EntityAsync(AegisDbContext db, string name, string type = "pessoa")
    {
        var entity = new MemoryEntity(name, type, Dec1);
        db.MemoryEntities.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private static async Task<MemoryRecord> ClaimAsync(MemoryClaimStore store, string text, MemoryEntity[] who,
        MemoryClaimAttributes? attributes = null, DateTimeOffset? from = null, DateTimeOffset? until = null)
    {
        var claim = new MemoryRecord(text, from, until, Dec1, attributes ?? Stated());
        await store.CreateClaimAsync(claim, who.Select(p => new MemoryParticipant(claim.Id, p.Id, p.EntityType ?? "pessoa", p.CanonicalName,
            null, null, MemoryParticipantLink.Resolved, Dec1)).ToArray(), Dec1, CancellationToken.None);
        return claim;
    }

    private static MemoryClaimRetriever Retriever(AegisDbContext db) =>
        new(new MemoryStore(db), new MemoryClaimRetrieverOptions(), TimeProvider.System);

    private static MemoryClaimQuery Query(string text, string[]? recent = null, DateTimeOffset? validAt = null,
        DateTimeOffset? knownAt = null, string? about = null) =>
        new([text], recent ?? [], about, validAt ?? Dec20, knownAt, 10, 4000);

    // Story 1: beekeeping. The owner's name in the text does not open the owner's claims; qualification stays in the line.
    [NodePostgresTests.PostgresFact]
    public Task BeekeepingOwnerMentionStaysClosedAndQualificationTravels() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var owner = await EntityAsync(db, "Ofélia");
        await store.MarkOwnerAsync(owner.Id, Dec1, CancellationToken.None);
        var tadeu = await EntityAsync(db, "Tadeu");
        var reported = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Tentative, MemoryBasis.Reported, null, "Nara", null, null, MemoryTimePrecision.Unknown);
        var plan = new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Approximate);
        var hives = await ClaimAsync(store, "Tadeu cuida de colmeias no sítio", [tadeu], reported);
        var future = await ClaimAsync(store, "Tadeu vai instalar uma caixa nova", [tadeu], plan, from: Dec28);
        var ownerClaim = await ClaimAsync(store, "A apicultora prefere mel escuro", [owner]);
        var retriever = Retriever(db);

        var result = await retriever.SearchAsync(Query("Ofélia e o Tadeu"), CancellationToken.None);

        Assert.Equal(new HashSet<Guid> { hives.Id, future.Id }, result.Items.Select(x => x.Id).ToHashSet());
        Assert.DoesNotContain(result.Items, x => x.Id == ownerClaim.Id);
        Assert.Contains(result.Items, x => x.Line.Contains("relatado por Nara") && x.Line.Contains("incerto"));
        Assert.Contains(result.Items, x => x.Line.Contains("planejado") && x.Line.Contains("previsto a partir de dezembro de 2026"));

        // The explicit target is the only way in.
        var mine = await retriever.SearchAsync(Query("zzz", about: "owner"), CancellationToken.None);
        Assert.Equal(new[] { ownerClaim.Id }, mine.Items.Select(x => x.Id));

        // Focus from the recent turns when the current text names nobody.
        var recent = await retriever.SearchAsync(Query("e ele cuida de quê?", recent: ["falávamos do Tadeu"]), CancellationToken.None);
        Assert.Equal(new HashSet<Guid> { hives.Id, future.Id }, recent.Items.Select(x => x.Id).ToHashSet());
    }, null);

    // Story 2: woodworking. Both clocks, plus an erased version that must not return on any read.
    [NodePostgresTests.PostgresFact]
    public Task WoodworkBothClocksAndErasure() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var iara = await EntityAsync(db, "Iara");
        var old = await ClaimAsync(store, "Iara usa bancada de pinho", [iara], from: Jan1, until: Mar1);
        var secret = await ClaimAsync(store, "Iara esconde a chave da oficina", [iara]);
        var bench = await store.ReviseAsync(old.Id, MemorySupersessionKind.Revision, "Iara usa bancada de cedro", Mar1, null, Dec10, CancellationToken.None);
        await store.EraseLineageAsync(secret.Id, MemoryForgetReason.OwnerRequest, Dec20, CancellationToken.None);
        var rental = await ClaimAsync(store, "Iara alugou uma serra de mesa", [iara], from: Jan1, until: Mar1);
        var retriever = Retriever(db);

        // Past its end, the rental is not current; read as of January it is.
        var january = await retriever.SearchAsync(Query("Iara", validAt: Jan1.AddDays(10), knownAt: Dec5), CancellationToken.None);
        Assert.Equal(new[] { old.Id, rental.Id }.OrderBy(x => x), january.Items.Select(x => x.Id).OrderBy(x => x));
        var later = await retriever.SearchAsync(Query("Iara", validAt: Jan1.AddDays(10), knownAt: Dec20), CancellationToken.None);
        Assert.Equal(new[] { rental.Id }, later.Items.Select(x => x.Id));
        var afterRevision = await retriever.SearchAsync(Query("Iara", validAt: Mar1.AddDays(5), knownAt: Dec20), CancellationToken.None);
        Assert.Equal(new[] { bench.Id }, afterRevision.Items.Select(x => x.Id));

        var now = await retriever.SearchAsync(Query("Iara"), CancellationToken.None);
        Assert.Equal(new[] { bench.Id }, now.Items.Select(x => x.Id));

        // Valid in February, known on Dec 5: the pine bench and the rental; the erased text never appears.
        var feb = await retriever.SearchAsync(Query("Iara", validAt: Jan1.AddDays(40), knownAt: Dec5), CancellationToken.None);
        Assert.Equal(new[] { old.Id, rental.Id }.OrderBy(x => x), feb.Items.Select(x => x.Id).OrderBy(x => x));
        // Valid in February with what is known now: nothing (cedar starts in March), and not "failed".
        var cur = await retriever.SearchAsync(Query("Iara", validAt: Jan1.AddDays(40)), CancellationToken.None);
        Assert.DoesNotContain(cur.Items, x => x.Id == secret.Id);
        Assert.NotEqual("failed", cur.Status);
        foreach (var r in new[] { now, feb, cur })
            Assert.DoesNotContain(r.Items, x => x.Line.Contains("chave"));
    }, null);

    // Story 3: sailing. Homonyms through the tool, and a failed read that is not reported as empty.
    [NodePostgresTests.PostgresFact]
    public Task SailingHomonymsThroughTheToolAndFailedIsNotNotFound() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var person = await EntityAsync(db, "Beto");
        var boat = await EntityAsync(db, "Beto", "barco");
        await ClaimAsync(store, "Beto navega aos domingos", [person]);
        await ClaimAsync(store, "Beto precisa de pintura no casco", [boat]);
        using var metrics = new AegisMetrics();
        var tool = new MemorySearchTool(new MemoryService(new MemoryStore(db), TimeProvider.System, metrics), Retriever(db),
            new MemoryAutomaticOptions { ClaimsEnabled = true });
        // Results are observed in the conversation, so it must exist.
        var conversation = new Conversation();
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var context = new ToolExecutionContext(conversation.Id, Guid.NewGuid(), "O que sabe do Beto?");

        var result = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { query = "Beto", about = "Beto" }), context);

        using var json = JsonDocument.Parse(result.Content);
        Assert.Equal("conflict", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, json.RootElement.GetProperty("memories").GetArrayLength());
        Assert.Contains("barco", json.RootElement.GetProperty("homonyms")[0].GetString());

        var broken = create();
        await broken.DisposeAsync();
        var failed = await Retriever(broken).SearchAsync(Query("Beto"), CancellationToken.None);
        Assert.Equal("failed", failed.Status);
    }, null);
}
