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

// Candidates, forgotten records, reinforcement, realized intentions and the plan file. Fictional names only.
public sealed class StagingChecksTests
{
    private static readonly DateTimeOffset Now = StagingTestKit.Now;

    private static MemoryClaimAttributes Stated(MemoryMode mode = MemoryMode.Actual, MemoryCertainty certainty = MemoryCertainty.Firm,
        MemoryBasis basis = MemoryBasis.Stated) => new(mode, certainty, basis, null, null, null, null, MemoryTimePrecision.Unknown);

    // A record that exists before the import, made by someone else (the importer did not create it).
    private static async Task<Guid> LocalClaimAsync(StagingTestKit kit, string content, MemoryClaimAttributes? attributes = null,
        params Guid[] others)
    {
        await using var db = StagingTestKit.Open(kit.Schema);
        var record = new MemoryRecord(content, null, null, Now, attributes ?? Stated());
        var participants = new List<MemoryParticipant> { new(record.Id, kit.OwnerId, "sujeito", null, null, null, MemoryParticipantLink.Resolved, Now) };
        participants.AddRange(others.Select(o => new MemoryParticipant(record.Id, o, "envolvido", null, null, null, MemoryParticipantLink.Resolved, Now)));
        await new MemoryClaimStore(db).CreateClaimAsync(record, participants, Now, default);
        db.MemoryEvidences.Add(new MemoryEvidence(record.Id, MemorySourceKind.UserStatement, null, null, Now.AddYears(-1), Now));
        await db.SaveChangesAsync();
        return record.Id;
    }

