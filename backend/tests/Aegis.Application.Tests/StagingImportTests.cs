// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.MemoryAdmin;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Fictional names only. PostgreSQL tests use the disposable database of MemoryPostgresTests.
public sealed class StagingImportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private const string StudyArea = "estudo-comportamento";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "staging-" + Guid.NewGuid().ToString("N"));

    private static AegisDbContext CreateDb(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(ConnectionFor(schema), options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    private static string ConnectionFor(string schema) => Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE") + ";Search Path=" + schema;

    private static async Task<(string Schema, AegisDbContext Db)> OpenSchemaAsync()
    {
        var schema = "staging_" + Guid.NewGuid().ToString("N");
        var db = CreateDb(schema);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        await db.Database.MigrateAsync();
        // The importer needs exactly one owner in the database.
        var owner = new MemoryEntity("Luís", "Person", Now);
        db.MemoryEntities.Add(owner);
        await db.SaveChangesAsync();
        owner.MarkOwner(Now);
        await db.SaveChangesAsync();
        return (schema, db);
    }

    private static async Task<Dictionary<string, int>> CountsAsync(AegisDbContext db) => new()
    {
        ["records"] = await db.MemoryRecords.CountAsync(),
        ["entities"] = await db.MemoryEntities.CountAsync(),
        ["evidence"] = await db.MemoryEvidences.CountAsync(),
        ["relations"] = await db.MemoryRelations.CountAsync(),
        ["links"] = await db.MemoryClaimLinks.CountAsync(),
    };

    // ---- Fictional batch builder ----

    private static object Claim(string id, string content, string area = "musica", string mode = "Actual", string basis = "Stated") => new
    {
        id, area, content, mode, certainty = "Firm", basis, attributed_to = (string?)null, time_text = (string?)null, precision = "Unknown",
        source_first = "s-" + id, source_last = "s-" + id, state = "open",
    };

    private static void WriteBatch(string dir, IReadOnlyList<(string Table, object Row)> rows)
    {
        Directory.CreateDirectory(dir);
        var lote = string.Join('\n', rows.Select(r => JsonSerializer.Serialize(new { table = r.Table, row = r.Row }))) + "\n";
        File.WriteAllText(Path.Combine(dir, "lote.jsonl"), lote);
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lote))).ToLowerInvariant();
        var counts = rows.GroupBy(r => r.Table).ToDictionary(g => g.Key, g => g.Count());
        File.WriteAllText(Path.Combine(dir, "manifesto.json"), JsonSerializer.Serialize(new
        {
            format = "aegis-staging-1", batch_sha256 = sha, batch_name = "fictional", table_counts = counts, study_only_area = StudyArea,
        }));
    }

    // Owner Luís (bound), Marina (declared with the given state), one source per claim, evidence and participants.
    private static List<(string Table, object Row)> BasicRows(string marinaState = "unresolved", params (string Id, string Content)[] claims)
    {
        var rows = new List<(string, object)>
        {
            ("entity", new { id = "e-owner", kind = "Person", name = "Luís", state = "bind_owner" }),
            ("entity", new { id = "e-marina", kind = "Person", name = "Marina Costa", state = marinaState }),
        };
        foreach (var (id, content) in claims)
        {
            rows.Add(("claim", Claim(id, content)));
            rows.Add(("source", new { id = "s-" + id, conversation_id = "conv-1", message_id = "m-" + id, seq = 1, source_time = 1750000000L,
                role = "user", medium = "text", media = 0, digest = "d-" + id, decision = "keep" }));
            rows.Add(("evidence", new { claim_id = id, source_id = "s-" + id }));
            rows.Add(("participant", new { claim_id = id, entity_id = "e-owner", role = "declarante" }));
        }
        return rows;
    }

    private static void WriteDecisions(string path, string json) => File.WriteAllText(path, json);

    private static async Task<JsonElement> ImportAsync(string connection, string state, string batch, string decisions, bool apply)
    {
        var writer = new StringWriter();
        var args = new List<string> { "import", batch, "--provider", "fictional", "--decisions", decisions, "--state", state };
        if (apply) args.Add("--apply");
        var code = await AdminCommands.RunAsync(args.ToArray(), connection, new FixedClock(), writer, default);
        Assert.Equal(0, code);
        return JsonDocument.Parse(writer.ToString()).RootElement.Clone();
    }

    private static int Count(JsonElement result, string key) =>
        result.GetProperty("counts").TryGetProperty(key, out var value) ? value.GetInt32() : 0;

    // ---- Tests ----

    [Fact]
    public void BatchIdsAreDeterministicAndVersioned()
    {
        var a = StagingImport.NameGuid("aegis-staging", "owner", "p", "claim", "c1");
        Assert.Equal(a, StagingImport.NameGuid("aegis-staging", "owner", "p", "claim", "c1"));
        Assert.NotEqual(a, StagingImport.NameGuid("aegis-staging", "owner", "other", "claim", "c1"));
        Assert.Equal(5, a.ToString().Split('-')[2][0] - '0');
    }

    [Fact]
    public void BatchRefusesWhenShaDoesNotMatch()
    {
        var root = NewRoot();
        try
        {
            WriteBatch(root, BasicRows("unresolved", ("c1", "Luís prefere chá.")));
            File.AppendAllText(Path.Combine(root, "lote.jsonl"), "\n");
            Assert.Throws<AdminRefusedException>(() => StagingImport.LoadBatch(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task DryRunWritesNothingThenApplyCreatesAndRerunIsAlreadyImported()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var root = NewRoot();
            try
            {
                var rows = BasicRows("unresolved", ("c1", "Luís contou que ele e Marina começaram a tocar violino juntos."));
                rows.Add(("participant", new { claim_id = "c1", entity_id = "e-marina", role = "envolvido" }));
                var batch = Path.Combine(root, "batch");
                WriteBatch(batch, rows);
                var decisions = Path.Combine(root, "decisions.json");
                WriteDecisions(decisions, "{\"entities\":{\"e-marina\":\"new\"},\"claims\":{},\"aliases\":[]}");
                var state = Path.Combine(root, "state");
                var connection = ConnectionFor(schema);

                var before = await CountsAsync(db);
                var dry = await ImportAsync(connection, state, batch, decisions, apply: false);
                Assert.Equal(1, Count(dry, "created"));
                Assert.Equal(1, Count(dry, "owner_linked"));
                await using (var check = CreateDb(schema)) Assert.Equal(before.Values, (await CountsAsync(check)).Values);

                var applied = await ImportAsync(connection, state, batch, decisions, apply: true);
                Assert.True(applied.GetProperty("committed").GetBoolean());
                Assert.Equal(1, Count(applied, "created"));
                await using (var check = CreateDb(schema))
                {
                    var claimId = StagingImport.NameGuid("aegis-staging", (await check.MemoryEntities.FirstAsync(e => e.IsOwner)).Id.ToString("N"), "fictional", "claim", "c1");
                    var record = await check.MemoryRecords.FirstAsync(r => r.Id == claimId);
                    Assert.Equal(MemoryMode.Actual, record.Mode);
                    Assert.Equal(new DateTimeOffset(2025, 6, 15, 15, 6, 40, TimeSpan.Zero), record.LastConfirmedAt);
                    Assert.Equal(2, await check.MemoryParticipants.CountAsync(p => p.ClaimId == claimId));
                    Assert.Equal(1, await check.MemoryEvidences.CountAsync(e => e.MemoryId == claimId && e.SourceKind == MemorySourceKind.UserStatement));
                }

                // The same batch again: the claim is known, so nothing is written.
                await ImportAsync(connection, state, batch, decisions, apply: false);
                var again = await ImportAsync(connection, state, batch, decisions, apply: true);
                Assert.Equal(1, Count(again, "already_imported"));
                Assert.Equal(0, Count(again, "created"));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task ApplyRefusedWhileAnEntityNeedsADecisionAndWritesNothing()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var root = NewRoot();
            try
            {
                var batch = Path.Combine(root, "batch");
                var rows = BasicRows("match_required", ("c1", "Luís prefere chá."));
                rows.Add(("participant", new { claim_id = "c1", entity_id = "e-marina", role = "envolvido" }));
                WriteBatch(batch, rows);
                var decisions = Path.Combine(root, "decisions.json");
                WriteDecisions(decisions, "{\"entities\":{},\"claims\":{},\"aliases\":[]}");
                var before = await CountsAsync(db);
                var connection = ConnectionFor(schema);
                var state = Path.Combine(root, "state");

                await ImportAsync(connection, state, batch, decisions, apply: false);
                await Assert.ThrowsAsync<AdminRefusedException>(() => AdminCommands.RunAsync(
                    ["import", batch, "--provider", "fictional", "--decisions", decisions, "--state", state, "--apply"],
                    connection, new FixedClock(), new StringWriter(), default));
                await using var check = CreateDb(schema);
                Assert.Equal(before, await CountsAsync(check));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task StudyOnlyAreaIsAlwaysHeldAndRestrictedSourcesAreHeld()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var root = NewRoot();
            try
            {
                var rows = BasicRows("unresolved", ("c1", "Luís prefere chá."));
                rows.Add(("claim", Claim("c2", "Luís pergunta sobre o chá.", area: StudyArea)));
                rows.Add(("source", new { id = "s-c2", conversation_id = "conv-1", message_id = "m-c2", seq = 2, source_time = 1750000000L,
                    role = "user", medium = "text", media = 0, digest = "d-c2", decision = "keep" }));
                rows.Add(("evidence", new { claim_id = "c2", source_id = "s-c2" }));
                rows.Add(("participant", new { claim_id = "c2", entity_id = "e-owner", role = "declarante" }));
                var batch = Path.Combine(root, "batch");
                WriteBatch(batch, rows);
                var decisions = Path.Combine(root, "decisions.json");
                WriteDecisions(decisions, "{\"entities\":{},\"claims\":{},\"aliases\":[]}");

                var dry = await ImportAsync(ConnectionFor(schema), Path.Combine(root, "state"), batch, decisions, apply: false);
                Assert.Equal(1, Count(dry, "created"));
                Assert.Equal(1, Count(dry, "held:behaviour_observation"));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task DoNotLearnRestrictionRefusesTheClaimAndDecisionDoesNotOverrideIt()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var marina = new MemoryEntity("Marina Costa", "Person", Now);
            db.MemoryEntities.Add(marina);
            await db.SaveChangesAsync();
            db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotLearn, [marina.Id], null, null, Now));
            await db.SaveChangesAsync();
            var root = NewRoot();
            try
            {
                var batch = Path.Combine(root, "batch");
                var rows = BasicRows("unresolved", ("c1", "Luís contou que ele e Marina começaram a tocar violino juntos."));
                rows.Add(("participant", new { claim_id = "c1", entity_id = "e-marina", role = "envolvido" }));
                WriteBatch(batch, rows);
                var decisions = Path.Combine(root, "decisions.json");
                WriteDecisions(decisions, $"{{\"entities\":{{\"e-marina\":\"{marina.Id}\"}},\"claims\":{{}},\"aliases\":[]}}");
                var dry = await ImportAsync(ConnectionFor(schema), Path.Combine(root, "state"), batch, decisions, apply: false);
                Assert.Equal(1, Count(dry, "refused:restricted"));
                Assert.Equal(0, Count(dry, "created"));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RefinesLinkBetweenTwoImportedClaimsIsWrittenAndRepeatedRunDoesNotDuplicateIt()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var root = NewRoot();
            try
            {
                var rows = BasicRows("unresolved", ("c1", "Luís prefere chá verde."), ("c2", "Luís prefere chá preto."));
                rows.Add(("link", new { newer = "c2", effect = "Refines", older = "c1" }));
                var batch = Path.Combine(root, "batch");
                WriteBatch(batch, rows);
                var decisions = Path.Combine(root, "decisions.json");
                WriteDecisions(decisions, "{\"entities\":{},\"claims\":{},\"aliases\":[]}");
                var state = Path.Combine(root, "state");
                var connection = ConnectionFor(schema);

                await ImportAsync(connection, state, batch, decisions, apply: false);
                var applied = await ImportAsync(connection, state, batch, decisions, apply: true);
                Assert.Equal(2, Count(applied, "created"));
                Assert.Equal(1, Count(applied, "effects"));
                await using (var check = CreateDb(schema)) Assert.Equal(1, await check.MemoryClaimLinks.CountAsync());

                await ImportAsync(connection, state, batch, decisions, apply: false);
                var repeated = await ImportAsync(connection, state, batch, decisions, apply: true);
                Assert.Equal(2, Count(repeated, "already_imported"));
                Assert.Equal(0, Count(repeated, "effects"));
                await using (var check = CreateDb(schema)) Assert.Equal(1, await check.MemoryClaimLinks.CountAsync());
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task TwoHundredFiftyClaimsOverThreeBlocksDryRunMatchesRealRun()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var root = NewRoot();
            try
            {
                var claims = Enumerable.Range(1, 250).Select(i => ("c" + i, $"Luís prefere a opção número {i}.")).ToArray();
                var batch = Path.Combine(root, "batch");
                WriteBatch(batch, BasicRows("unresolved", claims));
                var decisions = Path.Combine(root, "decisions.json");
                WriteDecisions(decisions, "{\"entities\":{},\"claims\":{},\"aliases\":[]}");
                var state = Path.Combine(root, "state");
                var connection = ConnectionFor(schema);

                var dry = await ImportAsync(connection, state, batch, decisions, apply: false);
                var real = await ImportAsync(connection, state, batch, decisions, apply: true);
                Assert.Equal(250, Count(real, "created"));
                Assert.Equal(Count(dry, "created"), Count(real, "created"));
                Assert.Equal(Count(dry, "owner_linked"), Count(real, "owner_linked"));
                Assert.Equal(Count(dry, "evidence_created"), Count(real, "evidence_created"));
                await using var check = CreateDb(schema);
                Assert.Equal(250, await check.MemoryRecords.CountAsync());
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }
}
