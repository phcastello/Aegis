// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.MemoryAdmin;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Idempotency cases 11 and 12, revert of a whole import, status and ask. Fictional names only.
public sealed class StagingScenarioTests
{
    private static readonly DateTimeOffset Now = StagingTestKit.Now;
    private const string NewMarina = "{\"entities\":{\"e-marina\":\"new\"},\"claims\":{},\"aliases\":[\"e-marina|Mari\"]}";

    private static List<(string Table, object Row)> Basic(params (string Id, string Content)[] claims)
    {
        var rows = StagingTestKit.WithOwner([StagingTestKit.Entity("e-marina", "Marina Costa")]);
        foreach (var (id, content) in claims) rows.AddRange(StagingTestKit.Claim(id, content));
        return rows;
    }

    private static async Task<Guid> LocalClaimAsync(StagingTestKit kit, string content)
    {
        await using var db = StagingTestKit.Open(kit.Schema);
        var record = new MemoryRecord(content, null, null, Now, new(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        await new MemoryClaimStore(db).CreateClaimAsync(record,
            [new(record.Id, kit.OwnerId, "sujeito", null, null, null, MemoryParticipantLink.Resolved, Now)], Now, default);
        db.MemoryEvidences.Add(new MemoryEvidence(record.Id, MemorySourceKind.UserStatement, null, null, Now.AddYears(-1), Now));
        await db.SaveChangesAsync();
        return record.Id;
    }

    private static async Task<JsonElement> ImportWithProviderAsync(StagingTestKit kit, string provider, string batch, string decisions)
    {
        await kit.CliAsync("import", batch, "--provider", provider, "--decisions", decisions);
        return await kit.CliAsync("import", batch, "--provider", provider, "--decisions", decisions, "--apply");
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task TemporalRevisionAndOtherProvidersAndOwnersNeverCollideOrComeBack()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var batch = kit.WriteBatch("b1", Basic(("c1", "Luís mora em Recife."), ("c2", "Luís toca violino.")));
        var decisions = kit.WriteDecisions(NewMarina);
        var first = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(2, StagingTestKit.Count(first, "created"));

        // 11: a temporal revision makes a new version; the batch finds the lineage and neither recreates nor reactivates the old one.
        var c1 = kit.ClaimId("c1");
        await kit.EditAsync($"{{\"name\":\"rev\",\"ops\":[{{\"op\":\"rewrite-claim\",\"id\":\"{c1}\",\"kind\":\"Revision\"," +
            "\"content\":\"Luís morava em Recife.\",\"validUntil\":\"2026-01-01T00:00:00Z\",\"reason\":\"moved\"}]}");
        var before = await kit.RowsAsync();
        var again = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(2, StagingTestKit.Count(again, "already_imported"));
        Assert.Equal(0, StagingTestKit.Count(again, "created"));
        Assert.Equal(0, StagingTestKit.Count(again, "evidence_created"));
        Assert.Equal(before, await kit.RowsAsync());
        await using (var db = StagingTestKit.Open(kit.Schema))
        {
            Assert.Equal(1, await db.MemoryRecords.CountAsync(r => r.Status == MemoryStatus.Active && r.Content == "Luís morava em Recife."));
            Assert.Equal(0, await db.MemoryRecords.CountAsync(r => r.Status == MemoryStatus.Active && r.Content == "Luís mora em Recife."));
        }

        // 12a: another provider has its own ids and its own provenance file; the same text is a new claim of that provider.
        var batch2 = kit.WriteBatch("b2", StagingTestKit.WithOwner(StagingTestKit.Claim("c1", "Luís prefere chá verde."), StagingTestKit.Claim("c2", "Luís joga xadrez.")));
        var other = await ImportWithProviderAsync(kit, "second-source", batch2, decisions);
        Assert.Equal(2, StagingTestKit.Count(other, "created"));
        Assert.Equal(0, StagingTestKit.Count(other, "already_imported"));
        Assert.NotEqual(StagingImport.NameGuid("aegis-staging", kit.OwnerId.ToString("N"), "second-source", "claim", "c1"), c1);
        Assert.True(File.Exists(ProvenanceStore.FilePath(kit.State, kit.OwnerId, "second-source")));
        // ... and each provider is idempotent by itself.
        var otherAgain = await ImportWithProviderAsync(kit, "second-source", batch2, decisions);
        Assert.Equal(2, StagingTestKit.Count(otherAgain, "already_imported"));

        // 12b: another owner never collides with this one, with the same provider and the same external ids.
        await using var kit2 = await StagingTestKit.CreateAsync();
        Assert.NotEqual(kit.OwnerId, kit2.OwnerId);
        Assert.NotEqual(kit.ClaimId("c1"), kit2.ClaimId("c1"));
        var second = await kit2.DryThenApplyAsync(kit2.WriteBatch("b1", Basic(("c1", "Luís mora em Recife."), ("c2", "Luís toca violino."))), kit2.WriteDecisions(NewMarina));
        Assert.Equal(2, StagingTestKit.Count(second, "created"));
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RevertOfAWholeImportBringsBackTheExactInitialRowsAndAllowsTheSameBatchAgain()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var local = await LocalClaimAsync(kit, "Luís mora em Recife.");
        var initial = await kit.RowsAsync();

        // 130 claims so that two ledger blocks exist; entities, an approved alias, a relation, a link and a reinforcement.
        var rows = Basic(("c1", "Luís conhece Marina Costa."), ("c2", "Luís conhece melhor Marina Costa."));
        rows.Add(StagingTestKit.Participant("c1", "e-marina"));
        rows.Add(("relation", new { claim_id = "c1", subject = "e-owner", predicate = "conhece", @object = "e-marina" }));
        rows.Add(("alias", new { entity_id = "e-marina", surface = "Mari", scope = (string?)null, evidence_claim = "c1" }));
        rows.Add(("link", new { newer = "c2", effect = "Refines", older = "c1" }));
        rows.AddRange(StagingTestKit.Claim("r1", "Luís mora em Recife."));
        for (var i = 1; i <= 128; i++) rows.AddRange(StagingTestKit.Claim("n" + i, $"Luís prefere a opção número {i}."));
        var batch = kit.WriteBatch("b1", rows);
        var decisions = kit.WriteDecisions($"{{\"entities\":{{\"e-marina\":\"new\"}},\"aliases\":[\"e-marina|Mari\"],\"claims\":{{" +
            $"\"r1\":{{\"action\":\"reinforce\",\"target\":\"{local}\"}}}}}}");

        var dry = await kit.ImportAsync(batch, decisions, apply: false);
        var applied = await kit.ImportAsync(batch, decisions, apply: true);
        // Dry run over several blocks says the same as the real run, count by count (the dry run has no run id).
        Assert.Equal(dry.GetProperty("counts").GetRawText(), applied.GetProperty("counts").GetRawText());
        var run = applied.GetProperty("run").GetString()!;
        Assert.True(Directory.GetFiles(Path.Combine(kit.State, "runs", run), "ledger-*.json").Length >= 2);
        Assert.NotEqual(initial, await kit.RowsAsync());
        await FinishQueueAsync(kit);

        var revert = await kit.RevertAsync(run);
        Assert.True(revert.GetProperty("committed").GetBoolean());
        Assert.True(revert.GetProperty("kept").GetArrayLength() == 0, revert.GetProperty("kept").GetRawText());
        Assert.Equal(initial, await kit.RowsAsync());

        // The batch can go in again and reaches the same counts as the first time.
        var second = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(applied.GetProperty("counts").GetProperty("created").GetInt32(), StagingTestKit.Count(second, "created"));
        Assert.Equal(0, StagingTestKit.Count(second, "already_imported"));
        // Every imported row waits for its projection again, although the workers had finished the first time.
        await using (var db = StagingTestKit.Open(kit.Schema))
            Assert.Equal(130, await db.MemoryProjectionJobs.CountAsync(j => j.ProjectionTarget == MemoryProjectionTarget.Semantic
                && j.Operation == MemoryProjectionOperation.Upsert && j.Status == MemoryProjectionStatus.Pending
                && db.MemoryRecords.Any(r => r.Id == j.AggregateId && r.Id != local)));

        // The import after a revert is remembered like any other one, and can be undone like any other one.
        await FinishQueueAsync(kit);
        var third = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(0, StagingTestKit.Count(third, "created"));
        Assert.Equal(StagingTestKit.Count(second, "created"), StagingTestKit.Count(third, "already_imported") - 1);
        var undone = await kit.RevertAsync(second.GetProperty("run").GetString()!);
        Assert.Equal(0, undone.GetProperty("kept").GetArrayLength());
        Assert.Equal(initial, await kit.RowsAsync());
    }

    // The backup restored on another server: PostgreSQL there knows nothing about the transactions of the ledgers.
    [MemoryPostgresTests.PostgresFact]
    public async Task HistoryOfRunsStaysReadableWhenTheMemoryIsRestoredOnAnotherServer()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var batch = kit.WriteBatch("b1", Basic(("c1", "Luís prefere chá verde."), ("c2", "Luís toca violino.")));
        var decisions = kit.WriteDecisions(NewMarina);
        var first = (await kit.DryThenApplyAsync(batch, decisions)).GetProperty("run").GetString()!;
        ForgetServer(kit);
        await kit.RevertAsync(first);
        ForgetServer(kit);
        var second = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(2, StagingTestKit.Count(second, "created"));
        ForgetServer(kit);

        var states = (await kit.CliAsync("status")).GetProperty("runs").EnumerateArray()
            .Select(r => (Run: r.GetProperty("Run").GetString()!, State: r.GetProperty("State").GetString())).ToList();
        Assert.All(states, s => Assert.Equal(s.Run == first ? "Reverted" : "Confirmed", s.State));
        Assert.Contains(states, s => s.Run == second.GetProperty("run").GetString()!);

        // The memory of an older backup beside the ledgers of a newer one is still refused.
        await using (var db = StagingTestKit.Open(kit.Schema))
        {
            await db.MemoryParticipants.ExecuteDeleteAsync();
            await db.MemoryEvidences.ExecuteDeleteAsync();
            await db.MemoryRecords.ExecuteDeleteAsync();
            await db.MemoryEntityAliases.ExecuteDeleteAsync();
            await db.MemoryEntities.ExecuteDeleteAsync();
        }
        Directory.Delete(Path.Combine(kit.State, "runs", first), true);
        foreach (var run in Directory.GetDirectories(Path.Combine(kit.State, "runs")).Where(d => !d.EndsWith(second.GetProperty("run").GetString()!)))
            Directory.Delete(run, true);
        Assert.Equal("Inconsistent", (await kit.CliAsync("status")).GetProperty("runs").EnumerateArray().First().GetProperty("State").GetString());
    }

    private static void ForgetServer(StagingTestKit kit)
    {
        foreach (var path in Directory.GetFiles(Path.Combine(kit.State, "runs"), "ledger-*.json", SearchOption.AllDirectories))
            File.WriteAllText(path, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(path), "\"SystemIdentifier\":\\s*\"[^\"]*\"", "\"SystemIdentifier\":\"other\""));
    }

