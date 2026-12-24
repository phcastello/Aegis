// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.MemoryAdmin;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Fictional names only: people, a project, an animal and an object. PostgreSQL tests use the disposable database.
public sealed class MemoryCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private sealed class World
    {
        public readonly List<MemoryEntity> Entities = [];
        public readonly List<MemoryRecord> Records = [];
        public readonly List<MemoryParticipant> Participants = [];
        public readonly List<MemoryRelation> Relations = [];
        public readonly List<MemoryRelationEvidence> RelationEvidence = [];
        public readonly List<MemoryClaimLink> Links = [];
        public readonly List<MemoryEvidence> Evidence = [];
        public readonly Dictionary<Guid, string> Messages = [];

        public MemoryEntity Entity(string name, bool owner = false)
        {
            var entity = new MemoryEntity(name, "Person", Now);
            if (owner) entity.MarkOwner(Now);
            Entities.Add(entity);
            return entity;
        }

        public MemoryRecord Claim(string text, MemoryMode mode = MemoryMode.Actual, DateTimeOffset? from = null, DateTimeOffset? until = null)
        {
            var claim = new MemoryRecord(text, from, until, Now,
                new MemoryClaimAttributes(mode, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
            Records.Add(claim);
            return claim;
        }

        public void Join(MemoryRecord claim, MemoryEntity entity) =>
            Participants.Add(new MemoryParticipant(claim.Id, entity.Id, "sujeito", null, null, null, MemoryParticipantLink.Resolved, Now));

        public void Pending(MemoryRecord claim, string mention, Guid? support = null) =>
            Participants.Add(new MemoryParticipant(claim.Id, null, "citado", mention, null, support, MemoryParticipantLink.Pending, Now));

        public Guid Support(string text)
        {
            var id = Guid.NewGuid();
            Messages[id] = text;
            return id;
        }

        public MemoryCheckData Data() => new(Records, Participants, Entities, Entities.Select(e => (e, e.CanonicalName)).ToList(),
            Relations, RelationEvidence, Links, Evidence, Messages);

        public IReadOnlyList<MemoryCheckFinding> Run() => MemoryCheck.Run(Data(), Now);
    }

    private static IEnumerable<string> Kinds(IEnumerable<MemoryCheckFinding> findings) => findings.Select(f => f.Kind);

    // The check reports the lower id first, so the expected order follows the same rule.
    private static (MemoryRecord Low, MemoryRecord High) Ordered(MemoryRecord a, MemoryRecord b) =>
        a.Id.CompareTo(b.Id) < 0 ? (a, b) : (b, a);

    [Fact]
    public void NameOfPersonNotInvolvedIsFlagged()
    {
        var w = new World();
        var teo = w.Entity("Teo Cinza");
        var vera = w.Entity("Vera Rosa");
        var claim = w.Claim("Vera Rosa visitou Porto Ferro.");
        w.Join(claim, teo);

        var finding = Assert.Single(w.Run());
        Assert.Equal("name_without_participant", finding.Kind);
        Assert.Equal(claim.Id, finding.ClaimId);
        Assert.Equal(new[] { vera.Id }, finding.Related);
    }

    [Fact]
    public void NameOfInvolvedPersonAndOwnerAreNotFlagged()
    {
        var w = new World();
        var vera = w.Entity("Vera Rosa");
        w.Entity("Pedro Azul", owner: true);
        var claim = w.Claim("Pedro Azul disse que Vera Rosa visitou Porto Ferro.");
        w.Join(claim, vera);

        Assert.Empty(w.Run());
    }

    [Fact]
    public void NameWithPendingParticipantIsNameWithPending()
    {
        var w = new World();
        var teo = w.Entity("Teo Cinza");
        w.Entity("Vera Rosa");
        var claim = w.Claim("Vera Rosa visitou a praia.");
        w.Join(claim, teo);
        w.Pending(claim, "a amiga");

        var kinds = Kinds(w.Run()).ToList();
        Assert.Contains("name_with_pending", kinds);
        Assert.DoesNotContain("name_without_participant", kinds);
    }

    [Fact]
    public void NameWithoutPendingParticipantStaysNameWithoutParticipant()
    {
        var w = new World();
        var teo = w.Entity("Teo Cinza");
        w.Entity("Vera Rosa");
        var claim = w.Claim("Vera Rosa visitou a praia.");
        w.Join(claim, teo);

        Assert.Equal(new[] { "name_without_participant" }, Kinds(w.Run()));
    }

    [Fact]
    public void CapitalizedWordWithPendingParticipantIsFlagged()
    {
        var w = new World();
        var claim = w.Claim("Sua amiga mora em Bragança Velha.");
        w.Pending(claim, "a amiga", w.Support("Ontem fui com a amiga."));

        Assert.Equal(new[] { "capitalized_with_pending" }, Kinds(w.Run()));
    }

    [Fact]
    public void CapitalizedWordFromSupportMessageIsNotFlagged()
    {
        var w = new World();
        var claim = w.Claim("Sua amiga mora em Bragança Velha.");
        w.Pending(claim, "a amiga", w.Support("Ela mora em Bragança Velha, perto do rio."));

        Assert.Empty(w.Run());
    }

    [Fact]
    public void FirstNameOnlyInsideAnotherFullNameIsFlagged()
    {
        var w = new World();
        var costa = w.Entity("Lia Costa");
        w.Entity("Lia Verde");
        var claim = w.Claim("Lia Verde gosta de chá.");
        w.Join(claim, costa);

        Assert.Contains("participant_contradicts_name", Kinds(w.Run()));
        Assert.Contains(w.Run(), f => f.Kind == "participant_contradicts_name" && f.Related.SequenceEqual(new[] { costa.Id }));
    }

    [Fact]
    public void LoneFirstNameOfParticipantIsNotFlagged()
    {
        var w = new World();
        var costa = w.Entity("Lia Costa");
        var claim = w.Claim("Lia gosta de chá.");
        w.Join(claim, costa);

        Assert.Empty(w.Run());
    }

    [Fact]
    public void FutureActualClaimIsFlagged()
    {
        var w = new World();
        var claim = w.Claim("Projeto Girassol começa em março.", MemoryMode.Actual, from: new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(new[] { "future_as_fact" }, Kinds(w.Run()));
        Assert.Equal(claim.Id, w.Run().Single().ClaimId);
    }

    [Fact]
    public void FutureIntentionIsNotFlagged()
    {
        var w = new World();
        w.Claim("Projeto Girassol começa em março.", MemoryMode.Intended, from: new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Empty(w.Run());
    }

    [Fact]
    public void PastIntentionWithoutOutcomeIsFlaggedEvenWhenRefined()
    {
        var w = new World();
        var intention = w.Claim("Vou convidar Teo Cinza para o jantar.", MemoryMode.Intended, until: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var refinement = w.Claim("Bolinha, o cachorro, adora o jantar.");
        w.Links.Add(new MemoryClaimLink(refinement.Id, intention.Id, MemoryClaimEffect.Refines, Now));

        var finding = Assert.Single(w.Run());
        Assert.Equal("intention_ended_without_outcome", finding.Kind);
        Assert.Equal(intention.Id, finding.ClaimId);
    }

    [Fact]
    public void PastIntentionRealizedByNewerVersionIsNotFlagged()
    {
        var w = new World();
        var intention = w.Claim("Vou convidar Teo Cinza para o jantar.", MemoryMode.Intended, until: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var outcome = w.Claim("Teo Cinza jantou com a gente.");
        w.Links.Add(new MemoryClaimLink(outcome.Id, intention.Id, MemoryClaimEffect.Realizes, Now));

        Assert.Empty(w.Run());
    }

    [Fact]
    public void RelationWithoutSupportFromOneEndIsFlagged()
    {
        var w = new World();
        var ilsa = w.Entity("Ilsa Verde");
        var marlon = w.Entity("Marlon Azul");
        var claim = w.Claim("Ilsa Verde gosta de tricô.");
        w.Join(claim, ilsa);
        var relation = new MemoryRelation(ilsa.Id, "GOSTA_DE", marlon.Id, null, null, Now);
        w.Relations.Add(relation);
        w.RelationEvidence.Add(new MemoryRelationEvidence(relation.Id, claim.Id, Now));

        Assert.Contains(w.Run(), f => f.Kind == "relation_without_support" && f.ClaimId == relation.Id);
    }

    [Fact]
    public void RelationSupportedByBothEndsIsNotFlagged()
    {
        var w = new World();
        var ilsa = w.Entity("Ilsa Verde");
        var marlon = w.Entity("Marlon Azul");
        var claim = w.Claim("Ilsa Verde gosta de Marlon Azul.");
        w.Join(claim, ilsa);
        w.Join(claim, marlon);
        var relation = new MemoryRelation(ilsa.Id, "GOSTA_DE", marlon.Id, null, null, Now);
        w.Relations.Add(relation);
        w.RelationEvidence.Add(new MemoryRelationEvidence(relation.Id, claim.Id, Now));

        Assert.Empty(w.Run());
    }

    [Fact]
    public void RelationWhoseOnlySupportIsForgottenIsFlagged()
    {
        var w = new World();
        var ilsa = w.Entity("Ilsa Verde");
        var marlon = w.Entity("Marlon Azul");
        var claim = w.Claim("Ilsa Verde gosta de Marlon Azul.");
        w.Join(claim, ilsa);
        w.Join(claim, marlon);
        claim.Forget(Now);
        var relation = new MemoryRelation(ilsa.Id, "GOSTA_DE", marlon.Id, null, null, Now);
        w.Relations.Add(relation);
        w.RelationEvidence.Add(new MemoryRelationEvidence(relation.Id, claim.Id, Now));

        Assert.Equal(new[] { "relation_without_support" }, Kinds(w.Run()));
    }

    [Fact]
    public void SameContentHashIsDuplicate()
    {
        var w = new World();
        var first = w.Claim("Teo Cinza gosta de chá verde.");
        var second = w.Claim("Teo Cinza gosta de chá verde.");

        var finding = Assert.Single(w.Run());
        Assert.Equal("duplicate_claims", finding.Kind);
        var (low, high) = Ordered(first, second);
        Assert.Equal(low.Id, finding.ClaimId);
        Assert.Equal(new[] { high.Id }, finding.Related);
    }

    [Fact]
    public void ForgottenCopyIsNotDuplicate()
    {
        var w = new World();
        w.Claim("Teo Cinza gosta de chá verde.");
        w.Claim("Teo Cinza gosta de chá verde.").Forget(Now);

        Assert.Empty(w.Run());
    }

    [Fact]
    public void TwoActiveVersionsOfOneLineageAreFlagged()
    {
        var w = new World();
        var old = w.Claim("Vera Rosa mora em Porto Ferro.");
        var newer = w.Claim("Vera Rosa mora em Porto Alto.");
        newer.JoinLineage(old.LineageId!.Value);

        var finding = Assert.Single(w.Run());
        Assert.Equal("two_active_versions", finding.Kind);
    }

    [Fact]
    public void SupersededVersionIsNotFlagged()
    {
        var w = new World();
        var old = w.Claim("Vera Rosa mora em Porto Ferro.");
        var newer = w.Claim("Vera Rosa mora em Porto Alto.");
        old.Supersede(newer.Id, Now);
        newer.JoinLineage(old.LineageId!.Value);

        Assert.Empty(w.Run());
    }

    [Fact]
    public void SimilarClaimsFromSameMessageAreNearDuplicateCandidates()
    {
        var w = new World();
        var teo = w.Entity("Teo Cinza");
        var message = Guid.NewGuid();
        var first = w.Claim("Teo Cinza gosta de chá verde com mel.");
        var second = w.Claim("Teo Cinza gosta muito de chá verde com mel.");
        w.Join(first, teo);
        w.Join(second, teo);
        w.Evidence.Add(new MemoryEvidence(first.Id, MemorySourceKind.UserStatement, null, message, Now, Now));
        w.Evidence.Add(new MemoryEvidence(second.Id, MemorySourceKind.UserStatement, null, message, Now, Now));

        var finding = Assert.Single(w.Run());
        Assert.Equal("near_duplicates", finding.Kind);
        var (low, high) = Ordered(first, second);
        Assert.Equal(low.Id, finding.ClaimId);
        Assert.Equal(new[] { high.Id }, finding.Related);
    }

    [Fact]
    public void DissimilarClaimsFromSameMessageAreNotNearDuplicates()
    {
        var w = new World();
        var teo = w.Entity("Teo Cinza");
        var message = Guid.NewGuid();
        var first = w.Claim("Teo Cinza gosta de chá verde.");
        var second = w.Claim("Teo Cinza trabalha como engenheiro naval.");
        w.Join(first, teo);
        w.Join(second, teo);
        w.Evidence.Add(new MemoryEvidence(first.Id, MemorySourceKind.UserStatement, null, message, Now, Now));
        w.Evidence.Add(new MemoryEvidence(second.Id, MemorySourceKind.UserStatement, null, message, Now, Now));

        Assert.Empty(w.Run());
    }

    // ---- PostgreSQL: a read-only pass that writes nothing and prints text only with show ----

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static AegisDbContext CreateDb(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(ConnectionFor(schema), options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    private static string ConnectionFor(string schema) => Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE") + ";Search Path=" + schema;

    private static async Task<(string Schema, AegisDbContext Db)> OpenSchemaAsync()
    {
        var schema = "memcheck_" + Guid.NewGuid().ToString("N");
        var db = CreateDb(schema);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        await db.Database.MigrateAsync();
        return (schema, db);
    }

    private static async Task<Dictionary<RowRef, string>> RowsAsync(AegisDbContext db)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
        var snapshot = await MemorySnapshotReader.TakeAsync(connection, null, default);
        return snapshot.Rows.Where(r => r.Key.Table != MemoryFingerprint.ExcludedTable).ToDictionary(r => r.Key, r => r.Value);
    }

    [MemoryPostgresTests.PostgresFact]
    public async Task CheckWritesNothingAndPrintsTextOnlyWithShow()
    {
        var (schema, db) = await OpenSchemaAsync();
        await using (db)
        {
            var teo = new MemoryEntity("Teo Cinza", "Person", Now);
            var vera = new MemoryEntity("Vera Rosa", "Person", Now);
            db.MemoryEntities.AddRange(teo, vera);
            var claim = new MemoryRecord("Vera Rosa visitou Porto Ferro.", null, null, Now);
            db.MemoryRecords.Add(claim);
            await db.SaveChangesAsync();
            db.MemoryParticipants.Add(new MemoryParticipant(claim.Id, teo.Id, "sujeito", null, null, null, MemoryParticipantLink.Resolved, Now));
            await db.SaveChangesAsync();
            var before = await RowsAsync(db);

            var plain = new StringWriter();
            Assert.Equal(0, await AdminCommands.RunAsync(["check"], ConnectionFor(schema), new FixedClock(), plain, default));
            Assert.Contains("name_without_participant", plain.ToString());
            Assert.DoesNotContain("Porto Ferro", plain.ToString());
            Assert.DoesNotContain("Vera Rosa", plain.ToString());

            var shown = new StringWriter();
            Assert.Equal(0, await AdminCommands.RunAsync(["check", "--show"], ConnectionFor(schema), new FixedClock(), shown, default));
            Assert.Contains("Porto Ferro", shown.ToString());

            var after = await RowsAsync(db);
            Assert.Equal(before.Count, after.Count);
            foreach (var (row, json) in before) Assert.Equal(json, after[row]);
        }
    }
}
