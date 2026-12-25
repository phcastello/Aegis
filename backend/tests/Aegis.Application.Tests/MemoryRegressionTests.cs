// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;

// Regression set for the reasons of the memory cleanup. The extraction output is scripted (no model): what the code guarantees is
// tested on the guard; what only the model can judge is listed in ModelDependentRulesAreInThePolicy as a policy sentence.
// Invented story: the owner Teodora, a colleague Marina, the project Farol.
public sealed class MemoryRegressionTests
{
    private const string Owner = "Teodora";
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    // Cases 1, 2, 3, 4, 5, 6, 8, 9, 10 and 11 as the model must judge them: the rule is in the text sent to the model.
    [Theory]
    [InlineData("agenda event confirmation", "confirmação, adiamento ou cancelamento de compromisso da agenda")]
    [InlineData("operational command", "pergunta, pedido ou ordem")]
    [InlineData("visual instruction for one task", "instrução de formato, estilo ou aparência para uma tarefa só")]
    [InlineData("reminder request as plan", "só diz que ele pediu, perguntou, quer ser avisado")]
    [InlineData("fact inside a request", "guarde essa revelação e deixe o pedido de fora")]
    [InlineData("one fact split in pieces", "é uma afirmação só: não o parta")]
    [InlineData("duplicate entity", "use known ou unsure, nunca new")]
    [InlineData("entity without meaning", "Pronome, papel genérico ou símbolo solto não é entidade")]
    [InlineData("hearsay as fact", "relato de terceiro são memória e ficam marcados como tal")]
    [InlineData("intention as done", "Só marque realizado o que a mensagem mostra que aconteceu")]
    [InlineData("unresolved relative date", "Data relativa (amanhã, mês que vem, semana passada) nunca fica na frase")]
    [InlineData("relation from an assumption", "label só para afirmação atual, firme e declarada")]
    public void ModelDependentRulesAreInThePolicy(string caseName, string sentence)
    {
        Assert.False(string.IsNullOrEmpty(caseName));
        Assert.Contains(sentence, OpenAiMemoryClaimExtractionClient.Policy);
    }

    // Case 10, code side: whatever the text says ("amanhã"), the line always carries the day the owner told it, so the date is recoverable.
    [Theory]
    [InlineData(MemoryMode.Actual, MemoryTimePrecision.Exact, null)]
    [InlineData(MemoryMode.Intended, MemoryTimePrecision.Unknown, "amanhã")]
    [InlineData(MemoryMode.Intended, MemoryTimePrecision.Approximate, "mês que vem")]
    [InlineData(MemoryMode.Actual, MemoryTimePrecision.Unknown, null)]
    public void EveryLineShowsTheDayItWasToldWhateverItsTimeText(MemoryMode mode, MemoryTimePrecision precision, string? timeText)
    {
        var attributes = new MemoryClaimAttributes(mode, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, timeText, precision);
        var record = new MemoryRecord("Teodora tem consulta amanhã.", null, null, Now.AddDays(5), attributes);
        record.ConfirmedByOwner(Now);
        Assert.Contains("contado em 2026-12-20", MemoryClaimRetriever.FormatLine(record, new Dictionary<Guid, string>(), Now));
        var unconfirmed = new MemoryRecord("Teodora tem consulta amanhã.", null, null, Now, attributes);
        Assert.Contains("contado em 2026-12-20", MemoryClaimRetriever.FormatLine(unconfirmed, new Dictionary<Guid, string>(), Now));
    }

