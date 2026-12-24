// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text;
using System.Text.Json;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.MemoryAdmin;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Fictional names only. PostgreSQL tests use the disposable database of MemoryPostgresTests.
public sealed class MemoryAdminTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "memadmin-" + Guid.NewGuid().ToString("N"));

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    // ---- Pure tests: no database ----

    [Fact]
    public void DiffReportsInsertedUpdatedAndDeletedRows()
    {
        var keys = new Dictionary<string, string[]> { ["memory_records"] = ["Id"], ["memory_evidence"] = ["Id"] };
        var before = new MemorySnapshot(new Dictionary<RowRef, string>
        {
            [new RowRef("memory_records", "[\"a\"]")] = "{\"x\":1}",
            [new RowRef("memory_evidence", "[\"e\"]")] = "{}",
        }, keys);
        var after = new MemorySnapshot(new Dictionary<RowRef, string>
        {
            [new RowRef("memory_records", "[\"a\"]")] = "{\"x\":2}",
            [new RowRef("memory_records", "[\"b\"]")] = "{}",
        }, keys);

        var entries = MemoryLedgerDiff.Between(before, after);

        Assert.Equal(3, entries.Count);
        Assert.Equal(LedgerOp.Updated, entries.Single(e => e.Key == "[\"a\"]").Op);
        Assert.Equal("{\"x\":1}", entries.Single(e => e.Key == "[\"a\"]").Before);
        Assert.Equal("{\"x\":2}", entries.Single(e => e.Key == "[\"a\"]").After);
        Assert.Equal(LedgerOp.Inserted, entries.Single(e => e.Key == "[\"b\"]").Op);
        Assert.Equal(LedgerOp.Deleted, entries.Single(e => e.Table == "memory_evidence").Op);
    }

    [Fact]
    public void FingerprintIgnoresProjectionJobsAndSeesEveryOtherTable()
    {
        var keys = new Dictionary<string, string[]>
        {
            ["memory_records"] = ["Id"], ["memory_projection_jobs"] = ["Id"],
        };
        IReadOnlyDictionary<RowRef, string> Rows(string record, string job) => new Dictionary<RowRef, string>
        {
            [new RowRef("memory_records", "[\"a\"]")] = record,
            [new RowRef("memory_projection_jobs", "[\"j\"]")] = job,
        };
        var baseline = MemoryFingerprint.Of(new MemorySnapshot(Rows("{\"x\":1}", "{\"s\":\"Pending\"}"), keys));
        var jobChanged = MemoryFingerprint.Of(new MemorySnapshot(Rows("{\"x\":1}", "{\"s\":\"Completed\"}"), keys));
        var recordChanged = MemoryFingerprint.Of(new MemorySnapshot(Rows("{\"x\":2}", "{\"s\":\"Pending\"}"), keys));

        Assert.False(baseline.ContainsKey("memory_projection_jobs"));
        Assert.Empty(MemoryFingerprint.Differences(baseline, jobChanged));
        Assert.Equal(new[] { "memory_records" }, MemoryFingerprint.Differences(baseline, recordChanged));
    }

    [Fact]
    public void InputHashSeparatesInputsAndCommands()
    {
        var one = DryRunGuard.InputHash("edit", Bytes("ab"), Bytes("c"));
        Assert.Equal(one, DryRunGuard.InputHash("edit", Bytes("ab"), Bytes("c")));
        Assert.NotEqual(one, DryRunGuard.InputHash("edit", Bytes("a"), Bytes("bc")));
        Assert.NotEqual(one, DryRunGuard.InputHash("revert", Bytes("ab"), Bytes("c")));
    }

    [Fact]
    public void ApplyIsRefusedWithoutDryRunAndNamesChangedTables()
    {
        var recorded = new Dictionary<string, string> { ["memory_records"] = "1:aa", ["memory_entities"] = "0:x" };
        var current = new Dictionary<string, string> { ["memory_records"] = "1:aa", ["memory_entities"] = "1:bb" };
        var record = new DryRunRecord("h", recorded, Now);

        Assert.Contains("dry run", DryRunGuard.CheckApply(null, current));
        Assert.Contains("memory_entities", DryRunGuard.CheckApply(record, current));
        Assert.Null(DryRunGuard.CheckApply(record, recorded));
    }

    [Fact]
    public void PlanRefusesMissingReasonAndUnknownOperations()
    {
        Assert.Throws<AdminRefusedException>(() => MemoryEdit.ParseOps(Bytes("{\"ops\":[{\"op\":\"create-entity\",\"name\":\"X\",\"reason\":\" \"}]}")));
        Assert.Throws<AdminRefusedException>(() => MemoryEdit.ParseOps(Bytes("{\"ops\":[{\"op\":\"merge-claim\",\"id\":\"x\"}]}")));
        Assert.Single(MemoryEdit.ParseOps(Bytes("{\"ops\":[{\"op\":\"merge-claim\",\"id\":\"x\",\"into\":\"y\",\"reason\":\"r\"}]}")));
        Assert.Throws<AdminRefusedException>(() => MemoryEdit.ParseOps(Bytes("{\"ops\":[{\"op\":\"zap\",\"reason\":\"r\"}]}")));
        Assert.Throws<InvalidDataException>(() => MemoryEdit.ParseOps(Bytes("{\"ops\":[]}")));
        var ops = MemoryEdit.ParseOps(Bytes("{\"ops\":[{\"op\":\"create-entity\",\"name\":\"Lia\",\"reason\":\"r\"}]}"));
        Assert.Single(ops);
    }

    [Fact]
    public void LedgerFileRoundTripsAndRejectsTampering()
    {
        var root = NewRoot();
        try
        {
            var entries = new List<LedgerEntry> { new("memory_entities", "[\"k\"]", null, "{\"Key\":1}") };
            LedgerStore.WritePrepared(root, "run-1", 1, "edit", "123", null, entries);
            var path = LedgerStore.LedgerPath(root, "run-1", 1);

            var read = LedgerStore.Entries(LedgerStore.Read(path));
            Assert.Equal(LedgerOp.Inserted, read.Single().Op);

            File.WriteAllText(path, File.ReadAllText(path).Replace("Key", "Kex"));
            Assert.Throws<InvalidDataException>(() => LedgerStore.Read(path));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- PostgreSQL tests: run only with AEGIS_MEMORY_TEST_DATABASE set to a disposable database ----

    private static AegisDbContext CreateDb(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(ConnectionFor(schema), options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    private static string ConnectionFor(string schema) => Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE") + ";Search Path=" + schema;

    private static async Task<(string Schema, AegisDbContext Db)> OpenSchemaAsync()
    {
        var schema = "memadmin_" + Guid.NewGuid().ToString("N");
        var db = CreateDb(schema);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        await db.Database.MigrateAsync();
        return (schema, db);
    }

    private sealed record Seed(Guid Ilsa, Guid Marlon, Guid Claim, Guid Relation);

    // Ilsa's claim has one participant, one evidence and one relation that only this claim supports.
    private static async Task<Seed> SeedAsync(AegisDbContext db)
    {
        var ilsa = new MemoryEntity("Ilsa Verde", "Person", Now);
        var marlon = new MemoryEntity("Marlon Azul", "Person", Now);
        db.MemoryEntities.AddRange(ilsa, marlon);
        var claim = new MemoryRecord("Ilsa gosta de chá verde.", null, null, Now);
        db.MemoryRecords.Add(claim);
        await db.SaveChangesAsync();
        db.MemoryEvidences.Add(new MemoryEvidence(claim.Id, MemorySourceKind.UserStatement, null, null, Now, Now));
        db.MemoryParticipants.Add(new MemoryParticipant(claim.Id, ilsa.Id, "sujeito", null, null, null, MemoryParticipantLink.Resolved, Now));
        var relation = new MemoryRelation(ilsa.Id, "GOSTA_DE", marlon.Id, null, null, Now);
        db.MemoryRelations.Add(relation);
        await db.SaveChangesAsync();
        db.MemoryRelationEvidences.Add(new MemoryRelationEvidence(relation.Id, claim.Id, Now));
        await db.SaveChangesAsync();
        return new Seed(ilsa.Id, marlon.Id, claim.Id, relation.Id);
    }

    // Every memory row except projection jobs, as the revert contract compares them.
    private static async Task<Dictionary<RowRef, string>> RowsAsync(AegisDbContext db)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
        var snapshot = await MemorySnapshotReader.TakeAsync(connection, null, default);
        return snapshot.Rows.Where(r => r.Key.Table != MemoryFingerprint.ExcludedTable).ToDictionary(r => r.Key, r => r.Value);
    }

    private static void AssertSameRows(Dictionary<RowRef, string> expected, Dictionary<RowRef, string> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (row, json) in expected) Assert.Equal(json, actual[row]);
    }

    private static async Task<string> CliAsync(string connection, string state, params string[] args)
    {
        var writer = new StringWriter();
        var code = await AdminCommands.RunAsync([.. args, "--state", state], connection, new FixedClock(), writer, default);
        Assert.Equal(0, code);
        return writer.ToString();
    }

    private static void WritePlan(string root, string json)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "plan.json"), json);
    }

    private static string PlanPath(string root) => Path.Combine(root, "plan.json");

    private static string RunOf(string output) => JsonDocument.Parse(output).RootElement.GetProperty("run").GetString()!;

    [MemoryPostgresTests.PostgresFact]
    public async Task LedgerCapturesRawAndEntityFrameworkChanges()
    {
        var (_, db) = await OpenSchemaAsync();
        await using (db)
        {
            var seed = await SeedAsync(db);
            var root = NewRoot();
            try
            {
                var result = await LedgerTransaction.ExecuteAsync(db, new LedgerBlock(root, "run-1", 1, "test", null, DryRun: false), async _ =>
                {
                    db.MemoryEntities.Add(new MemoryEntity("Teo Cinza", "Person", Now));
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE memory_records SET \"Revision\" = \"Revision\" + 1 WHERE \"Id\" = {seed.Claim}");
                    await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM memory_relation_evidence WHERE \"MemoryId\" = {seed.Claim}");
                }, default);

                Assert.True(result.Committed);
                Assert.Equal(3, result.Entries.Count);
                Assert.Equal(LedgerOp.Inserted, result.Entries.Single(e => e.Table == "memory_entities").Op);
                Assert.Equal(LedgerOp.Updated, result.Entries.Single(e => e.Table == "memory_records").Op);
                Assert.Equal(LedgerOp.Deleted, result.Entries.Single(e => e.Table == "memory_relation_evidence").Op);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task DryRunWritesNoRowsAndNoLedger()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var seed = await SeedAsync(db);
            var before = await RowsAsync(db);
            var root = NewRoot();
            try
            {
                WritePlan(root, $"{{\"ops\":[{{\"op\":\"delete-claim\",\"id\":\"{seed.Claim}\",\"reason\":\"test\"}}]}}");
                var output = await CliAsync(ConnectionFor(schema), Path.Combine(root, "state"), "edit", PlanPath(root));

                Assert.Contains("dry-run", output);
                AssertSameRows(before, await RowsAsync(db));
                Assert.False(Directory.Exists(Path.Combine(root, "state", "runs")));
                Assert.True(Directory.GetFiles(Path.Combine(root, "state", "dryruns")).Length == 1);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task ApplyIsRefusedWhenStateChangedAfterDryRun()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            await SeedAsync(db);
            var root = NewRoot();
            try
            {
                var state = Path.Combine(root, "state");
                WritePlan(root, "{\"ops\":[{\"op\":\"create-entity\",\"name\":\"Nina Dourada\",\"reason\":\"test\"}]}");
                await CliAsync(ConnectionFor(schema), state, "edit", PlanPath(root));

                db.MemoryEntities.Add(new MemoryEntity("Vera Rosa", "Person", Now));
                await db.SaveChangesAsync();

                var error = await Assert.ThrowsAsync<AdminRefusedException>(() =>
                    AdminCommands.RunAsync(["edit", PlanPath(root), "--state", state, "--apply"], ConnectionFor(schema), new FixedClock(), new StringWriter(), default));
                Assert.Contains("memory_entities", error.Message);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task ApplyIsRefusedWithoutDryRun()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            await SeedAsync(db);
            var root = NewRoot();
            try
            {
                WritePlan(root, "{\"ops\":[{\"op\":\"create-entity\",\"name\":\"Nina Dourada\",\"reason\":\"test\"}]}");
                var error = await Assert.ThrowsAsync<AdminRefusedException>(() =>
                    AdminCommands.RunAsync(["edit", PlanPath(root), "--state", Path.Combine(root, "state"), "--apply"], ConnectionFor(schema), new FixedClock(), new StringWriter(), default));
                Assert.Contains("dry run", error.Message);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task CrashBeforeCommitIsRecoveredAsInterruptedAndWritesNoDone()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            await SeedAsync(db);
            var before = await RowsAsync(db);
            var root = NewRoot();
            try
            {
                await Assert.ThrowsAsync<SimulatedCrashException>(() => LedgerTransaction.ExecuteAsync(db,
                    new LedgerBlock(root, "run-1", 1, "test", null, DryRun: false, FailAt: LedgerFailPoint.AfterPreparedBeforeCommit),
                    _ => { db.MemoryEntities.Add(new MemoryEntity("Teo Cinza", "Person", Now)); return Task.CompletedTask; }, default));

                await using var check = CreateDb(schema);
                var checks = await LedgerRecovery.ClassifyAsync(check, root, writeMissingDone: true, default);

                Assert.Equal(LedgerState.Interrupted, checks.Single().State);
                Assert.False(File.Exists(LedgerStore.DonePath(root, "run-1", 1)));
                AssertSameRows(before, await RowsAsync(db));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task CrashAfterCommitIsRecoveredAsConfirmedAndWritesDone()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            await SeedAsync(db);
            var root = NewRoot();
            try
            {
                await Assert.ThrowsAsync<SimulatedCrashException>(() => LedgerTransaction.ExecuteAsync(db,
                    new LedgerBlock(root, "run-1", 1, "test", null, DryRun: false, FailAt: LedgerFailPoint.AfterCommitBeforeDone),
                    _ => { db.MemoryEntities.Add(new MemoryEntity("Teo Cinza", "Person", Now)); return Task.CompletedTask; }, default));
                Assert.False(File.Exists(LedgerStore.DonePath(root, "run-1", 1)));

                await using var check = CreateDb(schema);
                var checks = await LedgerRecovery.ClassifyAsync(check, root, writeMissingDone: true, default);

                Assert.Equal(LedgerState.Confirmed, checks.Single().State);
                Assert.True(File.Exists(LedgerStore.DonePath(root, "run-1", 1)));
                Assert.Equal(1, await check.MemoryEntities.CountAsync(e => e.CanonicalName == "Teo Cinza"));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    // Rewriting the xid to one PostgreSQL does not know forces the decision onto the row images.
    [MemoryPostgresTests.PostgresFact]
    public async Task UnknownTransactionIdFallsBackToRowImages()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            await SeedAsync(db);
            var root = NewRoot();
            try
            {
                await LedgerTransaction.ExecuteAsync(db, new LedgerBlock(root, "committed", 1, "test", null, DryRun: false),
                    _ => { db.MemoryEntities.Add(new MemoryEntity("Teo Cinza", "Person", Now)); return Task.CompletedTask; }, default);
                await Assert.ThrowsAsync<SimulatedCrashException>(() => LedgerTransaction.ExecuteAsync(db,
                    new LedgerBlock(root, "crashed", 1, "test", null, DryRun: false, FailAt: LedgerFailPoint.AfterPreparedBeforeCommit),
                    _ => { db.MemoryEntities.Add(new MemoryEntity("Uma Lua", "Person", Now)); return Task.CompletedTask; }, default));
                foreach (var run in new[] { "committed", "crashed" })
                {
                    var path = LedgerStore.LedgerPath(root, run, 1);
                    File.WriteAllText(path, File.ReadAllText(path).Replace(
                        LedgerStore.Read(path).Xid!, "99999999999999"));
                }

                await using var check = CreateDb(schema);
                var checks = await LedgerRecovery.ClassifyAsync(check, root, writeMissingDone: false, default);

                Assert.Equal(LedgerState.Confirmed, checks.Single(c => c.Run == "committed").State);
                Assert.Contains("after images", checks.Single(c => c.Run == "committed").Reason);
                Assert.Equal(LedgerState.Interrupted, checks.Single(c => c.Run == "crashed").State);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task DeleteClaimThenRevertRestoresExactRows()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var seed = await SeedAsync(db);
            var initial = await RowsAsync(db);
            var root = NewRoot();
            try
            {
                var state = Path.Combine(root, "state");
                var connection = ConnectionFor(schema);
                WritePlan(root, $"{{\"ops\":[{{\"op\":\"delete-claim\",\"id\":\"{seed.Claim}\",\"reason\":\"test\"}}]}}");
                await CliAsync(connection, state, "edit", PlanPath(root));
                var applied = await CliAsync(connection, state, "edit", PlanPath(root), "--apply");
                var run = JsonDocument.Parse(applied).RootElement.GetProperty("run").GetString()!;

                await using (var check = CreateDb(schema))
                {
                    Assert.False(await check.MemoryRecords.AnyAsync(r => r.Id == seed.Claim));
                    Assert.False(await check.MemoryRelations.AnyAsync(r => r.Id == seed.Relation));
                }

                await CliAsync(connection, state, "revert", run);
                var reverted = await CliAsync(connection, state, "revert", run, "--apply");

                Assert.True(JsonDocument.Parse(reverted).RootElement.GetProperty("committed").GetBoolean());
                AssertSameRows(initial, await RowsAsync(db));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RevertKeepsLaterWork()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            await SeedAsync(db);
            var root = NewRoot();
            try
            {
                var state = Path.Combine(root, "state");
                var connection = ConnectionFor(schema);
                WritePlan(root, "{\"ops\":[{\"op\":\"create-entity\",\"key\":\"n\",\"name\":\"Nina Dourada\",\"type\":\"Person\",\"aliases\":[\"Nina\"],\"reason\":\"test\"}]}");
                await CliAsync(connection, state, "edit", PlanPath(root));
                var first = await CliAsync(connection, state, "edit", PlanPath(root), "--apply");
                var firstRun = RunOf(first);
                var entityId = JsonDocument.Parse(first).RootElement.GetProperty("log")[0].GetString()!.Split(' ')[1];

                WritePlan(root, $"{{\"ops\":[{{\"op\":\"add-alias\",\"entity\":\"{entityId}\",\"alias\":\"Dona Nina\",\"reason\":\"later\"}}]}}");
                await CliAsync(connection, state, "edit", PlanPath(root));
                await CliAsync(connection, state, "edit", PlanPath(root), "--apply");

                await CliAsync(connection, state, "revert", firstRun);
                var reverted = await CliAsync(connection, state, "revert", firstRun, "--apply");

                using var doc = JsonDocument.Parse(reverted);
                Assert.Contains(doc.RootElement.GetProperty("kept").EnumerateArray(),
                    k => k.GetProperty("Table").GetString() == "memory_entities");
                await using var check = CreateDb(schema);
                Assert.True(await check.MemoryEntities.AnyAsync(e => e.Id == Guid.Parse(entityId)));
                Assert.False(await check.MemoryEntityAliases.AnyAsync(a => a.NormalizedAlias == "NINA"));
                Assert.True(await check.MemoryEntityAliases.AnyAsync(a => a.NormalizedAlias == "DONA NINA"));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task DeleteEntityStillReferencedIsRefusedAndWritesNothing()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var seed = await SeedAsync(db);
            var before = await RowsAsync(db);
            var root = NewRoot();
            try
            {
                WritePlan(root, $"{{\"ops\":[{{\"op\":\"delete-entity\",\"id\":\"{seed.Ilsa}\",\"reason\":\"test\"}}]}}");
                var error = await Assert.ThrowsAsync<AdminRefusedException>(() =>
                    AdminCommands.RunAsync(["edit", PlanPath(root), "--state", Path.Combine(root, "state")], ConnectionFor(schema), new FixedClock(), new StringWriter(), default));

                Assert.Contains("memory_participants", error.Message);
                AssertSameRows(before, await RowsAsync(db));
                Assert.False(Directory.Exists(Path.Combine(root, "state", "dryruns")) && Directory.GetFiles(Path.Combine(root, "state", "dryruns")).Length > 0);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
    }
}