    private static JsonElement PlanFile(StagingTestKit kit, JsonElement dry)
    {
        var path = Path.Combine(kit.State, "plans", dry.GetProperty("inputHash").GetString() + ".json");
        if (OperatingSystem.IsLinux()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement.Clone();
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task ACandidateNeedsADecisionWithItsDifferencesInThePlanFileAndANewDecisionKeepsBothRecords()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var local1 = await LocalClaimAsync(kit, "Luís tem 30 anos e mora em Recife.");
        var local2 = await LocalClaimAsync(kit, "Luís gosta de café com açúcar.");
        var rows = StagingTestKit.WithOwner();
        rows.AddRange(StagingTestKit.Claim("c1", "Luís tem 31 anos e mora em Recife."));
        rows.AddRange(StagingTestKit.Claim("c2", "Luís não gosta de café com açúcar.", certainty: "Tentative", basis: "Impression"));
        var batch = kit.WriteBatch("b1", rows);
        var undecided = kit.WriteDecisions(StagingTestKit.NoDecisions);

        var dry = await kit.ImportAsync(batch, undecided, apply: false);
        Assert.Equal(2, StagingTestKit.Count(dry, "needs_decision"));
        Assert.Equal(2, StagingTestKit.Count(dry, "needs_decision:candidate"));
        Assert.Equal(0, StagingTestKit.Count(dry, "created"));
        var items = PlanFile(kit, dry).GetProperty("plan").EnumerateArray().Where(i => i.GetProperty("Kind").GetString() == "candidate").ToList();
        Assert.Equal(2, items.Count);
        var numbers = items.Single(i => i.GetProperty("Ref").GetString() == "c1");
        Assert.Contains("31 anos", numbers.GetProperty("Text").GetString());
        Assert.Contains("30 anos", numbers.GetProperty("Detail").GetProperty("target_text").GetString());
        Assert.Contains(numbers.GetProperty("Detail").GetProperty("differences").EnumerateArray(), d => d.GetString()!.StartsWith("numbers: 31 vs 30"));
        var negation = items.Single(i => i.GetProperty("Ref").GetString() == "c2").GetProperty("Detail").GetProperty("differences");
        Assert.Contains(negation.EnumerateArray(), d => d.GetString() == "negation");
        Assert.Contains(negation.EnumerateArray(), d => d.GetString()!.StartsWith("certainty"));
        Assert.Contains(negation.EnumerateArray(), d => d.GetString()!.StartsWith("basis"));

        var before = await kit.CountsAsync();
        await Assert.ThrowsAsync<AdminRefusedException>(() => kit.ImportAsync(batch, undecided, apply: true));
        Assert.Equal(before, await kit.CountsAsync());

        // "new": both survive, a change of value is not a duplicate.
        var decided = kit.WriteDecisions("{\"entities\":{},\"aliases\":[],\"claims\":{\"c1\":{\"action\":\"new\",\"reason\":\"another age\"}," +
            "\"c2\":{\"action\":\"new\",\"reason\":\"the opposite\"}}}", "decided.json");
        var applied = await kit.DryThenApplyAsync(batch, decided);
        Assert.Equal(2, StagingTestKit.Count(applied, "created"));
        await using var db = StagingTestKit.Open(kit.Schema);
        Assert.Equal(MemoryStatus.Active, (await db.MemoryRecords.FirstAsync(r => r.Id == local1)).Status);
        Assert.Equal(MemoryStatus.Active, (await db.MemoryRecords.FirstAsync(r => r.Id == local2)).Status);
        Assert.Equal(4, await db.MemoryRecords.CountAsync());
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task ReinforceAddsEvidenceAndRelationSupportOnceAndKeepsTheTargetAsItIs()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var local = await LocalClaimAsync(kit, "Luís mora em Recife.");
        var rows = StagingTestKit.WithOwner([StagingTestKit.Entity("e-city", "Recife", "Place")]);
        rows.AddRange(StagingTestKit.Claim("r1", "Luís mora em Recife desde 2020."));
        rows.Add(StagingTestKit.Participant("r1", "e-city"));
        rows.Add(("relation", new { claim_id = "r1", subject = "e-owner", predicate = "mora_em", @object = "e-city" }));
        // A second claim of the same message time: the same statement date is not attached twice.
        rows.AddRange(StagingTestKit.Claim("r2", "Luís mora em Recife.", message: "m-r2"));
        var batch = kit.WriteBatch("b1", rows);
        var decisions = kit.WriteDecisions($"{{\"entities\":{{\"e-city\":\"new\"}},\"aliases\":[],\"claims\":{{" +
            $"\"r1\":{{\"action\":\"reinforce\",\"target\":\"{local}\"}},\"r2\":{{\"action\":\"reinforce\",\"target\":\"{local}\"}}}}}}");

        var applied = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(2, StagingTestKit.Count(applied, "reinforced"));
        Assert.Equal(0, StagingTestKit.Count(applied, "created"));
        Assert.Equal(1, StagingTestKit.Count(applied, "evidence_created"));
        Assert.Equal(1, StagingTestKit.Count(applied, "evidence_existing"));
        Assert.Equal(1, StagingTestKit.Count(applied, "relations_created"));
        await using (var db = StagingTestKit.Open(kit.Schema))
        {
            var record = await db.MemoryRecords.FirstAsync(r => r.Id == local);
            Assert.Equal("Luís mora em Recife.", record.Content);
            Assert.Equal(1, await db.MemoryRecords.CountAsync());
            Assert.Equal(2, await db.MemoryEvidences.CountAsync(e => e.MemoryId == local)); // the one it had and the new statement date
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(StagingTestKit.BaseTime), record.LastConfirmedAt);
            var relation = await db.MemoryRelations.SingleAsync();
            Assert.Equal(local, (await db.MemoryRelationEvidences.SingleAsync(e => e.RelationId == relation.Id)).MemoryId);
        }

        var again = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(2, StagingTestKit.Count(again, "already_imported"));
        Assert.Equal(0, StagingTestKit.Count(again, "evidence_created"));
        await using var check = StagingTestKit.Open(kit.Schema);
        Assert.Equal(2, await check.MemoryEvidences.CountAsync(e => e.MemoryId == local));
        Assert.Equal(1, await check.MemoryRelationEvidences.CountAsync());
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task NearForgottenIsHeldUnlessANewDecisionHasAReasonThatFits()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var forgotten = await LocalClaimAsync(kit, "Luís tem um cachorro chamado Bidu.");
        await using (var db = StagingTestKit.Open(kit.Schema))
        {
            // A logical forget keeps the words; no restriction exists, so only near_forgotten stands between the claim and the record.
            (await db.MemoryRecords.FirstAsync(r => r.Id == forgotten)).Forget(Now);
            await db.SaveChangesAsync();
        }
        var after = Now.AddDays(2).ToUnixTimeSeconds();
        var rows = StagingTestKit.WithOwner();
        rows.AddRange(StagingTestKit.Claim("c1", "Luís tem um cachorro chamado Bidu faz anos."));
        rows.AddRange(StagingTestKit.Claim("c2", "Luís tem um cachorro chamado Bidu em casa."));
        rows.AddRange(StagingTestKit.Claim("c3", "Luís tem um cachorro chamado Bidu outra vez."));
        rows.AddRange(StagingTestKit.Claim("c4", "Luís tem um cachorro chamado Bidu de novo.", time: after));
        var batch = kit.WriteBatch("b1", rows);
        var decisions = kit.WriteDecisions("{\"entities\":{},\"aliases\":[],\"claims\":{" +
            "\"c2\":{\"action\":\"new\",\"reason\":\"he said it again\"}," +
            "\"c3\":{\"action\":\"new\",\"reason\":\"Estes são fatos diferentes\"}," +
            "\"c4\":{\"action\":\"new\",\"reason\":\"told after the request to forget\"}}}");

        var result = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(2, StagingTestKit.Count(result, "held:near_forgotten")); // c1 without a decision, c2 with an old statement
        Assert.Equal(2, StagingTestKit.Count(result, "created"));            // c3 (different facts) and c4 (newer than the forgetting)
        await using var db2 = StagingTestKit.Open(kit.Schema);
        Assert.True(await db2.MemoryRecords.AnyAsync(r => r.Id == kit.ClaimId("c3")));
        Assert.True(await db2.MemoryRecords.AnyAsync(r => r.Id == kit.ClaimId("c4")));
        Assert.False(await db2.MemoryRecords.AnyAsync(r => r.Id == kit.ClaimId("c1")));
        Assert.Equal(MemoryStatus.Forgotten, (await db2.MemoryRecords.FirstAsync(r => r.Id == forgotten)).Status);
        Assert.Equal(1, await db2.MemoryEvidences.CountAsync(e => e.MemoryId == forgotten)); // nothing attached to the forgotten fact
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task UndeterminedOwnerHoldsAndNicknamesAreInThePlanFileAndANicknameRelationIsAboutTheWord()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        Guid marina;
        await using (var db = StagingTestKit.Open(kit.Schema))
        {
            var entity = new MemoryEntity("Marina Costa", "Person", Now);
            db.MemoryEntities.Add(entity);
            await db.SaveChangesAsync();
            marina = entity.Id;
        }
        var rows = StagingTestKit.WithOwner([StagingTestKit.Entity("e-marina", "Marina Costa", state: "match_required"),
            StagingTestKit.Entity("e-nick", "Mimi", "Apelido", "match_required"), StagingTestKit.Entity("e-fern", "Fernanda")]);
        rows.AddRange(StagingTestKit.Claim("c1", "Marina é mãe de Fernanda, amiga de Luís"));
        rows.Add(StagingTestKit.Participant("c1", "e-marina"));
        rows.Add(StagingTestKit.Participant("c1", "e-fern"));
        rows.AddRange(StagingTestKit.Claim("c2", "Luís chama Marina de Mimi."));
        rows.Add(StagingTestKit.Participant("c2", "e-marina"));
        rows.Add(StagingTestKit.Participant("c2", "e-nick", "apelido"));
        rows.Add(("relation", new { claim_id = "c2", subject = "e-marina", predicate = "chamada", @object = "e-nick" }));
        rows.AddRange(StagingTestKit.Claim("c3", "Luís pergunta sobre o chá.", area: StagingTestKit.StudyArea));
        rows.AddRange(StagingTestKit.Claim("c4", "A chuva caiu durante a tarde."));
        var batch = kit.WriteBatch("b1", rows);
        var decisions = kit.WriteDecisions($"{{\"entities\":{{\"e-marina\":\"{marina}\",\"e-nick\":\"{marina}\",\"e-fern\":\"new\"}},\"claims\":{{}},\"aliases\":[]}}");

        var dry = await kit.ImportAsync(batch, decisions, apply: false);
        Assert.Equal(2, StagingTestKit.Count(dry, "owner_undetermined"));
        Assert.Equal(1, StagingTestKit.Count(dry, "held:no_subject"));
        Assert.Equal(1, StagingTestKit.Count(dry, "held:behaviour_observation"));
        Assert.Equal(1, StagingTestKit.Count(dry, "relation_about_name"));
        Assert.Equal(0, StagingTestKit.Count(dry, "relations_created"));
        var plan = PlanFile(kit, dry).GetProperty("plan").EnumerateArray().ToList();
        string TextOf(string kind, string claim) => plan.Single(i => i.GetProperty("Kind").GetString() == kind && i.GetProperty("Ref").GetString() == claim).GetProperty("Text").GetString()!;
        Assert.Equal("Marina é mãe de Fernanda, amiga de Luís", TextOf("owner_undetermined", "c1"));
        Assert.Equal("Luís pergunta sobre o chá.", TextOf("held", "c3"));
        Assert.Equal("A chuva caiu durante a tarde.", TextOf("owner_undetermined", "c4"));
        Assert.Equal("A chuva caiu durante a tarde.", TextOf("held", "c4"));

        var applied = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(2, StagingTestKit.Count(applied, "created"));
        await using var check = StagingTestKit.Open(kit.Schema);
        Assert.Equal(0, await check.MemoryRelations.CountAsync());
        // The undetermined owner is not linked; the other participants are.
        var c1 = kit.ClaimId("c1");
        Assert.DoesNotContain(await check.MemoryParticipants.Where(p => p.ClaimId == c1).ToListAsync(), p => p.EntityId == kit.OwnerId);
        Assert.Equal(2, await check.MemoryParticipants.CountAsync(p => p.ClaimId == c1));
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task RealizesWithAnExactDateEndsTheIntentionAtThatDateAndEveryOtherDateOnlyLinks()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var rows = StagingTestKit.WithOwner();
        rows.AddRange(StagingTestKit.Claim("i1", "Luís pretende viajar para Lisboa.", mode: "Intended"));
        rows.AddRange(StagingTestKit.Claim("d1", "Luís viajou para Lisboa.", precision: "Exact", timeText: "18 de junho de 2025", time: StagingTestKit.BaseTime + 86400 * 40));
        rows.AddRange(StagingTestKit.Claim("i2", "Luís quer comprar uma bicicleta.", mode: "Intended"));
        rows.AddRange(StagingTestKit.Claim("d2", "Luís comprou uma bicicleta.", precision: "Approximate", timeText: "em junho de 2025"));
        rows.AddRange(StagingTestKit.Claim("i3", "Luís planeja aprender violão.", mode: "Intended"));
        rows.AddRange(StagingTestKit.Claim("d3", "Luís aprendeu violão.", precision: "Exact", timeText: "ontem"));
        rows.Add(("link", new { newer = "d1", effect = "Realizes", older = "i1" }));
        rows.Add(("link", new { newer = "d2", effect = "Realizes", older = "i2" }));
        rows.Add(("link", new { newer = "d3", effect = "Realizes", older = "i3" }));
        rows.Add(("link", new { newer = "d1", effect = "Mentions", older = "d2" }));
        var batch = kit.WriteBatch("b1", rows);
        var decisions = kit.WriteDecisions(StagingTestKit.NoDecisions);

        var applied = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(3, StagingTestKit.Count(applied, "effects"));
        Assert.Equal(1, StagingTestKit.Count(applied, "intentions_ended"));
        Assert.Equal(1, StagingTestKit.Count(applied, "context_link"));
        await using var db = StagingTestKit.Open(kit.Schema);
        var original = await db.MemoryRecords.FirstAsync(r => r.Id == kit.ClaimId("i1"));
        Assert.Equal(MemoryStatus.Superseded, original.Status);
        var ended = await db.MemoryRecords.FirstAsync(r => r.Id == original.SupersededById);
        Assert.Equal(MemoryStatus.Active, ended.Status);
        Assert.Equal(new DateTimeOffset(2025, 6, 18, 0, 0, 0, TimeSpan.Zero), ended.ValidUntil);
        // The date of telling does not become the date of happening: LastConfirmedAt stays what the owner last said about the intention.
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(StagingTestKit.BaseTime), ended.LastConfirmedAt);
        Assert.Null((await db.MemoryRecords.FirstAsync(r => r.Id == kit.ClaimId("i2"))).ValidUntil);
        Assert.Equal(MemoryStatus.Active, (await db.MemoryRecords.FirstAsync(r => r.Id == kit.ClaimId("i3"))).Status);
        Assert.Null((await db.MemoryRecords.FirstAsync(r => r.Id == kit.ClaimId("i3"))).ValidUntil);
        Assert.Equal(3, await db.MemoryClaimLinks.CountAsync());
        var trace = (await kit.CliAsync("trace", kit.ClaimId("i1").ToString()[..10])).GetProperty("claims").EnumerateArray().Single();
        Assert.Equal("revised", trace.GetProperty("remaps")[0].GetProperty("reason").GetString());