    // What the workers do after a run: every job ends, with the columns they write.
    private static async Task FinishQueueAsync(StagingTestKit kit)
    {
        await using var db = StagingTestKit.Open(kit.Schema);
        await db.Database.ExecuteSqlRawAsync("UPDATE memory_projection_jobs SET \"Status\" = 'Completed', \"Attempt\" = 1, \"CompletedAt\" = now(), \"UpdatedAt\" = now()");
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RevertNeverPutsAnOldVersionBesideANewerOneThatStays()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var local = await LocalClaimAsync(kit, "Luís mora em Recife.");
        var edit = await kit.EditAsync($"{{\"name\":\"fix\",\"ops\":[{{\"op\":\"rewrite-claim\",\"id\":\"{local}\",\"kind\":\"Correction\"," +
            "\"content\":\"Luís mora em Olinda.\",\"reason\":\"fix\"}]}");
        await using (var db = StagingTestKit.Open(kit.Schema))
            await db.Database.ExecuteSqlRawAsync("UPDATE memory_records SET \"LastConfirmedAt\" = now() WHERE \"Status\" = 'Active'");

        var revert = await kit.RevertAsync(edit.GetProperty("run").GetString()!);

        Assert.Contains(revert.GetProperty("kept").EnumerateArray(), k => k.GetProperty("Reason").GetString() == "newer_version_kept");
        await using var check = StagingTestKit.Open(kit.Schema);
        Assert.Equal("Luís mora em Olinda.", (await check.MemoryRecords.SingleAsync(r => r.Status == MemoryStatus.Active)).Content);
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RevertOfAnImportKeepsLaterWorkAndDoesNotBringBackWhatWasForgotten()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var three = Basic(("c1", "Luís conhece Marina Costa."), ("c2", "Luís toca violino."), ("c3", "Luís prefere chá verde."));
        three.Add(StagingTestKit.Participant("c1", "e-marina"));
        var batch = kit.WriteBatch("b1", three);
        var decisions = kit.WriteDecisions(NewMarina);
        var applied = await kit.DryThenApplyAsync(batch, decisions);
        var run = applied.GetProperty("run").GetString()!;
        var c1 = kit.ClaimId("c1");
        var c2 = kit.ClaimId("c2");
        var c3 = kit.ClaimId("c3");

        // Later work: c1 corrected by maintenance, c2 forgotten by the owner, a new alias for the imported entity.
        await kit.EditAsync($"{{\"name\":\"fix\",\"ops\":[{{\"op\":\"rewrite-claim\",\"id\":\"{c1}\",\"kind\":\"Correction\"," +
            "\"content\":\"Luís conhece Marina Costa há anos.\",\"reason\":\"fix\"}]}");
        Guid marina;
        await using (var db = StagingTestKit.Open(kit.Schema))
        {
            await new MemoryClaimStore(db).EraseLineageAsync(c2, MemoryForgetReason.OwnerRequest, Now, default);
            marina = (await db.MemoryEntities.FirstAsync(e => e.CanonicalName == "Marina Costa")).Id;
        }
        await kit.EditAsync($"{{\"name\":\"alias\",\"ops\":[{{\"op\":\"add-alias\",\"entity\":\"{marina}\",\"alias\":\"Marininha\",\"reason\":\"later\"}}]}}");

        var revert = await kit.RevertAsync(run);
        Assert.True(revert.GetProperty("committed").GetBoolean());
        var kept = revert.GetProperty("kept").EnumerateArray().Select(k => k.GetProperty("Table").GetString() + ":" + k.GetProperty("Reason").GetString()).ToList();
        Assert.NotEmpty(kept);

        await using var check = StagingTestKit.Open(kit.Schema);
        // c3 had no later work: gone. c2 was forgotten: its row stays forgotten, with no text and no restored copy.
        Assert.False(await check.MemoryRecords.AnyAsync(r => r.Id == c3));
        var forgotten = await check.MemoryRecords.SingleAsync(r => r.Id == c2);
        Assert.NotNull(forgotten.ForgottenAt);
        Assert.DoesNotContain("violino", forgotten.Content ?? "");
        Assert.Equal(0, await check.MemoryRecords.CountAsync(r => r.Content.Contains("violino")));
        // The restriction written by the forgetting is still there.
        Assert.True(await check.MemoryRestrictions.AnyAsync());
        // The corrected version of c1 and the entity with the later alias survive, with what they need (no orphans).
        Assert.True(await check.MemoryRecords.AnyAsync(r => r.Content == "Luís conhece Marina Costa há anos." && r.Status == MemoryStatus.Active));
        Assert.True(await check.MemoryEntities.AnyAsync(e => e.Id == marina));
        Assert.True(await check.MemoryEntityAliases.AnyAsync(a => a.NormalizedAlias == "MARININHA"));
        Assert.False(await check.MemoryParticipants.AnyAsync(p => !check.MemoryRecords.Any(r => r.Id == p.ClaimId)));
        Assert.False(await check.MemoryEvidences.AnyAsync(e => !check.MemoryRecords.Any(r => r.Id == e.MemoryId)));
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task StatusListsEveryRunWithItsStateAndTheFingerprint()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var batch = kit.WriteBatch("b1", Basic(("c1", "Luís prefere chá verde.")));
        var decisions = kit.WriteDecisions(NewMarina);
        var run = (await kit.DryThenApplyAsync(batch, decisions)).GetProperty("run").GetString()!;

        var status = await kit.CliAsync("status");
        Assert.Contains(status.GetProperty("runs").EnumerateArray(), r => r.GetProperty("Run").GetString() == run && r.GetProperty("State").GetString() == "Confirmed");
        Assert.StartsWith("1:", status.GetProperty("fingerprint").GetProperty("memory_records").GetString());
        Assert.DoesNotContain("chá", status.GetRawText());

        await kit.RevertAsync(run);
        var after = await kit.CliAsync("status");
        Assert.Contains(after.GetProperty("runs").EnumerateArray(), r => r.GetProperty("Run").GetString() == run && r.GetProperty("State").GetString() == "Reverted");
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task AskReadsStdinReportsSemanticOffAndShowsTextsOnlyWhenAsked()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var rows = Basic(("c1", "Luís conhece Marina Costa."), ("c2", "Luís toca violino."));
        rows.Add(StagingTestKit.Participant("c1", "e-marina"));
        await kit.DryThenApplyAsync(kit.WriteBatch("b1", rows), kit.WriteDecisions(NewMarina));
        var before = await kit.RowsAsync();

        var question = "{\"text\":\"Quem é Marina Costa?\"}\n{\"text\":\"O que o Luís toca?\"}\n";
        var quiet = await kit.CliWithInputAsync(question, "ask", "--repeat", "3");
        Assert.Equal("off", quiet.GetProperty("semantic").GetString());
        Assert.Equal(2, quiet.GetProperty("questions").GetInt32());
        Assert.Equal(6, quiet.GetProperty("runs").GetInt32());
        Assert.True(quiet.GetProperty("p95_ms").GetDouble() >= quiet.GetProperty("p50_ms").GetDouble());
        Assert.Equal("found", quiet.GetProperty("results")[0].GetProperty("status").GetString());
        Assert.True(quiet.GetProperty("results")[0].GetProperty("count").GetInt32() > 0);
        Assert.DoesNotContain("violino", quiet.GetRawText());
        Assert.DoesNotContain("Marina", quiet.GetRawText());

        var shown = await kit.CliWithInputAsync(question, "ask", "--show");
        Assert.Contains("Marina", shown.GetProperty("results")[0].GetProperty("lines").EnumerateArray().First().GetString());

        var owner = await kit.CliWithInputAsync("{\"text\":\"o que sabe de mim?\"}\n", "ask", "--about-owner", "--show");
        Assert.Contains("violino", owner.GetRawText());
        Assert.Equal(before, await kit.RowsAsync());
    }
}
