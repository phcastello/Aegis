// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Aegis.MemoryAdmin;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// The claim and entity operations of Aegis.MemoryAdmin edit, and revert/recover over them. Fictional names only.
public sealed class MemoryEditTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T2 = new(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T4 = new(2026, 9, 1, 10, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // ---- plumbing ----

    private sealed record Env(string Schema, string Root)
    {
        public string State => Path.Combine(Root, "state");
        public string Connection => Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE") + ";Search Path=" + Schema;
        public AegisDbContext Db() => new(new DbContextOptionsBuilder<AegisDbContext>()
            .UseNpgsql(Connection, o => o.MigrationsHistoryTable("__EFMigrationsHistory", Schema)).Options);
    }

    private static async Task<Env> OpenAsync()
    {
        var env = new Env("memedit_" + Guid.NewGuid().ToString("N"), Path.Combine(Path.GetTempPath(), "memedit-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(env.Root);
        await using var db = env.Db();
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + env.Schema + "\"");
        await db.Database.MigrateAsync();
        return env;
    }

    private static void Clean(Env env)
    {
        if (Directory.Exists(env.Root)) Directory.Delete(env.Root, recursive: true);
    }

    private static Dictionary<string, object?> Op(string op, params (string Key, object? Value)[] fields)
    {
        var result = new Dictionary<string, object?> { ["op"] = op, ["reason"] = "test" };
        foreach (var (key, value) in fields) result[key] = value;
        return result;
    }

    private static string PlanFile(Env env, params Dictionary<string, object?>[] ops)
    {
        var path = Path.Combine(env.Root, "plan-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { ops }));
        return path;
    }

    private static async Task<(int Code, string Output)> RunAsync(Env env, params string[] args)
    {
        var writer = new StringWriter();
        var code = await AdminCommands.RunAsync([.. args, "--state", env.State], env.Connection, new FixedClock(), writer, default);
        return (code, writer.ToString());
    }

    private static async Task<string> CliAsync(Env env, params string[] args)
    {
        var (code, output) = await RunAsync(env, args);
        Assert.Equal(0, code);
        return output;
    }

    private static async Task<Dictionary<RowRef, string>> RowsAsync(AegisDbContext db)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
        var snapshot = await MemorySnapshotReader.TakeAsync(connection, null, default);
        return snapshot.Rows.Where(r => r.Key.Table != MemoryFingerprint.ExcludedTable).ToDictionary(r => r.Key, r => r.Value);
    }

    private static void AssertSameRows(Dictionary<RowRef, string> expected, Dictionary<RowRef, string> actual)
    {
        Assert.Equal(expected.Keys.Select(k => k.ToString()).Order(), actual.Keys.Select(k => k.ToString()).Order());
        foreach (var (row, json) in expected) Assert.Equal(json, actual[row]);
    }

    private static string RunOf(string output) => JsonDocument.Parse(output).RootElement.GetProperty("run").GetString()!;

    // Dry run first (it must write nothing, jobs included), then the real run. Returns the run id.
    private static async Task<string> ApplyAsync(Env env, params Dictionary<string, object?>[] ops)
    {
        var plan = PlanFile(env, ops);
        await using var db = env.Db();
        var rows = await RowsAsync(db);
        var jobs = await db.MemoryProjectionJobs.CountAsync();
        await CliAsync(env, "edit", plan);
        AssertSameRows(rows, await RowsAsync(db));
        Assert.Equal(jobs, await db.MemoryProjectionJobs.CountAsync());
        return RunOf(await CliAsync(env, "edit", plan, "--apply"));
    }

    private static async Task<JsonElement> RevertAsync(Env env, string run)
    {
        await CliAsync(env, "revert", run);
        var output = await CliAsync(env, "revert", run, "--apply");
        return JsonDocument.Parse(output).RootElement.Clone();
    }

    private static async Task<AdminRefusedException> RefusedAsync(Env env, params Dictionary<string, object?>[] ops)
    {
        await using var db = env.Db();
        var rows = await RowsAsync(db);
        var plan = PlanFile(env, ops);
        var error = await Assert.ThrowsAsync<AdminRefusedException>(() => AdminCommands.RunAsync(["edit", plan, "--state", env.State],
            env.Connection, new FixedClock(), new StringWriter(), default));
        AssertSameRows(rows, await RowsAsync(db));
        return error;
    }

    // Maintenance is not forgetting: restrictions and context exclusions are exactly what they were.
    private static void AssertNoNewRestrictions(Dictionary<RowRef, string> before, Dictionary<RowRef, string> after)
    {
        foreach (var table in new[] { "memory_restrictions", "memory_context_exclusions" })
            Assert.Equal(before.Where(r => r.Key.Table == table).Select(r => r.Key.Key).Order(), after.Where(r => r.Key.Table == table).Select(r => r.Key.Key).Order());
    }

    private static string Short(Guid id) => id.ToString()[..8];

    // ---- the world ----

    private sealed record World(Guid Owner, Guid Ilsa, Guid Marlon, Guid Teo, Guid V, Guid A, Guid B, Guid C, Guid R1, Guid R2);

    private static string HashOf(MemoryRecord record, IEnumerable<MemoryParticipant> participants) =>
        MemoryClaimIdentity.Hash(record.Content, participants.Select(p => new MemoryClaimParticipantKey(p.EntityId, p.Role, p.NormalizedMention)), record.ToAttributes());

    private static async Task<MemoryRecord> AddClaimAsync(AegisDbContext db, MemoryRecord record, DateTimeOffset[] observed, params (Guid Entity, string Role)[] people)
    {
        if (db.Entry(record).State == EntityState.Detached) db.MemoryRecords.Add(record);
        var participants = people.Select(p => new MemoryParticipant(record.Id, p.Entity, p.Role, null, null, null, MemoryParticipantLink.Resolved, Now)).ToList();
        db.MemoryParticipants.AddRange(participants);
        foreach (var at in observed) db.MemoryEvidences.Add(new MemoryEvidence(record.Id, MemorySourceKind.UserStatement, null, null, at, Now));
        record.SetClaimIdentityHash(HashOf(record, participants));
        if (observed.Length > 0) record.ConfirmedByOwner(observed.Min());
        await db.SaveChangesAsync();
        return record;
    }

    // A has attributes and two people, B none (mode, certainty and basis absent), C is another person's claim.
    // R1 is supported by A alone, R2 by A and B. V is the history that A superseded.
    private static async Task<World> SeedAsync(AegisDbContext db)
    {
        var owner = new MemoryEntity("Rui Pardo", "Person", Now);
        var ilsa = new MemoryEntity("Ilsa Verde", "Person", Now);
        var marlon = new MemoryEntity("Marlon Azul", "Person", Now);
        var teo = new MemoryEntity("Teo Cinza", "Person", Now);
        db.MemoryEntities.AddRange(owner, ilsa, marlon, teo);
        owner.MarkOwner(Now);
        await db.SaveChangesAsync();

        var v = new MemoryRecord("Ilsa bebia café.", null, null, Now);
        var attributes = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, "no verão", MemoryTimePrecision.Approximate);
        var a = v.Revise(MemorySupersessionKind.Correction, Now, "Ilsa gosta de chá verde.", null, null, attributes);
        a.JoinLineage(v.LineageId!.Value);
        db.MemoryRecords.AddRange(v, a);
        await db.SaveChangesAsync();
        await AddClaimAsync(db, v, [T1], (ilsa.Id, "sujeito"));
        await AddClaimAsync(db, a, [T1, T4], (ilsa.Id, "sujeito"), (marlon.Id, "envolvido"));
        var b = await AddClaimAsync(db, new MemoryRecord("Ilsa gosta de chá.", null, null, Now), [T1, T2], (ilsa.Id, "sujeito"), (marlon.Id, "envolvido"));
        var c = await AddClaimAsync(db, new MemoryRecord("Teo mora em Lages.", null, null, Now), [T1], (teo.Id, "sujeito"));

        var r1 = new MemoryRelation(ilsa.Id, "GOSTA_DE", marlon.Id, null, null, Now);
        var r2 = new MemoryRelation(ilsa.Id, "CONHECE", teo.Id, null, null, Now);
        db.MemoryRelations.AddRange(r1, r2);
        await db.SaveChangesAsync();
        db.MemoryRelationEvidences.AddRange(new MemoryRelationEvidence(r1.Id, a.Id, Now), new MemoryRelationEvidence(r2.Id, a.Id, Now),
            new MemoryRelationEvidence(r2.Id, b.Id, Now));
        db.MemoryClaimLinks.AddRange(new MemoryClaimLink(c.Id, a.Id, MemoryClaimEffect.Refines, Now), new MemoryClaimLink(c.Id, b.Id, MemoryClaimEffect.Refines, Now),
            new MemoryClaimLink(b.Id, a.Id, MemoryClaimEffect.Replaces, Now));
        await db.SaveChangesAsync();
        return new World(owner.Id, ilsa.Id, marlon.Id, teo.Id, v.Id, a.Id, b.Id, c.Id, r1.Id, r2.Id);
    }

    private static async Task<(Env Env, World World, Dictionary<RowRef, string> Initial)> StartAsync()
    {
        var env = await OpenAsync();
        await using var db = env.Db();
        var world = await SeedAsync(db);
        return (env, world, await RowsAsync(db));
    }

    private static async Task<List<(MemoryProjectionTarget Target, MemoryAggregateType Type, Guid Id, int Revision, MemoryProjectionOperation Operation)>> JobsAsync(Env env)
    {
        await using var db = env.Db();
        return (await db.MemoryProjectionJobs.AsNoTracking().ToListAsync()).Select(j => (j.ProjectionTarget, j.AggregateType, j.AggregateId, j.AggregateRevision, j.Operation)).ToList();
    }

    // ---- merge-claim ----

    [MemoryPostgresTests.PostgresFact]
    public async Task MergeClaimMovesEvidenceRelationsLinksAndSupersededChain()
    {
        var (env, w, initial) = await StartAsync();
        try
        {
            // A is named by a unique prefix, B by its whole id.
            var run = await ApplyAsync(env, Op("merge-claim", ("id", Short(w.A)), ("into", w.B.ToString())));
            await using (var db = env.Db())
            {
                Assert.False(await db.MemoryRecords.AnyAsync(r => r.Id == w.A));
                Assert.Equal(new[] { T1, T2, T4 }, (await db.MemoryEvidences.Where(e => e.MemoryId == w.B).Select(e => e.ObservedAt).ToListAsync()).Order());
                Assert.Equal(w.B, (await db.MemoryRecords.SingleAsync(r => r.Id == w.V)).SupersededById);
                Assert.Equal(T4, (await db.MemoryRecords.SingleAsync(r => r.Id == w.B)).LastConfirmedAt);
                Assert.Equal(1, await db.MemoryRelationEvidences.CountAsync(e => e.RelationId == w.R1 && e.MemoryId == w.B));
                Assert.Equal(1, await db.MemoryRelationEvidences.CountAsync(e => e.RelationId == w.R2 && e.MemoryId == w.B));
                Assert.False(await db.MemoryRelationEvidences.AnyAsync(e => e.MemoryId == w.A));
                Assert.False(await db.MemoryParticipants.AnyAsync(p => p.ClaimId == w.A));
                Assert.False(await db.MemoryClaimLinks.AnyAsync(l => l.SourceClaimId == w.A || l.TargetClaimId == w.A));
                Assert.Equal(1, await db.MemoryClaimLinks.CountAsync(l => l.SourceClaimId == w.C && l.TargetClaimId == w.B));
                AssertNoNewRestrictions(initial, await RowsAsync(db));
            }
            var jobs = await JobsAsync(env);
            Assert.Contains((MemoryProjectionTarget.Semantic, MemoryAggregateType.MemoryRecord, w.A, 1, MemoryProjectionOperation.Delete), jobs);
            Assert.DoesNotContain(jobs, j => j.Type == MemoryAggregateType.MemoryRecord && j.Target == MemoryProjectionTarget.Graph);

            var reverted = await RevertAsync(env, run);
            Assert.True(reverted.GetProperty("committed").GetBoolean());
            await using var after = env.Db();
            AssertSameRows(initial, await RowsAsync(after));
        }
        finally { Clean(env); }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task MergeClaimRefusesInactiveClaimsAndDifferentParticipants()
    {
        var (env, w, _) = await StartAsync();
        try
        {
            Assert.Contains("Active", (await RefusedAsync(env, Op("merge-claim", ("id", w.V.ToString()), ("into", w.B.ToString())))).Message);
            Assert.Contains("participants", (await RefusedAsync(env, Op("merge-claim", ("id", w.A.ToString()), ("into", w.C.ToString())))).Message);
            Assert.Contains("itself", (await RefusedAsync(env, Op("merge-claim", ("id", w.A.ToString()), ("into", w.A.ToString())))).Message);
        }
        finally { Clean(env); }
    }

    // ---- rewrite-claim ----

    [MemoryPostgresTests.PostgresFact]
    public async Task RewriteClaimKeepsWhatThePlanDoesNotName()
    {
        var (env, w, initial) = await StartAsync();
        try
        {
            var run = await ApplyAsync(env, Op("rewrite-claim", ("id", w.A.ToString()), ("kind", "Correction"), ("content", "Ilsa prefere chá verde.")));
            await using (var db = env.Db())
            {
                var old = await db.MemoryRecords.SingleAsync(r => r.Id == w.A);
                var next = await db.MemoryRecords.SingleAsync(r => r.Id == old.SupersededById);
                Assert.Equal(MemoryStatus.Superseded, old.Status);
                Assert.Equal(MemorySupersessionKind.Correction, old.SupersessionKind);
                Assert.Equal("Ilsa prefere chá verde.", next.Content);
                Assert.Equal((MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, "no verão", MemoryTimePrecision.Approximate),
                    (next.Mode!.Value, next.Certainty!.Value, next.Basis!.Value, next.TimeText, next.TimePrecision!.Value));
                Assert.Equal(new[] { "envolvido", "sujeito" }, (await db.MemoryParticipants.Where(p => p.ClaimId == next.Id).Select(p => p.Role).ToListAsync()).Order());
                Assert.Equal(2, await db.MemoryEvidences.CountAsync(e => e.MemoryId == next.Id));
                // The time of the owner's statement, not the time of the run.
                Assert.Equal(T4, next.LastConfirmedAt);
                // The relation only A supported is as it was and now rests on the new version.
                var r1 = await db.MemoryRelations.SingleAsync(r => r.Id == w.R1);
                Assert.Equal(MemoryStatus.Active, r1.Status);
                Assert.Equal(1, r1.Revision);
                Assert.True(await db.MemoryRelationEvidences.AnyAsync(e => e.RelationId == w.R1 && e.MemoryId == next.Id));
                Assert.True(await db.MemoryRelationEvidences.AnyAsync(e => e.RelationId == w.R2 && e.MemoryId == next.Id));
                Assert.Equal(next.ClaimIdentityHash, HashOf(next, await db.MemoryParticipants.Where(p => p.ClaimId == next.Id).ToListAsync()));
                AssertNoNewRestrictions(initial, await RowsAsync(db));
                var jobs = await JobsAsync(env);
                Assert.DoesNotContain(jobs, j => j.Id == w.R1);
                Assert.Contains(jobs, j => j.Id == next.Id && j.Operation == MemoryProjectionOperation.Upsert && j.Target == MemoryProjectionTarget.Semantic);
                Assert.Contains(jobs, j => j.Id == w.A && j.Operation == MemoryProjectionOperation.Delete && j.Target == MemoryProjectionTarget.Semantic);
            }
            Assert.True((await RevertAsync(env, run)).GetProperty("committed").GetBoolean());
            await using var after = env.Db();
            AssertSameRows(initial, await RowsAsync(after));
        }
        finally { Clean(env); }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RewriteClaimExplicitEmptyAndNullClearAndAbsentModeStaysAbsent()
    {
        var (env, w, _) = await StartAsync();
        try
        {
            await ApplyAsync(env, Op("rewrite-claim", ("id", w.A.ToString()), ("kind", "Revision"), ("timeText", null), ("participants", Array.Empty<object>()),
                ("relations", Array.Empty<object>()), ("mode", "Intended"), ("validFrom", "2026-10-01T00:00:00Z")));
            await using (var db = env.Db())
            {
                var next = await db.MemoryRecords.SingleAsync(r => r.Id == db.MemoryRecords.Single(x => x.Id == w.A).SupersededById);
                Assert.Null(next.TimeText);
                Assert.Equal(MemoryMode.Intended, next.Mode);
                Assert.Equal(MemoryCertainty.Firm, next.Certainty);
                Assert.Equal(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), next.ValidFrom);
                Assert.Empty(await db.MemoryParticipants.Where(p => p.ClaimId == next.Id).ToListAsync());
                Assert.False(await db.MemoryRelationEvidences.AnyAsync(e => e.MemoryId == next.Id));
                // R1 rested only on the old version and nothing carries it: forgotten, with its delete job.
                Assert.Equal(MemoryStatus.Forgotten, (await db.MemoryRelations.SingleAsync(r => r.Id == w.R1)).Status);
                Assert.Contains(await JobsAsync(env), j => j.Id == w.R1 && j.Operation == MemoryProjectionOperation.Delete);
            }
            // B has no mode, certainty or basis: a rewrite of the text does not invent them.
            await ApplyAsync(env, Op("rewrite-claim", ("id", w.B.ToString()), ("kind", "Correction"), ("content", "Ilsa gosta de chá preto.")));
            await using var check = env.Db();
            var b = await check.MemoryRecords.SingleAsync(r => r.Id == check.MemoryRecords.Single(x => x.Id == w.B).SupersededById);
            Assert.Null(b.Mode);
            Assert.Null(b.Certainty);
            Assert.Null(b.Basis);
            Assert.Null(b.TimePrecision);
        }
        finally { Clean(env); }
    }

    // ---- link-claim ----

    [MemoryPostgresTests.PostgresFact]
    public async Task LinkClaimChangesNoTextNoRevisionAndNoClaimJob()
    {
        var (env, w, initial) = await StartAsync();
        try
        {
            var before = (await RowsAsync(env.Db())).Where(r => r.Key.Table == "memory_records").ToDictionary(r => r.Key, r => r.Value);
            var run = await ApplyAsync(env, Op("link-claim", ("id", w.A.ToString()), ("mode", "Intended"), ("timeText", null), ("basis", "Reported"),
                ("attributedTo", w.Marlon.ToString())));
            await using (var db = env.Db())
            {
                var a = await db.MemoryRecords.SingleAsync(r => r.Id == w.A);
                var original = JsonDocument.Parse(before[new RowRef("memory_records", $"[\"{w.A}\"]")]).RootElement;
                Assert.Equal(original.GetProperty("Revision").GetInt32(), a.Revision);
                Assert.Equal(original.GetProperty("Content").GetString(), a.Content);
                Assert.Equal(original.GetProperty("ContentHash").GetString(), a.ContentHash);
                Assert.Equal(MemoryMode.Intended, a.Mode);
                Assert.Equal(MemoryCertainty.Firm, a.Certainty);
                Assert.Equal(MemoryBasis.Reported, a.Basis);
                Assert.Null(a.TimeText);
                Assert.Equal(MemoryTimePrecision.Approximate, a.TimePrecision);
                Assert.Equal(w.Marlon, a.AttributedEntityId);
                Assert.Equal(2, await db.MemoryParticipants.CountAsync(p => p.ClaimId == w.A));
                Assert.NotEqual(original.GetProperty("ClaimIdentityHash").GetString(), a.ClaimIdentityHash);
                Assert.Equal(a.ClaimIdentityHash, HashOf(a, await db.MemoryParticipants.Where(p => p.ClaimId == w.A).ToListAsync()));
                AssertNoNewRestrictions(initial, await RowsAsync(db));
            }
            // Neither projection reads these fields: the claim gets no job at all.
            Assert.DoesNotContain(await JobsAsync(env), j => j.Id == w.A);
            Assert.True((await RevertAsync(env, run)).GetProperty("committed").GetBoolean());
            AssertSameRows(initial, await RowsAsync(env.Db()));
        }
        finally { Clean(env); }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task LinkClaimReplacesParticipantsAndRelationsOnlyWhenListed()
    {
        var (env, w, _) = await StartAsync();
        try
        {
            await ApplyAsync(env, Op("link-claim", ("id", w.A.ToString()),
                ("participants", new object[] { new { entity = w.Teo.ToString(), role = "sujeito" } }),
                ("relations", new object[] { new { subject = w.Ilsa.ToString(), predicate = "GOSTA_DE", @object = w.Teo.ToString() } })));
            await using (var db = env.Db())
            {
                var people = await db.MemoryParticipants.Where(p => p.ClaimId == w.A).ToListAsync();
                Assert.Equal(w.Teo, people.Single().EntityId);
                // R1 rested on A alone and is gone with its job; R2 keeps B's support; the new relation has A's.
                Assert.False(await db.MemoryRelations.AnyAsync(r => r.Id == w.R1));
                Assert.Contains(await JobsAsync(env), j => j.Id == w.R1 && j.Operation == MemoryProjectionOperation.Delete);
                Assert.True(await db.MemoryRelations.AnyAsync(r => r.Id == w.R2));
                Assert.False(await db.MemoryRelationEvidences.AnyAsync(e => e.RelationId == w.R2 && e.MemoryId == w.A));
                var created = await db.MemoryRelations.SingleAsync(r => r.Predicate == "GOSTA_DE" && r.ObjectEntityId == w.Teo);
                Assert.True(await db.MemoryRelationEvidences.AnyAsync(e => e.RelationId == created.Id && e.MemoryId == w.A));
                Assert.Contains(await JobsAsync(env), j => j.Id == created.Id && j.Operation == MemoryProjectionOperation.Upsert && j.Target == MemoryProjectionTarget.Graph);
            }
            // Omitted relations stay; an explicit empty list of participants clears them.
            await ApplyAsync(env, Op("link-claim", ("id", w.A.ToString()), ("participants", Array.Empty<object>())));
            await using var check = env.Db();
            Assert.Empty(await check.MemoryParticipants.Where(p => p.ClaimId == w.A).ToListAsync());
            Assert.Equal(1, await check.MemoryRelationEvidences.CountAsync(e => e.MemoryId == w.A));
        }
        finally { Clean(env); }
    }

    // ---- create-claim, keys and prefixes ----

    [MemoryPostgresTests.PostgresFact]
    public async Task CreateClaimCopiesEvidenceAndResolvesKeys()
    {
        var (env, w, initial) = await StartAsync();
        try
        {
            var run = await ApplyAsync(env,
                Op("create-entity", ("key", "n"), ("name", "Nina Dourada"), ("type", "Person")),
                Op("create-claim", ("key", "c1"), ("evidenceFrom", Short(w.C)), ("content", "Nina é prima de Teo."), ("basis", "Reported"), ("attributedTo", "@n"),
                    ("participants", new object[] { new { entity = "@n", role = "sujeito" }, new { entity = w.Teo.ToString(), role = "envolvido" } }),
                    ("relations", new object[] { new { subject = "@n", predicate = "PRIMA_DE", @object = w.Teo.ToString() } })),
                Op("link-claim", ("id", "@c1"), ("certainty", "Tentative")));
            await using (var db = env.Db())
            {
                var nina = await db.MemoryEntities.SingleAsync(e => e.CanonicalName == "Nina Dourada");
                var claim = await db.MemoryRecords.SingleAsync(r => r.Content == "Nina é prima de Teo.");
                Assert.Null(claim.Mode);
                Assert.Equal(MemoryCertainty.Tentative, claim.Certainty);
                Assert.Equal(MemoryBasis.Reported, claim.Basis);
                Assert.Equal(nina.Id, claim.AttributedEntityId);
                Assert.Equal(MemoryStatus.Active, claim.Status);
                Assert.Equal(T1, claim.LastConfirmedAt);
                Assert.Equal(new[] { T1 }, await db.MemoryEvidences.Where(e => e.MemoryId == claim.Id).Select(e => e.ObservedAt).ToListAsync());
                Assert.Equal(2, await db.MemoryParticipants.CountAsync(p => p.ClaimId == claim.Id));
                Assert.Equal(claim.ClaimIdentityHash, HashOf(claim, await db.MemoryParticipants.Where(p => p.ClaimId == claim.Id).ToListAsync()));
                var relation = await db.MemoryRelations.SingleAsync(r => r.SubjectEntityId == nina.Id);
                Assert.True(await db.MemoryRelationEvidences.AnyAsync(e => e.RelationId == relation.Id && e.MemoryId == claim.Id));
                var jobs = await JobsAsync(env);
                Assert.Contains(jobs, j => j.Id == claim.Id && j.Target == MemoryProjectionTarget.Semantic && j.Operation == MemoryProjectionOperation.Upsert);
                Assert.DoesNotContain(jobs, j => j.Id == claim.Id && j.Target == MemoryProjectionTarget.Graph);
                Assert.Contains(jobs, j => j.Id == relation.Id && j.Target == MemoryProjectionTarget.Graph);
                Assert.Contains(jobs, j => j.Id == nina.Id && j.Target == MemoryProjectionTarget.Graph);
                AssertNoNewRestrictions(initial, await RowsAsync(db));
            }
            Assert.True((await RevertAsync(env, run)).GetProperty("committed").GetBoolean());
            AssertSameRows(initial, await RowsAsync(env.Db()));
        }
        finally { Clean(env); }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task UnknownKeysAndAmbiguousPrefixesAreRefused()
    {
        var (env, w, _) = await StartAsync();
        try
        {
            Assert.Contains("unknown key", (await RefusedAsync(env, Op("link-claim", ("id", "@nope"), ("mode", "Actual")))).Message);
            Assert.Contains("invalid id", (await RefusedAsync(env, Op("link-claim", ("id", "abc"), ("mode", "Actual")))).Message);
            // A key made for an entity cannot name a claim.
            Assert.Contains("key does not name", (await RefusedAsync(env, Op("create-entity", ("key", "n"), ("name", "Nina Dourada")),
                Op("link-claim", ("id", "@n"), ("mode", "Actual")))).Message);
            Assert.Contains("not found", (await RefusedAsync(env, Op("link-claim", ("id", "00000000"), ("mode", "Actual")))).Message);
        }
        finally { Clean(env); }
    }

    // ---- merge-entity ----

    private sealed record EntityWorld(Guid Owner, Guid Sol, Guid Sue, Guid Marlon, Guid Soft, Guid D, Guid E, Guid F, Guid RActive, Guid RDup, Guid RSelf, Guid RForgotten, Guid ROld, Guid RNew);

    private static async Task<(Env Env, EntityWorld World, Dictionary<RowRef, string> Initial)> StartEntitiesAsync()
    {
        var env = await OpenAsync();
        await using var db = env.Db();
        var owner = new MemoryEntity("Rui Pardo", "Person", Now);
        var sol = new MemoryEntity("Sol Maia", "Person", Now);
        var sue = new MemoryEntity("Sue Mar", "Person", Now);
        var marlon = new MemoryEntity("Marlon Azul", "Person", Now);
        var soft = new MemoryEntity("Solzinho", "Person", Now);
        db.MemoryEntities.AddRange(owner, sol, sue, marlon, soft);
        owner.MarkOwner(Now);
        await db.SaveChangesAsync();
        soft.MergeInto(sol.Id, Now);
        db.MemoryEntityAliases.AddRange(new MemoryEntityAlias(sol.Id, "Maia", Now), new MemoryEntityAlias(sol.Id, "Solzão", Now), new MemoryEntityAlias(sue.Id, "Maia", Now));
        // D has both people with the same role; E only Sol; F is Marlon's claim reported by Sol.
        var d = await AddClaimAsync(db, new MemoryRecord("Sol e Sue moram juntas.", null, null, Now), [T1], (sol.Id, "sujeito"), (sue.Id, "sujeito"));
        var e = await AddClaimAsync(db, new MemoryRecord("Sol toca violino.", null, null, Now), [T1, T2], (sol.Id, "sujeito"));
        var f = await AddClaimAsync(db, new MemoryRecord("Marlon viaja muito.", null, null, Now, new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Tentative,
            MemoryBasis.Reported, sol.Id, null, null, null, MemoryTimePrecision.Unknown)), [T2], (marlon.Id, "sujeito"));
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotMention, [sol.Id], null, null, Now));
        var active = new MemoryRelation(sol.Id, "CONHECE", marlon.Id, T1, null, Now);
        var dup = new MemoryRelation(sue.Id, "CONHECE", marlon.Id, null, null, Now);
        var self = new MemoryRelation(sol.Id, "MORA_COM", sue.Id, null, null, Now);
        var forgotten = new MemoryRelation(marlon.Id, "ADMIRA", sol.Id, null, null, Now);
        forgotten.Forget(T2);
        var older = new MemoryRelation(sol.Id, "TRABALHA_COM", marlon.Id, null, null, Now);
        var newer = new MemoryRelation(sol.Id, "TRABALHA_COM", marlon.Id, null, null, Now);
        older.Supersede(newer.Id, T2);
        db.MemoryRelations.AddRange(newer, active, dup, self, forgotten);
        await db.SaveChangesAsync();
        db.MemoryRelations.Add(older);
        await db.SaveChangesAsync();
        db.MemoryRelationEvidences.AddRange(new MemoryRelationEvidence(active.Id, e.Id, T1), new MemoryRelationEvidence(dup.Id, d.Id, T2),
            new MemoryRelationEvidence(self.Id, d.Id, Now), new MemoryRelationEvidence(forgotten.Id, f.Id, Now), new MemoryRelationEvidence(older.Id, e.Id, Now),
            new MemoryRelationEvidence(newer.Id, e.Id, Now));
        await db.SaveChangesAsync();
        var world = new EntityWorld(owner.Id, sol.Id, sue.Id, marlon.Id, soft.Id, d.Id, e.Id, f.Id, active.Id, dup.Id, self.Id, forgotten.Id, older.Id, newer.Id);
        return (env, world, await RowsAsync(db));
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task MergeEntityRepointsEverythingAndRevertRestoresTheRows()
    {
        var (env, w, initial) = await StartEntitiesAsync();
        try
        {
            var run = await ApplyAsync(env, Op("merge-entity", ("id", w.Sol.ToString()), ("into", Short(w.Sue)), ("aliasName", true), ("key", "ignored")));
            await using (var db = env.Db())
            {
                Assert.False(await db.MemoryEntities.AnyAsync(x => x.Id == w.Sol));
                // Participants: D had Sue already in that role (one row left), E moved.
                Assert.Equal(1, await db.MemoryParticipants.CountAsync(p => p.ClaimId == w.D));
                Assert.Equal(w.Sue, (await db.MemoryParticipants.SingleAsync(p => p.ClaimId == w.E)).EntityId);
                Assert.Equal(w.Sue, (await db.MemoryRecords.SingleAsync(r => r.Id == w.F)).AttributedEntityId);
                Assert.Equal(w.Sue, (await db.MemoryEntities.SingleAsync(x => x.Id == w.Soft)).MergedIntoId);
                // The restriction that named Sol now names Sue, and nothing else was created.
                var restriction = await db.MemoryRestrictions.SingleAsync();
                Assert.Equal(new[] { w.Sue }, restriction.EntityIds);
                AssertNoNewRestrictions(initial, await RowsAsync(db));
                // Aliases: "Maia" was on both (one left), "Solzão" moved, the old name became an alias.
                var aliases = (await db.MemoryEntityAliases.Where(a => a.EntityId == w.Sue).Select(a => a.NormalizedAlias).ToListAsync()).Order().ToArray();
                Assert.Equal(new[] { "MAIA", "SOL MAIA", "SOLZÃO" }, aliases);
                // Relations of every status are recreated on Sue with their evidence; Sol's own rows are gone.
                Assert.False(await db.MemoryRelations.AnyAsync(r => r.SubjectEntityId == w.Sol || r.ObjectEntityId == w.Sol));
                Assert.Equal(1, await db.MemoryRelations.CountAsync(r => r.Predicate == "CONHECE" && r.SubjectEntityId == w.Sue && r.Status == MemoryStatus.Active));
                var reused = await db.MemoryRelations.SingleAsync(r => r.Id == w.RDup);
                Assert.True(await db.MemoryRelationEvidences.AnyAsync(x => x.RelationId == reused.Id && x.MemoryId == w.E));
                Assert.True(await db.MemoryRelationEvidences.AnyAsync(x => x.RelationId == reused.Id && x.MemoryId == w.D));
                Assert.False(await db.MemoryRelations.AnyAsync(r => r.Predicate == "MORA_COM"));
                var forgotten = await db.MemoryRelations.SingleAsync(r => r.Predicate == "ADMIRA");
                Assert.Equal((w.Marlon, w.Sue, MemoryStatus.Forgotten), (forgotten.SubjectEntityId, forgotten.ObjectEntityId, forgotten.Status));
                var superseded = await db.MemoryRelations.SingleAsync(r => r.Predicate == "TRABALHA_COM" && r.Status == MemoryStatus.Superseded);
                var current = await db.MemoryRelations.SingleAsync(r => r.Predicate == "TRABALHA_COM" && r.Status == MemoryStatus.Active);
                Assert.Equal(current.Id, superseded.SupersededById);
                Assert.Equal(w.Sue, current.SubjectEntityId);
                // The hash of D and E follows the new participants.
                foreach (var claim in await db.MemoryRecords.Where(r => r.Id == w.D || r.Id == w.E).ToListAsync())
                    Assert.Equal(claim.ClaimIdentityHash, HashOf(claim, await db.MemoryParticipants.Where(p => p.ClaimId == claim.Id).ToListAsync()));
            }
            var jobs = await JobsAsync(env);
            Assert.Contains(jobs, j => j.Id == w.Sol && j.Operation == MemoryProjectionOperation.Delete && j.Target == MemoryProjectionTarget.Graph);
            Assert.Contains(jobs, j => j.Id == w.Sue && j.Operation == MemoryProjectionOperation.Upsert);
            Assert.Contains(jobs, j => j.Id == w.RActive && j.Operation == MemoryProjectionOperation.Delete);

            Assert.True((await RevertAsync(env, run)).GetProperty("committed").GetBoolean());
            AssertSameRows(initial, await RowsAsync(env.Db()));
        }
        finally { Clean(env); }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task MergeEntityRefusesOwnerRetiredMergedAndSelf()
    {
        var (env, w, _) = await StartEntitiesAsync();
        try
        {
            Assert.Contains("owner", (await RefusedAsync(env, Op("merge-entity", ("id", w.Owner.ToString()), ("into", w.Sue.ToString())))).Message);
            Assert.Contains("itself", (await RefusedAsync(env, Op("merge-entity", ("id", w.Sol.ToString()), ("into", w.Sol.ToString())))).Message);
            Assert.Contains("already merged", (await RefusedAsync(env, Op("merge-entity", ("id", w.Sue.ToString()), ("into", w.Soft.ToString())))).Message);
            await using (var db = env.Db())
            {
                await db.Database.ExecuteSqlRawAsync("UPDATE memory_entities SET \"RetiredAt\" = now() WHERE \"Id\" = {0}", w.Marlon);
            }
            Assert.Contains("retired", (await RefusedAsync(env, Op("merge-entity", ("id", w.Sue.ToString()), ("into", w.Marlon.ToString())))).Message);
        }
        finally { Clean(env); }
    }

    // ---- revert respects what came after ----

    [MemoryPostgresTests.PostgresFact]
    public async Task RevertDoesNotBringBackAClaimAboutSomeoneRestrictedAfterTheRun()
    {
        var (env, w, initial) = await StartAsync();
        try
        {
            var run = await ApplyAsync(env, Op("delete-claim", ("id", w.C.ToString())));
            await using (var db = env.Db())
            {
                db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.ForgetLimit, [w.Teo], null, Now, Now));
                await db.SaveChangesAsync();
            }
            var reverted = await RevertAsync(env, run);
            await using var check = env.Db();
            Assert.False(await check.MemoryRecords.AnyAsync(r => r.Id == w.C));
            Assert.Contains(reverted.GetProperty("kept").EnumerateArray(), k => k.GetProperty("Table").GetString() == "memory_records" &&
                k.GetProperty("Reason").GetString() == "restricted_after_run");
            Assert.False(await check.MemoryParticipants.AnyAsync(p => p.ClaimId == w.C));
            Assert.Equal(1, await check.MemoryRestrictions.CountAsync());
        }
        finally { Clean(env); }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RevertBringsBackWhatWasRestrictedBeforeTheRun()
    {
        var env = await OpenAsync();
        try
        {
            await using var db = env.Db();
            var w = await SeedAsync(db);
            db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotLearn, [w.Teo], null, null, Now));
            await db.SaveChangesAsync();
            var initial = await RowsAsync(db);
            var run = await ApplyAsync(env, Op("delete-claim", ("id", w.C.ToString())));
            Assert.True((await RevertAsync(env, run)).GetProperty("committed").GetBoolean());
            AssertSameRows(initial, await RowsAsync(env.Db()));
        }
        finally { Clean(env); }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RevertKeepsAClaimTheOwnerForgotAfterTheRun()
    {
        var (env, w, _) = await StartAsync();
        try
        {
            var run = await ApplyAsync(env, Op("create-claim", ("evidenceFrom", w.C.ToString()), ("content", "Teo gosta de bolo."),
                ("participants", new object[] { new { entity = w.Teo.ToString(), role = "sujeito" } })));
            Guid created;
            await using (var db = env.Db())
            {
                created = (await db.MemoryRecords.SingleAsync(r => r.Content == "Teo gosta de bolo.")).Id;
                await using var transaction = await db.Database.BeginTransactionAsync();
                await new MemoryClaimStore(db).EraseEntityAsync(w.Teo, Now.AddDays(1), default);
                await transaction.CommitAsync();
            }
            var reverted = await RevertAsync(env, run);
            await using var check = env.Db();
            var claim = await check.MemoryRecords.SingleAsync(r => r.Id == created);
            Assert.Equal(MemoryStatus.Forgotten, claim.Status);
            Assert.Equal("", claim.Content);
            Assert.Contains(reverted.GetProperty("kept").EnumerateArray(), k => k.GetProperty("Table").GetString() == "memory_records");
            Assert.True(await check.MemoryRestrictions.AnyAsync(r => r.Kind == MemoryRestrictionKind.ForgetLimit && r.EntityIds.Contains(w.Teo)));
        }
        finally { Clean(env); }
    }

    // ---- recover: Reverted, Interrupted, Inconsistent, and an id from another server ----

    private static async Task<List<LedgerCheck>> ClassifyAsync(Env env)
    {
        await using var db = env.Db();
        return (await LedgerRecovery.ClassifyAsync(db, env.State, writeMissingDone: false, default)).ToList();
    }

    private static void ChangeIdentity(Env env, string run, string? system)
    {
        var path = LedgerStore.LedgerPath(env.State, run, 1);
        var text = File.ReadAllText(path);
        File.WriteAllText(path, system is null ? Regex.Replace(text, "\"Context\":\\{[^}]*\\}", "\"Context\":null")
            : Regex.Replace(text, "\"SystemIdentifier\":\"[0-9]+\"", $"\"SystemIdentifier\":\"{system}\""));
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task LedgerRecordsTheServerAndAForeignIdIsNotTrusted()
    {
        var (env, w, _) = await StartAsync();
        try
        {
            var run = await ApplyAsync(env, Op("rename-entity", ("id", w.Teo.ToString()), ("name", "Teo Prata")));
            var context = LedgerStore.Read(LedgerStore.LedgerPath(env.State, run, 1)).Context!;
            await using var db = env.Db();
            var identity = await LedgerIdentity.ReadAsync(await OpenConnectionAsync(db), default);
            Assert.Equal(identity.SystemIdentifier, context.SystemIdentifier);
            Assert.Equal(identity.DatabaseOid, context.DatabaseOid);
            Assert.False(string.IsNullOrEmpty(context.SystemIdentifier));
            Assert.Contains("pg_xact_status", (await ClassifyAsync(env)).Single().Reason);

            ChangeIdentity(env, run, "1234");
            var foreign = (await ClassifyAsync(env)).Single();
            Assert.Equal(LedgerState.Confirmed, foreign.State);
            Assert.Contains("after images", foreign.Reason);
            ChangeIdentity(env, run, null);
            Assert.Contains("after images", (await ClassifyAsync(env)).Single().Reason);
        }
        finally { Clean(env); }
    }

    private static async Task<System.Data.Common.DbConnection> OpenConnectionAsync(AegisDbContext db)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
        return connection;
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RevertedRunIsReportedAndCannotBeRevertedTwice()
    {
        var (env, w, _) = await StartAsync();
        try
        {
            var run = await ApplyAsync(env, Op("retype-entity", ("id", w.Teo.ToString()), ("type", "Pet")));
            await RevertAsync(env, run);
            var checks = await ClassifyAsync(env);
            Assert.Equal(LedgerState.Reverted, checks.Single(c => c.Run == run).State);
            Assert.Equal(LedgerState.Confirmed, checks.Single(c => c.Kind == "revert").State);
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(env, "revert", run));
        }
        finally { Clean(env); }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task InterruptedRunIsIgnoredAndCannotBeReverted()
    {
        var (env, w, initial) = await StartAsync();
        try
        {
            var ops = MemoryEdit.ParseOps(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                ops = new[] { Op("merge-claim", ("id", w.A.ToString()), ("into", w.B.ToString())) },
            })));
            await using (var db = env.Db())
                await Assert.ThrowsAsync<SimulatedCrashException>(() => MemoryEdit.RunAsync(db, env.State, "crashed", ops, false, new FixedClock(), null, default,
                    LedgerFailPoint.AfterPreparedBeforeCommit));
            var check = (await ClassifyAsync(env)).Single();
            Assert.Equal(LedgerState.Interrupted, check.State);
            AssertSameRows(initial, await RowsAsync(env.Db()));
            var (code, output) = await RunAsync(env, "recover");
            Assert.Equal(0, code);
            Assert.Contains("Interrupted", output);
            Assert.False(File.Exists(LedgerStore.DonePath(env.State, "crashed", 1)));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(env, "revert", "crashed"));
            Assert.Contains("não confirmada", error.Message);
        }
        finally { Clean(env); }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RowsThatMatchNeitherImageAreInconsistentAndStopRecover()
    {
        var (env, w, _) = await StartAsync();
        try
        {
            var run = await ApplyAsync(env, Op("rename-entity", ("id", w.Teo.ToString()), ("name", "Teo Prata")));
            // Another server's id plus a row that was changed behind the ledger.
            ChangeIdentity(env, run, "1234");
            await using (var db = env.Db())
                await db.Database.ExecuteSqlRawAsync("UPDATE memory_entities SET \"CanonicalName\" = 'Teo Ouro' WHERE \"Id\" = {0}", w.Teo);
            // The done marker proves the commit: the change came later. Without it, only a person can decide.
            Assert.Equal(LedgerState.Confirmed, (await ClassifyAsync(env)).Single().State);
            File.Delete(LedgerStore.DonePath(env.State, run, 1));
            Assert.Equal(LedgerState.Inconsistent, (await ClassifyAsync(env)).Single().State);
            var (code, output) = await RunAsync(env, "recover");
            Assert.Equal(1, code);
            Assert.Contains("Inconsistent", output);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(env, "revert", run));
            Assert.Contains("não confirmada", error.Message);
        }
        finally { Clean(env); }
    }
}