        // Again: the link exists, the intention is not touched twice.
        var again = await kit.DryThenApplyAsync(batch, decisions);
        Assert.Equal(0, StagingTestKit.Count(again, "intentions_ended"));
        Assert.Equal(0, StagingTestKit.Count(again, "effects"));
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task ATentativeImpressionRepeatedManyTimesStaysTentativeAndTheTimeOfTellingIsNotValidity()
    {
        await using var kit = await StagingTestKit.CreateAsync();
        var decisions = kit.WriteDecisions(StagingTestKit.NoDecisions);
        var rows = StagingTestKit.WithOwner();
        rows.AddRange(StagingTestKit.Claim("t1", "Luís acha que vai chover amanhã.", certainty: "Tentative", basis: "Impression"));
        await kit.DryThenApplyAsync(kit.WriteBatch("b0", rows), decisions);
        for (var i = 1; i <= 4; i++)
        {
            var repeated = StagingTestKit.WithOwner();
            repeated.AddRange(StagingTestKit.Claim("t1", "Luís acha que vai chover amanhã.", certainty: "Tentative", basis: "Impression"));
            repeated.Add(StagingTestKit.Source("t1", "s-more", "m-more-" + i, StagingTestKit.BaseTime + i * 86400));
            repeated.Add(StagingTestKit.Evidence("t1", "s-more"));
            var result = await kit.DryThenApplyAsync(kit.WriteBatch("b" + i, repeated), decisions);
            Assert.Equal(1, StagingTestKit.Count(result, "evidence_created"));
        }
        await using var db = StagingTestKit.Open(kit.Schema);
        var record = await db.MemoryRecords.FirstAsync(r => r.Id == kit.ClaimId("t1"));
        Assert.Equal(MemoryCertainty.Tentative, record.Certainty);
        Assert.Equal(MemoryBasis.Impression, record.Basis);
        Assert.Null(record.ValidFrom);
        Assert.Null(record.ValidUntil);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(StagingTestKit.BaseTime + 4 * 86400), record.LastConfirmedAt);
        Assert.Equal(5, await db.MemoryEvidences.CountAsync(e => e.MemoryId == record.Id));
    }
}