    // Case 5: a "new" person whose name an entity already carries is not duplicated, whatever kind the model gave.
    [NodePostgresTests.PostgresFact]
    public Task ANewPersonWithAnExistingNameIsLinkedAsProbableNotDuplicated() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var marina = new MemoryEntity("Marina", "pessoa", Now);
        var ana = new MemoryEntity("Ana Clara", "pessoa", Now);
        db.MemoryEntities.AddRange(marina, ana);
        await db.SaveChangesAsync();
        db.MemoryEntityAliases.Add(new MemoryEntityAlias(ana.Id, "Aninha", Now));
        await db.SaveChangesAsync();
        var (source, message) = await SourceAsync(db, "Trabalhei com a Marina e com a Aninha no Farol.");
        var summary = await Ingestion(db).ApplyAsync(source, Input(message), new(
        [
            Claim("Teodora trabalhou com Marina no Farol.", "Trabalhei com a Marina", message.Id, [Own(message.Id), Person("p2", "Marina", "lugar", "new", "com a Marina", message.Id)]),
            Claim("Teodora trabalhou com Aninha no Farol.", "com a Aninha", message.Id, [Own(message.Id), Person("p2", "Aninha", "pessoa", "new", "com a Aninha", message.Id)])
        ]), default);
        Assert.Equal(2, summary.Created);
        Assert.Equal(2, await db.MemoryEntities.CountAsync(x => !x.IsOwner));
        var links = await db.MemoryParticipants.Where(x => x.Role == "colega").ToListAsync();
        Assert.All(links, x => Assert.Equal(MemoryParticipantLink.Probable, x.Link));
        Assert.Equal(new[] { marina.Id, ana.Id }.Order(), links.Select(x => x.EntityId!.Value).Order());
    }, null);

    // Case 5, ambiguous: two entities already answer to the name, so the new mention is left pending instead of becoming a third.
    [NodePostgresTests.PostgresFact]
    public Task ANewPersonWhoseNameTwoEntitiesCarryStaysPending() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        db.MemoryEntities.AddRange(new MemoryEntity("Marina", "pessoa", Now), new MemoryEntity("Marina", "lugar", Now));
        await db.SaveChangesAsync();
        var (source, message) = await SourceAsync(db, "Trabalhei com a Marina no Farol.");
        await Ingestion(db).ApplyAsync(source, Input(message), new(
            [Claim("Teodora trabalhou com Marina no Farol.", "com a Marina", message.Id, [Own(message.Id), Person("p2", "Marina", "pessoa", "new", "com a Marina", message.Id)])]), default);
        Assert.Equal(2, await db.MemoryEntities.CountAsync(x => !x.IsOwner));
        var pending = await db.MemoryParticipants.SingleAsync(x => x.Role == "colega");
        Assert.Equal(MemoryParticipantLink.Pending, pending.Link);
        Assert.Null(pending.EntityId);
    }, null);

    // Case 7: the same name under two kinds in one message is one entity (the kind is free text from the model).
    [NodePostgresTests.PostgresFact]
    public Task TheSameNameUnderTwoKindsInOneMessageIsOneEntity() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, "Trabalhei no Farol e visitei o Farol.");
        var summary = await Ingestion(db).ApplyAsync(source, Input(message), new(
        [
            Claim("Teodora trabalhou no Farol.", "Trabalhei no Farol", message.Id, [Own(message.Id), Person("p2", "Farol", "projeto", "new", "no Farol", message.Id)]),
            Claim("Teodora visitou o Farol.", "visitei o Farol", message.Id, [Own(message.Id), Person("p2", "Farol", "lugar", "new", "o Farol", message.Id)])
        ]), default);
        Assert.Equal(2, summary.Created);
        var farol = await db.MemoryEntities.SingleAsync(x => !x.IsOwner);
        Assert.Equal(2, await db.MemoryParticipants.CountAsync(x => x.EntityId == farol.Id));
    }, null);

    // Case 6: a name with no letter or digit is no entity, and a claim that is not accepted leaves no entity behind.
    [NodePostgresTests.PostgresFact]
    public Task AMeaninglessNameCreatesNoEntityAndARefusedClaimLeavesNoneBehind() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, "Trabalhei com a Marina no Farol.");
        var summary = await Ingestion(db).ApplyAsync(source, Input(message), new(
        [
            Claim("Teodora trabalhou com alguém no Farol.", "Trabalhei com a Marina", message.Id, [Own(message.Id), Person("p2", "—", "pessoa", "new", "Trabalhei com a Marina", message.Id)]),
            Claim("Teodora trabalhou com Marina no Farol.", "citação que não está na mensagem", message.Id, [Own(message.Id), Person("p2", "Marina", "pessoa", "new", "com a Marina", message.Id)])
        ]), default);
        Assert.Equal(1, summary.Created);
        Assert.Equal(1, summary.SkipReasons!["quote_not_found"]);
        Assert.Empty(await db.MemoryEntities.Where(x => !x.IsOwner).ToListAsync());
        Assert.Equal(MemoryParticipantLink.Pending, (await db.MemoryParticipants.SingleAsync(x => x.Role == "colega")).Link);
    }, null);

    // Case 9: only something that happened, said without doubt, realizes a plan. A new plan or a guess neither links nor ends it.
    [NodePostgresTests.PostgresFact]
    public Task APlanOrAGuessNeverRealizesAnIntention() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var ingestion = Ingestion(db);
        var (firstSource, first) = await SourceAsync(db, "Pretendo visitar o Farol.");
        await ingestion.ApplyAsync(firstSource, Input(first), new(
            [Claim("Teodora pretende visitar o Farol.", "Pretendo visitar o Farol", first.Id, [Own(first.Id, "Pretendo")], mode: "intended")]), default);
        var intention = await db.MemoryRecords.SingleAsync();
        var (source, message) = await SourceAsync(db, "Vou visitar o Farol. Acho que visitei o Farol.");
        var summary = await ingestion.ApplyAsync(source, Input(message, new MemoryClaimCandidate("m1", intention)), new(
        [
            Claim("Teodora vai visitar o Farol.", "Vou visitar o Farol", message.Id, [Own(message.Id, "Vou")], mode: "intended", effects: [new("m1", "realizes")]),
            Claim("Teodora talvez tenha visitado o Farol.", "Acho que visitei o Farol", message.Id, [Own(message.Id, "Acho")], certainty: "tentative", effects: [new("m1", "realizes")])
        ]), default);
        Assert.Equal(2, summary.SkipReasons!["effect_unsupported"]);
        Assert.Equal(0, await db.MemoryClaimLinks.CountAsync());
        var kept = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == intention.Id);
        Assert.Equal(MemoryStatus.Active, kept.Status);
        Assert.Null(kept.ValidUntil);
    }, null);

    // Case 8 and 11: hearsay and an impression keep their mark and never write a relation; the line says so.
    [NodePostgresTests.PostgresFact]
    public Task HearsayAndImpressionAreMarkedAndWriteNoRelation() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, "Trabalhei com a Marina. A Marina disse que o Farol atrasa. Acho a Marina cansada.");
        var people = new[] { Own(message.Id), Person("p2", "Marina", "pessoa", "new", "com a Marina", message.Id) };
        var label = new MemoryClaimProposalLabel("p1", "p2", "trabalha com");
        MemoryClaimProposal Variant(string text, string basis) => new(text, "com a Marina", "new", null, "actual", "firm", basis, "p2", null, null,
            new(null, null, null, "unknown"), people, label, []);
        var summary = await Ingestion(db).ApplyAsync(source, Input(message), new(
        [
            Variant("Segundo Marina, o Farol atrasa.", "reported"),
            Variant("Teodora acha Marina cansada.", "impression")
        ]), default);
        Assert.Equal(2, summary.Created);
        Assert.Equal(0, summary.GraphMutations);
        Assert.Empty(await db.MemoryRelations.ToListAsync());
        var reported = await db.MemoryRecords.SingleAsync(x => x.Basis == MemoryBasis.Reported);
        Assert.Contains("relat", MemoryClaimRetriever.FormatLine(reported, new Dictionary<Guid, string>(), Now));
        var impression = await db.MemoryRecords.SingleAsync(x => x.Basis == MemoryBasis.Impression);
        Assert.Contains("impressão", MemoryClaimRetriever.FormatLine(impression, new Dictionary<Guid, string>(), Now));
    }, null);

    // Case 10, through the real path: a claim told today reads "contado em" with the day of the message, not the day it was processed.
    [NodePostgresTests.PostgresFact]
    public Task AClaimWithARelativeDateReadsTheDayItWasToldFromTheStore() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, "Trabalhei e amanhã tenho consulta.");
        await Ingestion(db).ApplyAsync(source, Input(message), new(
            [Claim("Teodora tem consulta amanhã.", "amanhã tenho consulta", message.Id, [Own(message.Id)], mode: "intended")]), default);
        var record = await db.MemoryRecords.AsNoTracking().SingleAsync();
        Assert.Contains("contado em 2026-12-20", MemoryClaimRetriever.FormatLine(record, new Dictionary<Guid, string>(), Now));
    }, null);

    // 8b: more than 600 entities. The name is found among them, and a homonym added later turns the answer into a conflict.
    [NodePostgresTests.PostgresFact]
    public Task NamesAreMatchedAmongMoreThanSixHundredEntitiesAndHomonymsAreReported() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        for (var i = 1; i <= 650; i++) db.MemoryEntities.Add(new MemoryEntity($"Pessoa{i}", "pessoa", Now));
        var lia = new MemoryEntity("Lia (prima da Rute)", "pessoa", Now);
        db.MemoryEntities.Add(lia);
        await db.SaveChangesAsync();
        var claims = new MemoryClaimStore(db);
        await ClaimAsync(claims, "Lia mora perto do Farol", [lia]);
        var retriever = Retriever(db);
        var single = await retriever.SearchAsync(Query("Lia"), default);
        Assert.Equal("found", single.Status);
        Assert.Single(single.Items);
        var other = new MemoryEntity("Lia", "pessoa", Now);
        db.MemoryEntities.Add(other);
        await db.SaveChangesAsync();
        await ClaimAsync(claims, "Lia estuda no Farol", [other]);
        var both = await retriever.SearchAsync(Query("Lia"), default);
        Assert.Equal("conflict", both.Status);
        Assert.Equal(2, both.Items.Count);
        Assert.Single(both.Homonyms);
    }, null);

    // 8b: more than 600 rows and a restriction. Automatic recall leaves out what the owner asked not to bring up; a direct question does not.
    [NodePostgresTests.PostgresFact]
    public Task DoNotMentionHoldsForAutomaticRecallOverSixHundredRows() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var odete = new MemoryEntity("Odete", "pessoa", Now);
        var hugo = new MemoryEntity("Hugo", "pessoa", Now);
        db.MemoryEntities.AddRange(odete, hugo);
        for (var i = 1; i <= 650; i++) db.MemoryRecords.Add(new MemoryRecord($"Relatório {i} do Farol pronto.", null, null, Now.AddSeconds(i)));
        await db.SaveChangesAsync();
        var claims = new MemoryClaimStore(db);
        var hidden = await ClaimAsync(claims, "Odete visitou o Farol", [odete]);
        var shown = await ClaimAsync(claims, "Hugo visitou o Farol", [hugo]);
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotMention, [odete.Id], null, null, Now));
        await db.SaveChangesAsync();
        var retriever = Retriever(db);
        var automatic = await retriever.SearchAsync(Query("visitou Farol") with { Automatic = true }, default);
        Assert.DoesNotContain(automatic.Items, x => x.Id == hidden.Id);
        Assert.Contains(automatic.Items, x => x.Id == shown.Id);
        var direct = await retriever.SearchAsync(Query("visitou Farol"), default);
        Assert.Contains(direct.Items, x => x.Id == hidden.Id);
    }, null);

    // Case 9, read side from the database: a realized intention reads as done in the observed context and in the initiative lines,
    // an open one still reads as planned. The importer writes the effect and no end, so the day is unknown.
    [NodePostgresTests.PostgresFact]
    public Task ARealizedIntentionReadsAsDoneInTheObservedContextAndTheInitiativeLines() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryStore(db);
        var claims = new MemoryClaimStore(db);
        var intended = new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);
        var done = await ClaimAsync(claims, "Teodora pretende visitar o Farol", [], intended);
        var open = await ClaimAsync(claims, "Teodora pretende pintar a varanda", [], intended);
        var later = await ClaimAsync(claims, "Teodora visitou o Farol", []);
        await claims.AddEffectAsync(later.Id, done.Id, MemoryClaimEffect.Realizes, Now, default);
        var conversation = new Conversation();
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        await store.ObserveAsync(conversation.Id, [done, open], "memory_remember", Now, default);

        var observed = (await store.GetContextResultAsync(conversation.Id, Now, default)).Text!;
        var observedDone = Between(observed, "visitar o Farol", "}");
        Assert.Contains("realizado", observedDone);
        Assert.Contains("data do fato desconhecida", observedDone);
        Assert.DoesNotContain("planejado", observedDone);
        Assert.Contains("planejado", Between(observed, "pintar a varanda", "}"));

        var lines = (await InitiativeSource.ReadContextAsync(store, db, Now, default)).Memories;
        var initiativeDone = Assert.Single(lines, x => x.Line.Contains("visitar o Farol"));
        Assert.Contains("realizado", initiativeDone.Line);
        Assert.DoesNotContain("planejado", initiativeDone.Line);
        Assert.Contains("planejado", Assert.Single(lines, x => x.Line.Contains("pintar a varanda")).Line);
    }, null);

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        var to = text.IndexOf(end, from, StringComparison.Ordinal);
        return text[from..(to < 0 ? text.Length : to)];
    }

    private static MemoryClaimRetriever Retriever(AegisDbContext db) =>
        new(new MemoryStore(db), new MemoryClaimRetrieverOptions(), TimeProvider.System);

    private static MemoryClaimQuery Query(string text) => new([text], [], null, Now, null, 10, 4000);

    private static async Task<MemoryRecord> ClaimAsync(MemoryClaimStore store, string text, MemoryEntity[] people, MemoryClaimAttributes? attributes = null)
    {
        var claim = new MemoryRecord(text, null, null, Now, attributes ?? new(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        await store.CreateClaimAsync(claim, people.Select(p => new MemoryParticipant(claim.Id, p.Id, "pessoa", p.CanonicalName, null, null, MemoryParticipantLink.Resolved, Now)).ToArray(), Now, default);
        return claim;
    }

    private static MemoryClaimIngestionService Ingestion(AegisDbContext db)
    {
        var store = new MemoryStore(db);
        var semantic = new MemorySemanticSearch(store, new NoEmbedding(), new NoVectors(),
            new MemorySemanticOptions { Enabled = false }, new FixedClock(), new AegisMetrics());
        return new(store, new MemoryClaimStore(db), semantic, new FixedClock(), new AegisMetrics(),
            new MemoryAutomaticOptions { ClaimsEnabled = true, OwnerName = Owner });
    }

    private static async Task<(MemoryExtractionSource Source, ChatMessage Message)> SourceAsync(AegisDbContext db, string text)
    {
        var conversation = new Conversation();
        var message = conversation.AddMessage("user", text, Now);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        return (new MemoryExtractionSource(conversation.Id, message.Id, text, Now, []), message);
    }

    private static MemoryClaimExtractionInput Input(ChatMessage message, params MemoryClaimCandidate[] claims) =>
        new(Owner, message.Id, message.Content, Now, [], claims, []);

    private static MemoryClaimProposalParticipant Own(Guid message, string quote = "Trabalhei") =>
        new("p1", "sujeito", "eu", Owner, null, "owner", null, quote, message.ToString());

    private static MemoryClaimProposalParticipant Person(string key, string name, string kind, string identity, string quote, Guid message) =>
        new(key, "colega", name, name, kind, identity, null, quote, message.ToString());

    private static MemoryClaimProposal Claim(string text, string quote, Guid message, IReadOnlyList<MemoryClaimProposalParticipant> participants,
        string mode = "actual", string certainty = "firm", IReadOnlyList<MemoryClaimProposalEffect>? effects = null) =>
        new(text, quote, "new", null, mode, certainty, "stated", null, null, null, new(null, null, null, "unknown"), participants, null, effects ?? []);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class NoEmbedding : IMemoryEmbeddingClient
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct) => throw new InvalidOperationException("Disabled in test");
    }

    private sealed class NoVectors : IMemoryVectorStore
    {
        public Task<bool> EnsureCollectionAsync(CancellationToken ct) => Task.FromResult(false);
        public Task<MemoryVectorPoint?> GetPointAsync(Guid id, CancellationToken ct) => Task.FromResult<MemoryVectorPoint?>(null);
        public Task UpsertAsync(MemoryVectorPoint point, float[] vector, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(Guid id, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<MemoryVectorCandidate>> SearchAsync(float[] vector, int limit, double threshold, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MemoryVectorCandidate>>([]);
    }
}
