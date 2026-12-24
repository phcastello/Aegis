// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.MemoryAdmin;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Provenance, identity and idempotency of the staging import. Fictional names only.
public sealed class StagingProvenanceTests
{
    private static readonly DateTimeOffset Now = StagingTestKit.Now;
    private const string NewMarina = "{\"entities\":{\"e-marina\":\"new\"},\"claims\":{},\"aliases\":[]}";

    private static List<(string Table, object Row)> Basic(params (string Id, string Content)[] claims)
    {
        var rows = StagingTestKit.WithOwner([StagingTestKit.Entity("e-marina", "Marina Costa")]);
        foreach (var (id, content) in claims) rows.AddRange(StagingTestKit.Claim(id, content));
        return rows;
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task ProvenanceFileIsWrittenCheckedAndTracedAndALostFileRefusesApply()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var rows = Basic(("c1", "Luís contou que ele e Marina começaram a tocar violino juntos."));
        rows.Add(StagingTestKit.Participant("c1", "e-marina"));
        rows.AddRange(StagingTestKit.Claim("c2", "Luís pergunta sobre o chá.", area: StagingTestKit.StudyArea));
        var batch = kit.WriteBatch("b1", rows);
        var decisions = kit.WriteDecisions(NewMarina);

        var applied = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(1, StagingTestKit.Count(applied, "created"));
        Assert.Equal(1, StagingTestKit.Count(applied, "held:behaviour_observation"));
        Assert.True(StagingTestKit.Count(applied, "jobs:graph") > 0 && StagingTestKit.Count(applied, "jobs:semantic") > 0);

        // Format, owner and provider in the header; a .sha256 that matches; private permissions.
        var lines = File.ReadAllLines(kit.ProvenanceFile);
        var header = JsonDocument.Parse(lines[0]).RootElement;
        Assert.Equal("aegis-provenance-1", header.GetProperty("format").GetString());
        Assert.Equal(StagingTestKit.Provider, header.GetProperty("provider").GetString());
        var shaFile = Path.ChangeExtension(kit.ProvenanceFile, ".sha256");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(kit.ProvenanceFile))).ToLowerInvariant(), File.ReadAllText(shaFile).Trim());
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(kit.ProvenanceFile));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(kit.ProvenanceFile)!));
        }

        // One line per fact: claim, evidence, entity, also for the held claim.
        var claimLines = kit.ProvenanceLines("claim");
        Assert.Contains(claimLines, l => l.GetProperty("ext").GetString() == "c1" && l.GetProperty("outcome").GetString() == "created" &&
            l.GetProperty("id").GetString() == kit.ClaimId("c1").ToString() && l.GetProperty("sha").GetString()!.Length == 64);
        Assert.Contains(claimLines, l => l.GetProperty("ext").GetString() == "c2" && l.GetProperty("outcome").GetString() == "held" &&
            l.GetProperty("reason").GetString() == "behaviour_observation" && l.GetProperty("id").ValueKind == JsonValueKind.Null);
        Assert.Contains(kit.ProvenanceLines("evidence"), l => l.GetProperty("claim").GetString() == "c1" && l.GetProperty("outcome").GetString() == "created" &&
            l.GetProperty("message").GetString() == "m-c1" && l.GetProperty("id").ValueKind == JsonValueKind.String);
        Assert.Contains(kit.ProvenanceLines("entity"), l => l.GetProperty("ext").GetString() == "e-marina" && l.GetProperty("outcome").GetString() == "created");

        var trace = await kit.CliAsync("trace", kit.ClaimId("c1").ToString()[..12]);
        var traced = trace.GetProperty("claims").EnumerateArray().Single();
        Assert.Equal("c1", traced.GetProperty("ext").GetString());
        Assert.Equal("m-c1", traced.GetProperty("evidence")[0].GetProperty("message").GetString());
        Assert.DoesNotContain("violino", trace.GetRawText());

        // The file changed by a hand: refused before any read.
        var original = File.ReadAllBytes(kit.ProvenanceFile);
        File.AppendAllText(kit.ProvenanceFile, " ");
        await Assert.ThrowsAsync<AdminRefusedException>(() => kit.ImportAsync(batch, decisions, apply: false));
        File.WriteAllBytes(kit.ProvenanceFile, original);

        // The file lost: the rows are there but nobody knows where they came from. Apply refuses and writes nothing.
        Directory.Delete(Path.GetDirectoryName(kit.ProvenanceFile)!, recursive: true);
        foreach (var blockFile in Directory.GetFiles(kit.State, "provenance-*.json", SearchOption.AllDirectories)) File.Delete(blockFile);
        var before = await kit.CountsAsync();
        var dry = await kit.ImportAsync(batch, decisions, apply: false);
        Assert.True(StagingTestKit.Count(dry, "provenance_missing") > 0);
        await Assert.ThrowsAsync<AdminRefusedException>(() => kit.ImportAsync(batch, decisions, apply: true));
        Assert.Equal(before, await kit.CountsAsync());
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task NothingComesBackAfterCorrectionForgettingMergeRenameDeletionOrAnEndedRelation()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var rows = Basic(("c1", "Luís prefere chá verde."), ("c2", "Luís toca violino."), ("c3", "Luís mora em Recife."), ("c4", "Luís conhece Marina."));
        rows.Add(StagingTestKit.Participant("c4", "e-marina"));
        rows.Add(("relation", new { claim_id = "c4", subject = "e-owner", predicate = "conhece", @object = "e-marina" }));
        var batch = kit.WriteBatch("b1", rows);
        var decisions = kit.WriteDecisions(NewMarina);
        var first = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(4, StagingTestKit.Count(first, "created"));
        Assert.Equal(1, StagingTestKit.Count(first, "relations_created"));
        var run = first.GetProperty("run").GetString()!;

        // 2: corrected by maintenance (new version). 3: forgotten. Maintenance delete. 5: renamed. 4: merged. 6: relation ended.
        var c1 = kit.ClaimId("c1");
        var c3 = kit.ClaimId("c3");
        var c2 = kit.ClaimId("c2");
        var edit = await kit.EditAsync($"{{\"name\":\"fix\",\"ops\":[" +
            $"{{\"op\":\"rewrite-claim\",\"id\":\"{c1}\",\"kind\":\"Correction\",\"content\":\"Luís prefere chá preto.\",\"reason\":\"fix\"}}," +
            $"{{\"op\":\"delete-claim\",\"id\":\"{c3}\",\"reason\":\"not a memory\"}}," +
            "{\"op\":\"rename-entity\",\"id\":\"" + await EntityIdAsync(kit, "Marina Costa") + "\",\"name\":\"Marina C.\",\"reason\":\"fix\"}]}");
        Assert.True(edit.GetProperty("committed").GetBoolean());
        await using (var db = StagingTestKit.Open(kit.Schema))
        {
            var store = new MemoryClaimStore(db);
            await store.EraseLineageAsync(c2, MemoryForgetReason.OwnerRequest, Now, default);
            var marina = await db.MemoryEntities.FirstAsync(e => e.CanonicalName == "Marina C.");
            var other = new MemoryEntity("Marina Duarte", "Person", Now);
            db.MemoryEntities.Add(other);
            await db.SaveChangesAsync();
            await store.MergeEntitiesAsync(marina.Id, other.Id, Now, default);
            var relation = await db.MemoryRelations.SingleAsync();
            relation.CloseValidity(Now, Now);
            await db.SaveChangesAsync();
        }
        var before = await kit.CountsAsync();

        // The provenance file learned the maintenance: the correction and the deletion are in the trace.
        var traced = (await kit.CliAsync("trace", c1.ToString()[..10])).GetProperty("claims").EnumerateArray().Single();
        Assert.Equal("rewritten", traced.GetProperty("remaps")[0].GetProperty("reason").GetString());
        var deleted = (await kit.CliAsync("trace", c3.ToString()[..10])).GetProperty("claims").EnumerateArray().Single();
        Assert.Equal("deleted", deleted.GetProperty("remaps")[0].GetProperty("reason").GetString());

        var again = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(4, StagingTestKit.Count(again, "already_imported"));
        Assert.Equal(0, StagingTestKit.Count(again, "created"));
        Assert.Equal(0, StagingTestKit.Count(again, "evidence_created"));
        Assert.Equal(before, await kit.CountsAsync());
        _ = run;
    }

    private static async Task<Guid> EntityIdAsync(StagingTestKit kit, string name)
    {
        await using var db = StagingTestKit.Open(kit.Schema);
        return (await db.MemoryEntities.FirstAsync(e => e.CanonicalName == name)).Id;
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task SameIdWithOtherContentIsAConflictAndNewEvidenceIsAddedOnlyAfterTheChecks()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var rows = Basic(("c1", "Luís prefere chá verde."));
        rows.Add(StagingTestKit.Participant("c1", "e-marina"));
        var decisions = kit.WriteDecisions(NewMarina);
        await kit.DryThenApplyAsync(kit.WriteBatch("b1", rows), decisions);
        var claimId = kit.ClaimId("c1");

        // The same claim again with one more statement: the evidence is added once, and LastConfirmedAt moves forward.
        var later = StagingTestKit.BaseTime + 30 * 86400;
        var withMore = Basic(("c1", "Luís prefere chá verde."));
        withMore.Add(StagingTestKit.Participant("c1", "e-marina"));
        withMore.Add(StagingTestKit.Source("c1", "s-c1b", "m-c1-later", later));
        withMore.Add(StagingTestKit.Evidence("c1", "s-c1b"));
        var batch2 = kit.WriteBatch("b2", withMore);
        var second = await kit.DryThenApplyAsync(batch2, decisions);
        Assert.Equal(1, StagingTestKit.Count(second, "already_imported"));
        Assert.Equal(1, StagingTestKit.Count(second, "evidence_created"));
        var third = await kit.DryThenApplyAsync(batch2, decisions);
        Assert.Equal(0, StagingTestKit.Count(third, "evidence_created"));
        await using (var db = StagingTestKit.Open(kit.Schema))
        {
            Assert.Equal(2, await db.MemoryEvidences.CountAsync(e => e.MemoryId == claimId));
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(later), (await db.MemoryRecords.FirstAsync(r => r.Id == claimId)).LastConfirmedAt);
        }

        // Other content under the same id: reported, not written, no evidence either.
        var other = Basic(("c1", "Luís prefere café."));
        other.Add(StagingTestKit.Participant("c1", "e-marina"));
        other.Add(StagingTestKit.Source("c1", "s-c1c", "m-c1-other", later + 86400));
        other.Add(StagingTestKit.Evidence("c1", "s-c1c"));
        var conflict = await kit.DryThenApplyAsync(kit.WriteBatch("b3", other), decisions);
        Assert.Equal(1, StagingTestKit.Count(conflict, "conflict"));
        Assert.Equal(0, StagingTestKit.Count(conflict, "already_imported"));
        Assert.Equal(0, StagingTestKit.Count(conflict, "evidence_created"));

        // A restriction written later blocks a statement from before its limit; one after the limit is still taken.
        var limit = DateTimeOffset.FromUnixTimeSeconds(StagingTestKit.BaseTime + 40 * 86400);
        await using (var db = StagingTestKit.Open(kit.Schema))
        {
            var marina = await db.MemoryEntities.FirstAsync(e => e.CanonicalName == "Marina Costa");
            db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.ForgetLimit, [marina.Id], null, limit, Now));
            await db.SaveChangesAsync();
        }
        var blocked = Basic(("c1", "Luís prefere chá verde."));
        blocked.Add(StagingTestKit.Participant("c1", "e-marina"));
        blocked.Add(StagingTestKit.Source("c1", "s-c1d", "m-c1-old", StagingTestKit.BaseTime + 35 * 86400));
        blocked.Add(StagingTestKit.Evidence("c1", "s-c1d"));
        var stopped = await kit.DryThenApplyAsync(kit.WriteBatch("b4", blocked), decisions);
        Assert.Equal(1, StagingTestKit.Count(stopped, "refused:restricted"));
        Assert.Equal(0, StagingTestKit.Count(stopped, "evidence_created"));
        var open = Basic(("c1", "Luís prefere chá verde."));
        open.Add(StagingTestKit.Participant("c1", "e-marina"));
        open.Add(StagingTestKit.Source("c1", "s-c1e", "m-c1-new", StagingTestKit.BaseTime + 50 * 86400));
        open.Add(StagingTestKit.Evidence("c1", "s-c1e"));
        var taken = await kit.DryThenApplyAsync(kit.WriteBatch("b5", open), decisions);
        Assert.Equal(1, StagingTestKit.Count(taken, "evidence_created"));
        // The blocked statement was never attached, and a later run does not attach it either.
        await using var check = StagingTestKit.Open(kit.Schema);
        Assert.Equal(3, await check.MemoryEvidences.CountAsync(e => e.MemoryId == claimId));
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task InterruptionAfterTheCommitContinuesWithoutRepeatingAndBeforeTheCommitDoesNotLeaveRows()
    {
        foreach (var point in new[] { LedgerFailPoint.AfterCommitBeforeDone, LedgerFailPoint.AfterPreparedBeforeCommit })
        {
            await using var kit = await StagingTestKit.CreateAsync();
            var claims = Enumerable.Range(1, 130).Select(i => ("c" + i, $"Luís prefere a opção número {i}.")).ToArray();
            var rows = StagingTestKit.WithOwner();
            foreach (var (id, content) in claims) rows.AddRange(StagingTestKit.Claim(id, content));
            var batch = kit.WriteBatch("b1", rows);
            var decisions = kit.WriteDecisions(StagingTestKit.NoDecisions);
            await kit.ImportAsync(batch, decisions, apply: false);

            await using (var db = StagingTestKit.Open(kit.Schema))
            {
                var input = new StagingInput(batch, StagingTestKit.Provider, decisions, null, FailAtBlock: 2, FailPoint: point,
                    InputHash: DryRunGuard.InputHash("import", File.ReadAllBytes(Path.Combine(batch, "lote.jsonl")),
                        File.ReadAllBytes(Path.Combine(batch, "manifesto.json")), File.ReadAllBytes(decisions),
                        Encoding.UTF8.GetBytes(StagingTestKit.Provider), Array.Empty<byte>()));
                await Assert.ThrowsAsync<SimulatedCrashException>(() => StagingImport.RunAsync(db, kit.State, input, "crashed", false,
                    TimeProvider.System, null, default));
            }
            var expectedAfterCrash = point == LedgerFailPoint.AfterCommitBeforeDone ? 130 : 100;
            Assert.Equal(expectedAfterCrash, (await kit.CountsAsync())["records"]);
            if (point == LedgerFailPoint.AfterPreparedBeforeCommit)
            {
                // The half that was applied can be undone; the half that never was is not in the way. Then the import starts over.
                Assert.Equal(0, (await kit.RevertAsync("crashed")).GetProperty("kept").GetArrayLength());
                Assert.Equal(0, (await kit.CountsAsync())["records"]);
                Assert.Equal(130, StagingTestKit.Count(await kit.DryThenApplyAsync(batch, decisions), "created"));
                continue;
            }

            // Apply again with no new dry run: the state is one the interrupted import itself left.
            var resumed = await kit.ImportAsync(batch, decisions, apply: true);
            var committed = point == LedgerFailPoint.AfterCommitBeforeDone;
            Assert.Equal(committed ? 0 : 30, StagingTestKit.Count(resumed, "created"));
            Assert.Equal(committed ? 130 : 100, StagingTestKit.Count(resumed, "already_imported"));
            Assert.Equal(130, (await kit.CountsAsync())["records"]);
            Assert.Equal(130, (await kit.CountsAsync())["evidence"]);
            var again = await kit.DryThenApplyAsync(batch, decisions);
            Assert.Equal(130, StagingTestKit.Count(again, "already_imported"));
            Assert.Equal(0, StagingTestKit.Count(again, "created"));
        }
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task ApplyGateRunsEvenWhenThereAreNoClaimsToImport()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var batch = kit.WriteBatch("b1", Basic(("c1", "Luís prefere chá verde.")));
        var decisions = kit.WriteDecisions(StagingTestKit.NoDecisions);
        var only = Path.Combine(kit.Root, "only.txt");
        File.WriteAllText(only, "nothing-matches\n");
        await using var db = StagingTestKit.Open(kit.Schema);
        var input = new StagingInput(batch, StagingTestKit.Provider, decisions, only);
        var refusal = await Assert.ThrowsAsync<AdminRefusedException>(() => StagingImport.RunAsync(db, kit.State, input, "run", false,
            TimeProvider.System, _ => "state changed", default));
        Assert.Equal("state changed", refusal.Message);
        Assert.Equal(0, (await kit.CountsAsync())["records"]);
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task EditRemapsAndRevertAreWrittenToProvenanceAndTheBatchCanBeImportedAgain()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var batch = kit.WriteBatch("b1", Basic(("c1", "Luís prefere chá verde."), ("c2", "Luís toca violino.")));
        var decisions = kit.WriteDecisions(StagingTestKit.NoDecisions);
        var imported = await kit.DryThenApplyAsync(batch, decisions);
        var importRun = imported.GetProperty("run").GetString()!;
        var c2 = kit.ClaimId("c2");

        var edit = await kit.EditAsync($"{{\"name\":\"d\",\"ops\":[{{\"op\":\"delete-claim\",\"id\":\"{c2}\",\"reason\":\"no\"}}]}}");
        var trace = (await kit.CliAsync("trace", c2.ToString()[..10])).GetProperty("claims").EnumerateArray().Single();
        Assert.Equal("deleted", trace.GetProperty("remaps")[0].GetProperty("reason").GetString());

        // Reverting the edit puts the claim back, and the provenance forgets the deletion.
        await kit.RevertAsync(edit.GetProperty("run").GetString()!);
        var restored = (await kit.CliAsync("trace", c2.ToString()[..10])).GetProperty("claims").EnumerateArray().Single();
        Assert.Empty(restored.GetProperty("remaps").EnumerateArray());
        Assert.Equal(2, (await kit.CountsAsync())["records"]);

        // Reverting the import removes the claims; their provenance lines no longer count, so the batch goes in again.
        await kit.RevertAsync(importRun);
        Assert.Equal(0, (await kit.CountsAsync())["records"]);
        var again = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(2, StagingTestKit.Count(again, "created"));
        Assert.Equal(0, StagingTestKit.Count(again, "already_imported"));
    }
}
