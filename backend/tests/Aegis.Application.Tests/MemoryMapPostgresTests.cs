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

    public sealed class PostgresTheoryAttribute : TheoryAttribute
    {
        public PostgresTheoryAttribute()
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

    // The full read is not capped, dates a claim by its earliest evidence, and the search finds claims by text.
    [PostgresFact]
    public async Task Full_source_is_uncapped_and_carries_the_first_day_each_claim_was_told()
    {
        var schema = "memory_map_" + Guid.NewGuid().ToString("N");
        await using var db = CreateDb(schema);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        try
        {
            await db.Database.MigrateAsync();
            var dora = new MemoryEntity("Dora Vieira", "person", Now);
            db.MemoryEntities.Add(dora);
            var claims = Enumerable.Range(0, MemoryMapService.MaxFacts + 20).Select(i => new MemoryRecord($"Dora fez o passeio {i}.", null, null, Now.AddMinutes(-i))).ToArray();
            db.MemoryRecords.AddRange(claims);
            db.MemoryParticipants.AddRange(claims.Select(c => new MemoryParticipant(c.Id, dora.Id, "pessoa", null, null, null, MemoryParticipantLink.Resolved, Now)));
            // Two evidences of the first claim, two years apart: the first day told is the older one, not the import day.
            db.MemoryEvidences.AddRange(
                new MemoryEvidence(claims[0].Id, MemorySourceKind.UserStatement, null, null, Now.AddDays(-700), Now),
                new MemoryEvidence(claims[0].Id, MemorySourceKind.UserStatement, null, null, Now.AddDays(-10), Now));
            await db.SaveChangesAsync();
            var store = new MemoryStore(db);

            var capped = await store.LoadMapSourceAsync(default);
            var full = await store.LoadFullMapSourceAsync(default);

            Assert.Equal(MemoryMapService.MaxFacts + 1, capped.Memories.Count);
            Assert.Equal(MemoryMapService.MaxFacts + 20, full.Memories.Count);
            Assert.Equal(MemoryMapService.MaxFacts + 20, full.Participants.Count);
            Assert.Equal(Now.AddDays(-700), full.FirstTold![claims[0].Id]);
            Assert.False(full.FirstTold.ContainsKey(claims[1].Id));
            var map = MemoryMapService.Build(full, Now);
            Assert.Equal(MemoryMapService.MaxFacts + 20, map.TotalFacts);
            Assert.Equal(Now.AddDays(-700), map.Nodes.Single(n => n.Id == dora.Id).Facts.Single(f => f.Id == claims[0].Id).FirstToldAt);

            var found = await store.SearchMapAsync("PASSEIO 7", 10, default);
            Assert.NotEmpty(found.Memories);
            Assert.All(found.Memories, m => Assert.Contains("passeio 7", m.Content.ToLowerInvariant()));
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP SCHEMA \"" + schema + "\" CASCADE"); }
    }

    // Synthetic set 18 on the real store: PostgreSQL read, groups and response, JSON size and allocation. Printed, not timed in the assertions.
    [PostgresTheory]
    [InlineData(1_000, 300)]
    [InlineData(10_000, 3_000)]
    [InlineData(30_000, 3_000)]
    public async Task Scale_of_load_groups_and_response_is_measured_on_postgres(int claimCount, int entityCount)
    {
        var schema = "memory_map_" + Guid.NewGuid().ToString("N");
        var queries = new List<string>();
        await using var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE") + ";Search Path=" + schema,
                options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema))
            .LogTo(message => { lock (queries) queries.Add(message); }, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]).Options);
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        try
        {
            await db.Database.MigrateAsync();
            var random = new Random(23);
            var owner = new MemoryEntity("Dono Escala", "person", Now); owner.MarkOwner(Now);
            var people = Enumerable.Range(0, entityCount).Select(i => new MemoryEntity($"Entidade {i:D4}", i % 3 == 0 ? "person" : "thing", Now.AddDays(-40))).ToList();
            db.MemoryEntities.Add(owner); db.MemoryEntities.AddRange(people);
            for (var i = 0; i < claimCount; i++)
            {
                var told = Now.AddMinutes(-i * 7);
                var memory = new MemoryRecord($"Registro sintético {i} sobre a entidade.", null, null, told);
                db.MemoryRecords.Add(memory);
                db.MemoryEvidences.Add(new MemoryEvidence(memory.Id, MemorySourceKind.UserStatement, null, null, told, Now));
                db.MemoryParticipants.Add(new MemoryParticipant(memory.Id, owner.Id, "dono", null, null, null, MemoryParticipantLink.Resolved, Now));
                db.MemoryParticipants.Add(new MemoryParticipant(memory.Id, people[random.Next(people.Count)].Id, "tema", null, null, null, MemoryParticipantLink.Resolved, Now));
                if (i % 2 == 0)
                    db.MemoryParticipants.Add(new MemoryParticipant(memory.Id, people[random.Next(people.Count)].Id, "outro", null, null, null, MemoryParticipantLink.Resolved, Now));
                if (i % 2000 == 1999) await db.SaveChangesAsync();
            }
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            for (var round = 1; round <= 2; round++)
            {
                lock (queries) queries.Clear();
                var allocated = GC.GetTotalAllocatedBytes(true);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var source = await new MemoryStore(db).LoadFullMapSourceAsync(default);
                var load = sw.ElapsedMilliseconds; sw.Restart();
                var map = MemoryMapService.Build(source, Now);
                var build = sw.ElapsedMilliseconds; sw.Restart();
                var json = JsonSerializer.SerializeToUtf8Bytes(map, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var serialize = sw.ElapsedMilliseconds;
                using var gzipped = new MemoryStream();
                using (var zip = new System.IO.Compression.GZipStream(gzipped, System.IO.Compression.CompressionLevel.Fastest, true)) zip.Write(json);
                ScaleReport.Line($"[MEMGROUPS-SCALE] postgres round={round} claims={claimCount} entities={entityCount} loadMs={load} buildMs={build} serializeMs={serialize} " +
                    $"totalMs={load + build + serialize} nodes={map.Nodes.Count} links={map.Links.Count} groups={map.Groups.Count} truncated={map.Truncated} " +
                    $"jsonBytes={json.Length} gzipBytes={gzipped.Length} allocatedMB={(GC.GetTotalAllocatedBytes(true) - allocated) / 1_048_576}");
                // One line per query of the load: its time and the table it reads first.
                lock (queries)
                    ScaleReport.Line("[MEMGROUPS-SCALE] load queries " + string.Join(" | ", queries.Where(q => q.Contains("SELECT", StringComparison.Ordinal)).Select(q =>
                        System.Text.RegularExpressions.Regex.Match(q, @"\((\d+)ms\)").Groups[1].Value + "ms " + System.Text.RegularExpressions.Regex.Match(q, @"FROM ""?(\w+)""?").Groups[1].Value)));
                Assert.Equal(claimCount, map.TotalFacts);
                Assert.InRange(map.Nodes.Count, entityCount * 9 / 10, entityCount + 1);
            }
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP SCHEMA \"" + schema + "\" CASCADE"); }
    }
}
