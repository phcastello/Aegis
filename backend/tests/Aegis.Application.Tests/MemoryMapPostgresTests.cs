// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;
// Runs the real MemoryStore queries against a disposable PostgreSQL schema.
public sealed class MemoryMapPostgresTests
{
    public sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE")))
                Skip = "Set AEGIS_MEMORY_TEST_DATABASE to a disposable PostgreSQL database.";
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static AegisDbContext CreateDb(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE") + ";Search Path=" + schema,
            options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    [PostgresFact]
    public async Task Store_map_source_leaks_nothing_inactive_and_builds_the_graph()
    {
        var schema = "memory_map_" + Guid.NewGuid().ToString("N");
        await using var db = CreateDb(schema);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        try
        {
            await db.Database.MigrateAsync();
            var ana = new MemoryEntity("Ana Souza", "person", Now);
            var clinic = new MemoryEntity("Clínica Central", "place", Now);
            var retired = new MemoryEntity("Nome Aposentado", "person", Now);
            retired.Retire(Now);
            db.MemoryEntities.AddRange(ana, clinic, retired);
            var keep = new MemoryRecord("Ana trabalha na Clínica Central.", null, null, Now);
            var forgotten = new MemoryRecord("SEGREDO_ESQUECIDO liga para a Ana.", null, null, Now);
            forgotten.Forget(Now);
            var superseded = new MemoryRecord("SEGREDO_SUBSTITUIDO sobre a Ana.", null, null, Now);
            superseded.Supersede(keep.Id, Now);
            db.MemoryRecords.AddRange(keep, forgotten, superseded);
            var works = new MemoryRelation(ana.Id, "WORKS_AT", clinic.Id, null, null, Now);
            var stale = new MemoryRelation(ana.Id, "VISITS", clinic.Id, null, null, Now);
            var gone = new MemoryRelation(retired.Id, "KNOWS", clinic.Id, null, null, Now);
            db.MemoryRelations.AddRange(works, stale, gone);
            db.MemoryRelationEvidences.AddRange(
                new MemoryRelationEvidence(works.Id, keep.Id, Now),
                new MemoryRelationEvidence(stale.Id, forgotten.Id, Now),
                new MemoryRelationEvidence(gone.Id, keep.Id, Now));
            await db.SaveChangesAsync();

            var source = await new MemoryStore(db).LoadMapSourceAsync(default);
            var map = MemoryMapService.Build(source, Now);
            var json = JsonSerializer.Serialize(map);

            Assert.DoesNotContain("SEGREDO", json);
            Assert.DoesNotContain("Nome Aposentado", json);
            var link = Assert.Single(map.Links);
            Assert.Equal(works.Id, link.Id);
            Assert.Equal("WORKS_AT", link.Label);
            Assert.Equal(new[] { keep.Id }, link.Facts);
            Assert.Equal(2, map.Nodes.Count);
            Assert.Empty(map.Unlinked);
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP SCHEMA \"" + schema + "\" CASCADE"); }
    }

    [PostgresFact]
    public async Task Store_loads_participants_of_active_claims_and_the_map_links_their_pair()
    {
        var schema = "memory_map_" + Guid.NewGuid().ToString("N");
        await using var db = CreateDb(schema);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        try
        {
            await db.Database.MigrateAsync();
            var dora = new MemoryEntity("Dora Vieira", "person", Now);
            var felipe = new MemoryEntity("Felipe Nunes", "person", Now);
            var ghost = new MemoryEntity("Nome Retirado", "person", Now);
            ghost.Retire(Now);
            db.MemoryEntities.AddRange(dora, felipe, ghost);
            var claim = new MemoryRecord("Dora e Felipe Nunes combinaram a viagem.", null, null, Now);
            var forgotten = new MemoryRecord("Dora falou com Felipe Nunes.", null, null, Now);
            forgotten.Forget(Now);
            db.MemoryRecords.AddRange(claim, forgotten);
            db.MemoryParticipants.AddRange(
                new MemoryParticipant(claim.Id, dora.Id, "viajante", null, null, null, MemoryParticipantLink.Resolved, Now),
                new MemoryParticipant(claim.Id, felipe.Id, "viajante", null, null, null, MemoryParticipantLink.Resolved, Now),
                new MemoryParticipant(claim.Id, ghost.Id, "viajante", null, null, null, MemoryParticipantLink.Resolved, Now),
                new MemoryParticipant(forgotten.Id, dora.Id, "viajante", null, null, null, MemoryParticipantLink.Resolved, Now));
            await db.SaveChangesAsync();
            var source = await new MemoryStore(db).LoadMapSourceAsync(default);
            var map = MemoryMapService.Build(source, Now);
            var json = JsonSerializer.Serialize(map);
            Assert.DoesNotContain("falou com", json);
            Assert.DoesNotContain("Nome Retirado", json);
            var link = Assert.Single(map.Links);
            Assert.Equal("viajante", link.Label);
            Assert.Equal(new[] { claim.Id }, link.Facts);
            Assert.Equal(2, map.Nodes.Count);
            Assert.Empty(map.Unlinked);
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP SCHEMA \"" + schema + "\" CASCADE"); }
    }
}
