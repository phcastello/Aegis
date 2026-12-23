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

// Invented stories only. Qualification, homonyms and name matching as the model reads them.
public sealed class MemoryClaimQualificationTests
{
    private static readonly DateTimeOffset Dec1 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec20 = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private static MemoryClaimAttributes Attributes(MemoryBasis basis = MemoryBasis.Stated, string? attributedText = null,
        string? timeText = null, MemoryTimePrecision precision = MemoryTimePrecision.Unknown) =>
        new(MemoryMode.Actual, MemoryCertainty.Firm, basis, null, attributedText, null, timeText, precision);

    private static async Task<MemoryEntity> PersonAsync(AegisDbContext db, string name)
    {
        var entity = new MemoryEntity(name, "pessoa", Dec1);
        db.MemoryEntities.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private static async Task<MemoryRecord> ClaimAsync(MemoryClaimStore store, string text, MemoryEntity person,
        MemoryClaimAttributes attributes, DateTimeOffset? from = null)
    {
        var claim = new MemoryRecord(text, from, null, Dec1, attributes);
        await store.CreateClaimAsync(claim, [new MemoryParticipant(claim.Id, person.Id, "pessoa", person.CanonicalName, null, null,
            MemoryParticipantLink.Resolved, Dec1)], Dec1, CancellationToken.None);
        return claim;
    }

    private static MemoryClaimRetriever Retriever(AegisDbContext db) =>
        new(new MemoryStore(db), new MemoryClaimRetrieverOptions(), TimeProvider.System);

    private static MemoryClaimQuery Query(string text) => new([text], [], null, Dec20, null, 10, 4000);

    [NodePostgresTests.PostgresFact]
    public Task AReportWithoutAKnownReporterStillSaysItIsAReportAndKeepsTheChain() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var dora = await PersonAsync(db, "Dora");
        var claim = await ClaimAsync(store, "Dora vai mudar de cidade", dora,
            Attributes(MemoryBasis.Reported, attributedText: "Iris, que ouviu do Tome"));

        var result = await Retriever(db).SearchAsync(Query("Dora"), CancellationToken.None);

        var line = Assert.Single(result.Items, x => x.Id == claim.Id).Line;
        Assert.Contains("relatado por Iris, que ouviu do Tome", line);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task AnApproximateTimeIsShownAsApproximateNotAsAnExactDate() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var dora = await PersonAsync(db, "Dora");
        var claim = await ClaimAsync(store, "Dora começa o curso", dora,
            Attributes(timeText: "no fim do ano", precision: MemoryTimePrecision.Approximate), Dec1);

        var result = await Retriever(db).SearchAsync(Query("Dora"), CancellationToken.None);

        var line = Assert.Single(result.Items, x => x.Id == claim.Id).Line;
        Assert.Contains("data aproximada: no fim do ano", line);
        Assert.DoesNotContain("a partir de", line);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task HomonymsAreSeparatedLineByLineWithTheirOwnFact() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var first = await PersonAsync(db, "Rafa");
        var second = await PersonAsync(db, "Rafa");
        var padaria = await ClaimAsync(store, "Rafa da padaria chegou tarde", first, Attributes());
        var clube = await ClaimAsync(store, "Rafa do clube joga tênis", second, Attributes());

        var result = await Retriever(db).SearchAsync(Query("Rafa"), CancellationToken.None);

        Assert.Equal("conflict", result.Status);
        var homonym = Assert.Single(result.Homonyms);
        Assert.Contains("Rafa da padaria chegou tarde", homonym);
        Assert.Contains("Rafa do clube joga tênis", homonym);
        Assert.Contains("sobre Rafa (pessoa; por exemplo: Rafa da padaria chegou tarde): Rafa da padaria chegou tarde",
            Assert.Single(result.Items, x => x.Id == padaria.Id).Line);
        Assert.Contains("sobre Rafa (pessoa; por exemplo: Rafa do clube joga tênis): Rafa do clube joga tênis",
            Assert.Single(result.Items, x => x.Id == clube.Id).Line);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task NamesMatchWithoutAccents() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var ines = await PersonAsync(db, "Inês");
        var claim = await ClaimAsync(store, "Inês toca piano", ines, Attributes());

        var result = await Retriever(db).SearchAsync(Query("Ines"), CancellationToken.None);

        Assert.Equal("found", result.Status);
        Assert.Contains(result.Items, x => x.Id == claim.Id);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task MemorySearchRefusesALimitOutsideTheRangeWithTheClaimsFlagOn() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var tool = new MemorySearchTool(new MemoryService(new MemoryStore(db), TimeProvider.System, new AegisMetrics()),
            Retriever(db), new MemoryAutomaticOptions { ClaimsEnabled = true });
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "Dora");

        var result = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { query = "Dora", limit = 31 }), context);

        Assert.False(result.Success);
        Assert.Contains("invalid_tool_arguments", result.Content);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task ObservedContextKeepsTheQualificationOfAReport() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var dora = await PersonAsync(db, "Dora");
        var claim = await ClaimAsync(store, "Dora vai mudar de cidade", dora,
            Attributes(MemoryBasis.Reported, attributedText: "Iris, que ouviu do Tome"));
        var conversation = new Conversation();
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        using var metrics = new AegisMetrics();
        var service = new MemoryService(new MemoryStore(db), TimeProvider.System, metrics, claimStore: store);
        var context = new ToolExecutionContext(conversation.Id, Guid.NewGuid(), "Dora");

        await service.ObserveClaimsAsync(context, [claim.Id], CancellationToken.None);
        var observed = await service.GetContextAsync(context.ConversationId, CancellationToken.None);

        Assert.NotNull(observed);
        Assert.Contains("relatado por Iris, que ouviu do Tome", observed);
    }, null);
}
