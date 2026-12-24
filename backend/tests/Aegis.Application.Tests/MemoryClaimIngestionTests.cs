// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;
// Invented story: the owner Teodora worked on project Farol in January with a colleague, Ana.
// Every database test runs on a disposable database through NodePostgresTests.WithDatabase.
public sealed class MemoryClaimIngestionTests
{
    private const string Owner = "Teodora";
    private const string Current = "Trabalhei no projeto Farol em janeiro com a Ana.";
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Trabalhei no projeto Farol.", "trabalhei NO projeto farol")]
    [InlineData("Trabalhei no projeto Farol.", "Trabalhei   no\nprojeto, Farol!")]
    [InlineData("Trabalhei no projeto Farol.", "projeto Farol")]
    public void QuoteMatchesAcrossSpacingCaseAndPunctuation(string message, string quote) =>
        Assert.True(MemoryClaimIngestionService.QuoteFound(message, quote));

    [Theory]
    [InlineData("Trabalhei no projeto Farol.", "projeto Faro")]
    [InlineData("Trabalhei no projeto Farol.", "Trabalhei no projeto Farol em março")]
    [InlineData("Trabalhei no projeto Farol.", "Trabalhei no projeto Farol.Ana")]
    [InlineData("Ação concluída.", "acao concluida")]
    [InlineData("Trabalhei no projeto Farol.", "")]
    [InlineData("Trabalhei no projeto Farol.", null)]
    public void QuoteOutsideTheMessageOrWithAccentsOrWordChangesIsRejected(string message, string? quote) =>
        Assert.False(MemoryClaimIngestionService.QuoteFound(message, quote));

    [NodePostgresTests.PostgresFact]
    public Task AnEntityAlreadyNamedLikeTheOwnerBecomesTheOwnerWithoutASecondOne() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        db.MemoryEntities.Add(new MemoryEntity(Owner, "pessoa", Now));
        await db.SaveChangesAsync();
        var (source, message) = await SourceAsync(db, Current);
        await Ingestion(db).ApplyAsync(source, Input(message, [], []), new(
            [Proposal("Teodora trabalhou no projeto Farol em janeiro.", "Trabalhei no projeto Farol em janeiro", message.Id)]), default);
        Assert.Equal(1, await db.MemoryEntities.CountAsync());
        Assert.True((await db.MemoryEntities.SingleAsync()).IsOwner);
    });

    [NodePostgresTests.PostgresFact]
    public Task OwnerIsCreatedOnceAndUnquotedClaimIsDroppedWithItsReason() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var ingestion = Ingestion(db);
        var summary = await ingestion.ApplyAsync(source, Input(message, [], []), new(
        [
            Proposal("Teodora trabalhou no projeto Farol em janeiro.", "Trabalhei no projeto Farol em janeiro", message.Id),
            Proposal("Teodora viajou para a praia.", "viajei para a praia", message.Id)
        ]), default);
        Assert.Equal(1, summary.Created);
        Assert.Equal(1, summary.Skipped);
        Assert.Equal(1, summary.SkipReasons!["quote_not_found"]);
        var owner = await db.MemoryEntities.SingleAsync(x => x.IsOwner);
        Assert.Equal(Owner, owner.CanonicalName);
        var participant = await db.MemoryParticipants.SingleAsync(x => x.EntityId == owner.Id);
        Assert.Equal(MemoryParticipantLink.Resolved, participant.Link);

        await ingestion.ApplyAsync(source, Input(message, [], []), new(
            [Proposal("Teodora conheceu o projeto Farol.", "projeto Farol", message.Id)]), default);
        Assert.Equal(1, await db.MemoryEntities.CountAsync(x => x.IsOwner));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task UnsupportedParticipantBecomesPendingAndKeepsTheClaim() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], []), new(
        [
            Proposal("Teodora trabalhou com Ana no projeto Farol.", "com a Ana", message.Id,
                participants: [OwnerParticipant(message.Id), Participant("p2", "colega", "Ana", "new", null, "com a Ana", Guid.NewGuid())])
        ]), default);
        Assert.Equal(1, summary.Created);
        Assert.Equal(0, summary.Skipped);
        var pending = await db.MemoryParticipants.SingleAsync(x => x.Role == "colega");
        Assert.Equal(MemoryParticipantLink.Pending, pending.Link);
        Assert.Null(pending.EntityId);
        // An unsupported "new" person creates no entity: the mention waits as Pending.
        Assert.Equal(0, await db.MemoryEntities.CountAsync(x => x.CanonicalName == "Ana"));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task PendingMentionIsLinkedWhenThePersonAppearsLater() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], []), new(
        [
            Proposal("Teodora trabalhou com Ana no projeto Farol.", "com a Ana", message.Id,
                participants: [OwnerParticipant(message.Id), Participant("p2", "colega", "Ana", "new", null, "com a Ana", Guid.NewGuid())]),
            Proposal("Ana revisou o projeto Farol.", "com a Ana", message.Id,
                participants: [Participant("p1", "colega", "Ana", "new", null, "com a Ana", message.Id)])
        ]), default);
        Assert.Equal(2, summary.Created);
        var ana = await db.MemoryEntities.SingleAsync(x => x.CanonicalName == "Ana");
        var linked = await db.MemoryParticipants.SingleAsync(x => x.Role == "colega" && x.Link == MemoryParticipantLink.Probable);
        Assert.Equal(ana.Id, linked.EntityId);
        Assert.Equal("Ana", linked.Mention);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task RepeatedStatementConfirmsTheOwnerWithoutANewVersion() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var ingestion = Ingestion(db);
        var proposal = Proposal("Teodora trabalhou no projeto Farol em janeiro.", "Trabalhei no projeto Farol em janeiro", message.Id);
        await ingestion.ApplyAsync(source, Input(message, [], []), new([proposal]), default);
        var second = await ingestion.ApplyAsync(source, Input(message, [], []), new([proposal]), default);
        Assert.Equal(1, second.Reinforced);
        var claim = await db.MemoryRecords.SingleAsync();
        Assert.NotNull(claim.LastConfirmedAt);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task CorrectionReplacesTheTargetAsAVersionOfTheSameLineage() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var ingestion = Ingestion(db);
        await ingestion.ApplyAsync(source, Input(message, [], []), new(
            [Proposal("Teodora trabalhou no projeto Farol em janeiro.", "Trabalhei no projeto Farol em janeiro", message.Id)]), default);
        var first = await db.MemoryRecords.SingleAsync();
        var candidate = new MemoryClaimCandidate("m1", first);
        var corrected = Proposal("Teodora não trabalhou no projeto Farol em janeiro.", "Trabalhei no projeto Farol em janeiro", message.Id,
            operation: "correct", target: "m1");
        var summary = await ingestion.ApplyAsync(source, Input(message, [candidate], []), new([corrected]), default);
        Assert.Equal(1, summary.Corrected);
        var old = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == first.Id);
        Assert.Equal(MemoryStatus.Superseded, old.Status);
        Assert.Equal(MemorySupersessionKind.Correction, old.SupersessionKind);
        var active = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Status == MemoryStatus.Active);
        Assert.Equal(first.LineageId ?? first.Id, active.LineageId);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task RestrictedParticipantDropsTheClaimWithItsReason() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var ana = new MemoryEntity("Ana", "pessoa", Now);
        db.MemoryEntities.Add(ana);
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotLearn, [ana.Id], null, null, Now));
        await db.SaveChangesAsync();
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], [new("e1", ana, [])]), new(
        [
            Proposal("Teodora trabalhou com Ana no projeto Farol.", "com a Ana", message.Id,
                participants: [OwnerParticipant(message.Id), Participant("p2", "colega", "Ana", "known", "e1", "com a Ana", message.Id)])
        ]), default);
        Assert.Equal(0, summary.Created);
        Assert.Equal(1, summary.SkipReasons!["restricted"]);
        Assert.Empty(await db.MemoryRecords.ToListAsync());
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task SecretStatementIsRejectedWithItsReason() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var secret = "Minha senha do banco é hunter2";
        var (source, message) = await SourceAsync(db, secret);
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], []), new(
            [Proposal("Minha senha do banco é hunter2.", secret, message.Id)]), default);
        Assert.Equal(1, summary.SkipReasons!["secret"]);
        Assert.Empty(await db.MemoryRecords.ToListAsync());
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task IntentionIsEndedByRealizationAsANewVersionAndTheEffectIsKept() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (intentSource, intentMessage) = await SourceAsync(db, "Pretendo visitar o Farol.");
        var ingestion = Ingestion(db);
        await ingestion.ApplyAsync(intentSource, Input(intentMessage, [], []), new(
            [Proposal("Teodora pretende visitar o Farol.", "Pretendo visitar o Farol", intentMessage.Id, mode: "intended")]), default);
        var intention = await db.MemoryRecords.SingleAsync();
        var (source, message) = await SourceAsync(db, "Visitei o Farol ontem.");
        var summary = await ingestion.ApplyAsync(source, Input(message, [new("m1", intention)], []), new(
        [
            Proposal("Teodora visitou o Farol.", "Visitei o Farol", message.Id,
                effects: [new("m1", "realizes")])
        ]), default);
        Assert.Equal(1, summary.Created);
        Assert.Equal(1, summary.Transitioned);
        Assert.Equal(1, await db.MemoryClaimLinks.CountAsync());
        var ended = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id != intention.Id && x.Status == MemoryStatus.Active && x.ValidUntil != null && x.Mode == MemoryMode.Intended);
        Assert.Equal(Now, ended.ValidUntil);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task AnAccentedOrUnsupportedRelationLabelNeverDropsTheClaim() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var ana = new MemoryEntity("Ana", "pessoa", Now);
        db.MemoryEntities.Add(ana);
        await db.SaveChangesAsync();
        var participants = new[] { OwnerParticipant(message.Id), Participant("p2", "colega", "Ana", "known", "e1", "com a Ana", message.Id) };
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], [new("e1", ana, [])]), new(
        [
            Proposal("Teodora faz ginástica com Ana.", "com a Ana", message.Id, participants: participants, label: new("p1", "p2", "faz ginástica com")),
            Proposal("Teodora conhece Ana.", "com a Ana", message.Id, participants: participants, label: new("p1", "p2", "知っている"))
        ]), default);
        Assert.Equal(2, summary.Created);
        Assert.Equal(1, summary.GraphMutations);
        Assert.Equal("FAZ_GINASTICA_COM", (await db.MemoryRelations.SingleAsync()).Predicate);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task RelationIsDerivedOnlyForStatedFirmActualClaimsWithResolvedEnds() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var ana = new MemoryEntity("Ana", "pessoa", Now);
        db.MemoryEntities.Add(ana);
        await db.SaveChangesAsync();
        var label = new MemoryClaimProposalLabel("p1", "p2", "trabalha com");
        var participants = new[] { OwnerParticipant(message.Id), Participant("p2", "colega", "Ana", "known", "e1", "com a Ana", message.Id) };
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], [new("e1", ana, [])]), new(
        [
            Proposal("Teodora trabalhou com Ana no projeto Farol.", "com a Ana", message.Id, participants: participants, label: label),
            Proposal("Teodora vai trabalhar com Ana no projeto Farol.", "com a Ana", message.Id, mode: "intended", participants: participants,
                label: label with { Relation = "planeja trabalhar com" }),
            new("Teodora talvez admire Ana.", "com a Ana", "new", null, "actual", "tentative", "stated", null, null, null, new(null, null, null, "unknown"),
                participants, label with { Relation = "admira" }, []),
            new("Segundo Ana, Teodora a conhece bem.", "com a Ana", "new", null, "actual", "firm", "reported", null, null, null, new(null, null, null, "unknown"),
                participants, label with { Relation = "conhece" }, [])
        ]), default);
        Assert.Equal(1, summary.GraphMutations);
        Assert.Single(await db.MemoryRelations.ToListAsync());
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task ExplicitRememberIsDeduplicatedWithoutAModelCall() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, "Guardar a planta do Farol.");
        var ingestion = Ingestion(db);
        var context = new ToolExecutionContext(source.ConversationId, message.Id, message.Content);
        var (first, firstDeduplicated) = await ingestion.RememberExplicitAsync("Teodora guarda a planta do Farol.", null, null, context, default);
        var (second, secondDeduplicated) = await ingestion.RememberExplicitAsync("Teodora guarda a planta do Farol.", null, null, context, default);
        Assert.False(firstDeduplicated);
        Assert.True(secondDeduplicated);
        Assert.Equal(first.Id, second.Id);
        Assert.Single(await db.MemoryRecords.ToListAsync());
        Assert.Equal(1, await db.MemoryParticipants.CountAsync(x => x.ClaimId == first.Id));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task ExcludedMessagesNeverReachTheModelInput() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var conversation = new Conversation();
        var earlier = conversation.AddMessage("user", "Frase antiga sobre o Farol.", Now.AddMinutes(-5));
        var current = conversation.AddMessage("user", Current, Now);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var store = new MemoryClaimStore(db);
        await store.ExcludeFromContextAsync([earlier.Id], "owner_request", Now, default);
        var source = new MemoryExtractionSource(conversation.Id, current.Id, Current, Now,
            [new("user", earlier.Content, earlier.Id)]);
        var input = await Ingestion(db).BuildInputAsync(source, default);
        Assert.NotNull(input);
        Assert.Empty(input!.Recent);
        await store.ExcludeFromContextAsync([current.Id], "owner_request", Now, default);
        Assert.Null(await Ingestion(db).BuildInputAsync(source, default));
    }, null);

    // Story from another domain: a balcony garden, a neighbour called Rosa named by two claims of one message.
    [NodePostgresTests.PostgresFact]
    public Task OnePersonNamedByTwoClaimsOfAMessageIsOneEntityAndQualificationIsKept() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var text = "Plantei tomates na varanda. A Rosa acha que não pegam sol suficiente.";
        var (source, message) = await SourceAsync(db, text);
        MemoryClaimProposalParticipant Rosa(string quote) => Participant("p2", "vizinha", "Rosa", "new", null, quote, message.Id);
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], []), new(
        [
            Proposal("Teodora plantou tomates na varanda.", "Plantei tomates na varanda", message.Id),
            new("Rosa acha que os tomates da varanda não pegam sol suficiente.", "A Rosa acha que não pegam sol suficiente", "new", null,
                "actual", "tentative", "reported", "p2", "A Rosa acha", null, new(null, null, null, "unknown"),
                [Rosa("A Rosa acha")], null, []),
            new("Rosa tem uma opinião sobre a varanda.", "A Rosa acha", "new", null,
                "actual", "tentative", "reported", "p2", null, null, new(null, null, null, "unknown"),
                [Rosa("A Rosa")], null, [])
        ]), default);
        Assert.Equal(3, summary.Created);
        Assert.Equal(1, await db.MemoryEntities.CountAsync(x => x.CanonicalName == "Rosa"));
        var opinion = await db.MemoryRecords.SingleAsync(x => x.Content.StartsWith("Rosa acha"));
        Assert.Equal(MemoryCertainty.Tentative, opinion.Certainty);
        Assert.Equal(MemoryBasis.Reported, opinion.Basis);
        Assert.NotNull(opinion.AttributedEntityId);
        Assert.Equal("A Rosa acha", opinion.AttributedText);
    }, null);

    // Story: a dentist appointment, then an explicit memory with a changed period must not be lost as a "duplicate".
    [NodePostgresTests.PostgresFact]
    public Task ExplicitRememberWithAnotherPeriodRevisesInsteadOfDeduplicating() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, "Consulta no dentista.");
        var ingestion = Ingestion(db);
        var context = new ToolExecutionContext(source.ConversationId, message.Id, message.Content);
        var (first, _) = await ingestion.RememberExplicitAsync("Teodora tem consulta no dentista.", Now.AddDays(1), null, context, default);
        var (second, deduplicated) = await ingestion.RememberExplicitAsync("Teodora tem consulta no dentista.", Now.AddDays(3), null, context, default);
        Assert.False(deduplicated);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(Now.AddDays(3), (await db.MemoryRecords.SingleAsync(x => x.Status == MemoryStatus.Active)).ValidFrom);
    }, null);

    // Story: a car service. The secret hides in a participant quote and in the condition, not in the claim text.
    [NodePostgresTests.PostgresFact]
    public Task SecretInAnyStoredFieldDropsTheClaim() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var text = "Levei o carro à oficina. Minha senha do app da oficina é hunter2";
        var (source, message) = await SourceAsync(db, text);
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], []), new(
        [
            Proposal("Teodora levou o carro à oficina.", "Levei o carro à oficina", message.Id,
                participants: [new("p1", "sujeito", "eu", Owner, null, "owner", null, "Minha senha do app da oficina é hunter2", message.Id.ToString())])
        ]), default);
        Assert.Equal(1, summary.SkipReasons!["secret"]);
        Assert.Empty(await db.MemoryRecords.ToListAsync());
    }, null);

    // Story: a gardener with many small claims must still see the neighbour who is in focus.
    [NodePostgresTests.PostgresFact]
    public Task PersonInFocusIsOfferedEvenWhenTheOwnerHasManyClaims() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, _) = await SourceAsync(db, "Ana revisou o cronograma do Farol.");
        var owner = new MemoryEntity(Owner, null, Now);
        owner.MarkOwner(Now);
        var ana = new MemoryEntity("Ana", "pessoa", Now);
        db.MemoryEntities.AddRange(owner, ana);
        await db.SaveChangesAsync();
        var store = new MemoryClaimStore(db);
        var anaClaim = new MemoryRecord("Ana coordena o cronograma do Farol.", null, null, Now.AddDays(-400));
        await store.CreateClaimAsync(anaClaim, [new MemoryParticipant(anaClaim.Id, ana.Id, "colega", null, null, null, MemoryParticipantLink.Resolved, Now)], Now, default);
        for (var i = 0; i < 300; i++)
        {
            var record = new MemoryRecord($"Teodora fez a tarefa {i} da lista de casa.", null, null, Now.AddMinutes(-i));
            await store.CreateClaimAsync(record, [new MemoryParticipant(record.Id, owner.Id, "sujeito", null, null, null, MemoryParticipantLink.Resolved, Now)], Now, default);
        }
        var input = await Ingestion(db).BuildInputAsync(source, default);
        Assert.NotNull(input);
        Assert.True(input!.Claims.Count <= 12);
        Assert.Contains(input.Claims, c => c.Record.Id == anaClaim.Id);
        Assert.Contains(input.Entities, e => e.Entity.Id == ana.Id);
    }, null);

    // Story: two neighbours named Ana. Both must be offered with facts that tell them apart; the name is short.
    [NodePostgresTests.PostgresFact]
    public Task ShortNamesAndHomonymsAreOfferedSeparatelyWithTheirFacts() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, _) = await SourceAsync(db, "Falei com a Ana ontem.");
        var first = new MemoryEntity("Ana", "pessoa", Now);
        var second = new MemoryEntity("Ana", "pessoa", Now);
        db.MemoryEntities.AddRange(first, second);
        await db.SaveChangesAsync();
        var store = new MemoryClaimStore(db);
        var firstFact = new MemoryRecord("Ana é vizinha do andar de cima.", null, null, Now.AddDays(-30));
        await store.CreateClaimAsync(firstFact, [new MemoryParticipant(firstFact.Id, first.Id, "pessoa", null, null, null, MemoryParticipantLink.Resolved, Now)], Now, default);
        var secondFact = new MemoryRecord("Ana trabalha no Farol.", null, null, Now.AddDays(-20));
        await store.CreateClaimAsync(secondFact, [new MemoryParticipant(secondFact.Id, second.Id, "pessoa", null, null, null, MemoryParticipantLink.Resolved, Now)], Now, default);
        var input = await Ingestion(db).BuildInputAsync(source, default);
        var offered = input!.Entities.Where(e => e.Entity.NormalizedName == "ANA").ToArray();
        Assert.Equal(2, offered.Length);
        Assert.All(offered, e => Assert.Single(e.Facts));
    }, null);

    // Story: a restricted neighbour, Davi. A new entity with the same name must not be learned around the restriction.
    [NodePostgresTests.PostgresFact]
    public Task NewPersonWithTheNameOfARestrictedOneIsNotLearned() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, "Trabalhei com o Davi ontem.");
        var rafa = new MemoryEntity("Davi", "pessoa", Now);
        db.MemoryEntities.Add(rafa);
        await db.SaveChangesAsync();
        db.MemoryRestrictions.Add(new MemoryRestriction(MemoryRestrictionKind.DoNotLearn, [rafa.Id], null, null, Now));
        await db.SaveChangesAsync();
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], []), new(
        [
            Proposal("Teodora trabalhou com Davi.", "com o Davi", message.Id,
                participants: [OwnerParticipant(message.Id), Participant("p2", "colega", "Davi", "new", null, "com o Davi", message.Id)])
        ]), default);
        Assert.Equal(1, summary.SkipReasons!["restricted"]);
        Assert.Equal(1, await db.MemoryEntities.CountAsync(x => x.NormalizedName == "DAVI"));
        Assert.Empty(await db.MemoryRecords.ToListAsync());
    }, null);

    // Story: "ela" said in one conversation must not be attached to a different "ela" met in another conversation.
    [NodePostgresTests.PostgresFact]
    public Task ContextualPronounIsNotLinkedToAPendingMentionFromAnotherConversation() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var ingestion = Ingestion(db);
        var (oldSource, oldMessage) = await SourceAsync(db, "Trabalhei no parque e encontrei ela.");
        await ingestion.ApplyAsync(oldSource, Input(oldMessage, [], []), new(
        [
            Proposal("Teodora encontrou uma pessoa no parque.", "encontrei ela", oldMessage.Id,
                participants: [OwnerParticipant(oldMessage.Id), Participant("p2", "vista", "ela", "unsure", null, "encontrei ela", oldMessage.Id)])
        ]), default);
        var joana = new MemoryEntity("Joana", "pessoa", Now);
        db.MemoryEntities.Add(joana);
        await db.SaveChangesAsync();
        var (source, message) = await SourceAsync(db, "Trabalhei com a Joana, e ela chegou cedo.");
        await ingestion.ApplyAsync(source, Input(message, [], [new("e1", joana, [])]), new(
        [
            Proposal("Teodora trabalhou com Joana.", "com a Joana", message.Id,
                participants: [OwnerParticipant(message.Id), Participant("p2", "colega", "Joana", "known", "e1", "com a Joana", message.Id)]),
            Proposal("Joana chegou cedo.", "ela chegou cedo", message.Id,
                participants: [Participant("p3", "sujeito", "ela", "known", "e1", "ela chegou cedo", message.Id)])
        ]), default);
        var pending = await db.MemoryParticipants.SingleAsync(x => x.Role == "vista");
        Assert.Equal(MemoryParticipantLink.Pending, pending.Link);
        Assert.Null(pending.EntityId);
    }, null);

    // Story: the person's own name links a pending mention from another conversation; a pronoun is never tied afterwards, not even inside its own conversation.
    [NodePostgresTests.PostgresFact]
    public Task AMentionThatIsTheEntitysNameLinksAnywhereAndAPronounIsNeverTiedAfterwards() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var ingestion = Ingestion(db);
        var (oldSource, oldMessage) = await SourceAsync(db, "Trabalhei no parque e encontrei a Joana.");
        await ingestion.ApplyAsync(oldSource, Input(oldMessage, [], []), new(
        [
            Proposal("Teodora encontrou uma pessoa no parque.", "encontrei a Joana", oldMessage.Id,
                participants: [OwnerParticipant(oldMessage.Id), Participant("p2", "vista", "Joana", "unsure", null, "encontrei a Joana", oldMessage.Id)])
        ]), default);
        var joana = new MemoryEntity("Joana", "pessoa", Now);
        db.MemoryEntities.Add(joana);
        var conversation = new Conversation();
        var first = conversation.AddMessage("user", "Trabalhei com a Joana.", Now);
        var second = conversation.AddMessage("user", "Chegou cedo.", Now.AddMinutes(1));
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var source = new MemoryExtractionSource(conversation.Id, first.Id, first.Content, Now, []);
        await ingestion.ApplyAsync(source, Input(first, [], [new("e1", joana, [])]), new(
        [
            Proposal("Teodora trabalhou com Joana.", "com a Joana", first.Id,
                participants: [OwnerParticipant(first.Id), Participant("p2", "colega", "Joana", "known", "e1", "com a Joana", first.Id)])
        ]), default);
        Assert.Equal(MemoryParticipantLink.Probable, (await db.MemoryParticipants.SingleAsync(x => x.Role == "vista")).Link);

        var (otherSource, otherMessage) = await SourceAsync(db, "Encontrei ela no mercado.");
        await ingestion.ApplyAsync(otherSource, Input(otherMessage, [], []), new(
        [
            Proposal("Teodora encontrou uma pessoa no mercado.", "encontrei ela", otherMessage.Id,
                participants: [OwnerParticipant(otherMessage.Id), Participant("p2", "vista", "ela", "unsure", null, "encontrei ela", otherMessage.Id)])
        ]), default);
        var sameConversation = new Conversation();
        var asked = sameConversation.AddMessage("user", "Encontrei ela no mercado.", Now);
        var answered = sameConversation.AddMessage("user", "Era a Joana, ela chegou cedo.", Now.AddMinutes(1));
        db.Conversations.Add(sameConversation);
        await db.SaveChangesAsync();
        await ingestion.ApplyAsync(new MemoryExtractionSource(sameConversation.Id, asked.Id, asked.Content, Now, []), Input(asked, [], []), new(
        [
            Proposal("Teodora encontrou uma pessoa na feira.", "encontrei ela", asked.Id,
                participants: [OwnerParticipant(asked.Id), Participant("p2", "vista", "ela", "unsure", null, "encontrei ela", asked.Id)])
        ]), default);
        await ingestion.ApplyAsync(new MemoryExtractionSource(sameConversation.Id, answered.Id, answered.Content, Now.AddMinutes(1), []),
            Input(answered, [], [new("e1", joana, [])]), new(
        [
            Proposal("Joana chegou cedo.", "ela chegou cedo", answered.Id,
                participants: [Participant("p3", "sujeito", "ela", "known", "e1", "ela chegou cedo", answered.Id)])
        ]), default);
        var vista = await db.MemoryParticipants.Where(x => x.Role == "vista" && x.NormalizedMention == "ELA").ToArrayAsync();
        Assert.Equal(2, vista.Length);
        // The same word inside one conversation may be somebody else: only the reading of the later message can settle it, claim by claim.
        Assert.All(vista, x => Assert.True(x.Link == MemoryParticipantLink.Pending && x.EntityId is null));
    }, null);

    // Story: a repeated statement with other wording, against a target offered to the model, adds evidence only.
    [NodePostgresTests.PostgresFact]
    public Task ReinforceWithAValidTargetAddsEvidenceWithoutANewClaim() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var ingestion = Ingestion(db);
        await ingestion.ApplyAsync(source, Input(message, [], []), new(
            [Proposal("Teodora trabalhou no projeto Farol em janeiro.", "Trabalhei no projeto Farol em janeiro", message.Id)]), default);
        var first = await db.MemoryRecords.SingleAsync();
        var summary = await ingestion.ApplyAsync(source, Input(message, [new("m1", first)], []), new(
            [Proposal("Teodora esteve no projeto Farol em janeiro.", "Trabalhei no projeto Farol em janeiro", message.Id,
                operation: "reinforce", target: "m1")]), default);
        Assert.Equal(1, summary.Reinforced);
        Assert.Equal(0, summary.Created);
        var only = await db.MemoryRecords.SingleAsync();
        Assert.Equal(first.Id, only.Id);
        Assert.NotNull(only.LastConfirmedAt);
    }, null);

    // Story: an intention with a future start is ended when the owner reports it done.
    [NodePostgresTests.PostgresFact]
    public Task IntentionWithAFutureStartIsEndedByRealization() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var intention = new MemoryRecord("Teodora pretende visitar o Farol.", Now.AddDays(10), null, Now,
            new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        await new MemoryClaimStore(db).CreateClaimAsync(intention, [], Now, default);
        var (source, message) = await SourceAsync(db, "Visitei o Farol ontem.");
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [new("m1", intention)], []), new(
            [Proposal("Teodora visitou o Farol.", "Visitei o Farol", message.Id, effects: [new("m1", "realizes")])]), default);
        Assert.Equal(1, summary.Transitioned);
        var ended = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Status == MemoryStatus.Active && x.Mode == MemoryMode.Intended);
        Assert.Equal(Now, ended.ValidUntil);
    }, null);

    // Story: a message from two days earlier, in another conversation, arrives after a later statement of the same claim.
    [NodePostgresTests.PostgresFact]
    public Task ALateOlderMessageAddsEvidenceButNeverSupersedesALaterStatement() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var ingestion = Ingestion(db);
        await ingestion.ApplyAsync(source, Input(message, [], []), new(
            [Proposal("Teodora trabalhou no projeto Farol em janeiro.", "Trabalhei no projeto Farol em janeiro", message.Id)]), default);
        var first = await db.MemoryRecords.SingleAsync();
        var older = new Conversation();
        var olderMessage = older.AddMessage("user", "Trabalhei no projeto Farol em dezembro.", Now.AddDays(-2));
        db.Conversations.Add(older);
        await db.SaveChangesAsync();
        var lateSource = new MemoryExtractionSource(older.Id, olderMessage.Id, olderMessage.Content, Now.AddDays(-2), []);
        var summary = await ingestion.ApplyAsync(lateSource, Input(olderMessage, [new("m1", first)], []), new(
            [Proposal("Teodora trabalhou no projeto Farol em dezembro.", "Trabalhei no projeto Farol em dezembro", olderMessage.Id,
                operation: "revise", target: "m1")]), default);
        Assert.Equal(0, summary.Transitioned);
        var active = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Status == MemoryStatus.Active);
        Assert.Equal(first.Id, active.Id);
        Assert.Equal(2, await db.MemoryEvidences.CountAsync(x => x.MemoryId == first.Id));
    }, null);

    // Story: a retried message must not create the same person twice.
    [NodePostgresTests.PostgresFact]
    public Task ARetriedMessageDoesNotDuplicateAPersonItCreated() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, "Trabalhei com o Tiago ontem.");
        var ingestion = Ingestion(db);
        var proposal = Proposal("Teodora trabalhou com Tiago.", "com o Tiago", message.Id,
            participants: [OwnerParticipant(message.Id), Participant("p2", "colega", "Tiago", "new", null, "com o Tiago", message.Id)]);
        await ingestion.ApplyAsync(source, Input(message, [], []), new([proposal]), default);
        await ingestion.ApplyAsync(source, Input(message, [], []), new([proposal]), default);
        Assert.Equal(1, await db.MemoryEntities.CountAsync(x => x.NormalizedName == "TIAGO"));
        Assert.Single(await db.MemoryRecords.ToListAsync());
    }, null);

    // Story: the owner corrects a remembered claim through memory_update. The new version keeps its participants and lineage.
    [NodePostgresTests.PostgresFact]
    public Task MemoryUpdateOfAClaimKeepsItsParticipantsAndLineage() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var ingestion = Ingestion(db);
        await ingestion.ApplyAsync(source, Input(message, [], []), new(
            [Proposal("Teodora trabalhou no projeto Farol em janeiro.", "Trabalhei no projeto Farol em janeiro", message.Id)]), default);
        var first = await db.MemoryRecords.SingleAsync();
        var store = new MemoryStore(db);
        await store.WriteAsync(async s => { await s.ObserveAsync(source.ConversationId, [first], "memory_search", Now, default); return true; }, default);
        var memory = new MemoryService(store, new FixedClock(Now), new AegisMetrics(), null, null, null,
            new MemoryAutomaticOptions { ClaimsEnabled = true, OwnerName = Owner }, ingestion, new MemoryClaimStore(db));
        var context = new ToolExecutionContext(source.ConversationId, message.Id, message.Content);
        var updated = await memory.UpdateAsync(first.Id, "Teodora trabalhou no projeto Farol em fevereiro.", null, null, context, default);
        var current = await db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == updated.Id);
        Assert.Equal(first.LineageId ?? first.Id, current.LineageId);
        Assert.Equal(MemoryBasis.Stated, current.Basis);
        Assert.Equal(1, await db.MemoryParticipants.CountAsync(x => x.ClaimId == current.Id));
    }, null);

    // Story: "yesterday" is one whole day, and a wordy role is only a label. Neither may cost the fact.
    [NodePostgresTests.PostgresFact]
    public Task AOneDayEventWithAWordyRoleIsLearned() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, "Almocei com a Noêmia ontem.");
        var proposal = Proposal("Teodora almoçou com Noêmia.", "Almocei com a Noêmia ontem", message.Id,
            participants: [OwnerParticipant(message.Id), Participant("p2", "pessoa que acompanhou a proprietária durante o almoço", "Noêmia", "new", null,
                "com a Noêmia", message.Id)]) with { Time = new("2026-11-09", "2026-11-09", "ontem", "exact") };
        await Ingestion(db).ApplyAsync(source, Input(message, [], []), new([proposal]), default);
        var claim = await db.MemoryRecords.SingleAsync();
        Assert.Equal(TimeSpan.FromDays(1), claim.ValidUntil - claim.ValidFrom);
        var role = (await db.MemoryParticipants.SingleAsync(x => x.Mention == "Noêmia")).Role;
        Assert.Equal("pessoa que acompanhou a proprietária", role);
    }, null);

    // Story: a message from years ago is processed today. The fact keeps the date it was told and stays behind newer ones.
    [NodePostgresTests.PostgresFact]
    public Task AnOldMessageProcessedTodayKeepsItsOwnDate() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var told = Now.AddYears(-3);
        var conversation = new Conversation();
        var message = conversation.AddMessage("user", "Trabalhei na padaria Aurora", told);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var source = new MemoryExtractionSource(conversation.Id, message.Id, message.Content, told, []);
        await Ingestion(db).ApplyAsync(source, Input(message, [], []), new(
            [Proposal("Teodora trabalha na padaria Aurora.", "Trabalhei na padaria Aurora", message.Id)]), default);
        db.ChangeTracker.Clear();
        var claim = await db.MemoryRecords.SingleAsync();
        Assert.Equal(told, claim.LastConfirmedAt);
        Assert.Contains("contado em " + told.UtcDateTime.ToString("yyyy-MM-dd"), MemoryClaimRetriever.FormatLine(claim, new Dictionary<Guid, string>(), Now));

        var owner = await db.MemoryEntities.SingleAsync(x => x.IsOwner);
        var claims = new MemoryClaimStore(db);
        var recent = new MemoryRecord("Teodora trabalha na livraria Sol", null, null, Now.AddYears(-1), claim.ToAttributes());
        await claims.CreateClaimAsync(recent, [new MemoryParticipant(recent.Id, owner.Id, "sujeito", null, null, null, MemoryParticipantLink.Resolved, Now)], Now, default);
        var ordered = await claims.ClaimsForEntitiesAsync([owner.Id], Now, null, 10, default);
        Assert.Equal([recent.Id, claim.Id], ordered.Select(x => x.Id));
    }, null);

    // A provider that ignores the schema bound returns one claim too many: the first ones are applied, the extra one is counted.
    [NodePostgresTests.PostgresFact]
    public Task ClaimsOverTheLimitKeepTheFirstOnesAndCountTheExtraOne() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var (source, message) = await SourceAsync(db, Current);
        var proposals = Enumerable.Range(1, MemoryAutomaticOptions.MaxClaims + 1)
            .Select(i => Proposal($"Teodora fez a tarefa número {i} do projeto Farol.", "projeto Farol", message.Id))
            .ToArray();
        var summary = await Ingestion(db).ApplyAsync(source, Input(message, [], []), new(proposals), default);
        Assert.Equal(MemoryAutomaticOptions.MaxClaims, summary.Created);
        Assert.Equal(1, summary.Skipped);
        Assert.Equal(1, summary.SkipReasons!["claims_over_limit"]);
        var texts = await db.MemoryRecords.Select(x => x.Content).ToListAsync();
        Assert.Equal(MemoryAutomaticOptions.MaxClaims, texts.Count);
        Assert.Contains(texts, t => t.Contains($"número {MemoryAutomaticOptions.MaxClaims} "));
        Assert.DoesNotContain(texts, t => t.Contains($"número {MemoryAutomaticOptions.MaxClaims + 1} "));
    }, null);

    internal static MemoryClaimIngestionService Ingestion(AegisDbContext db, string owner = Owner, DateTimeOffset? at = null)
    {
        var clock = new FixedClock(at ?? Now);
        var store = new MemoryStore(db);
        var semantic = new MemorySemanticSearch(store, new NoEmbedding(), new NoVectors(),
            new MemorySemanticOptions { Enabled = false }, clock, new AegisMetrics());
        return new(store, new MemoryClaimStore(db), semantic, clock, new AegisMetrics(),
            new MemoryAutomaticOptions { ClaimsEnabled = true, OwnerName = owner });
    }

    private static async Task<(MemoryExtractionSource Source, ChatMessage Message)> SourceAsync(AegisDbContext db, string text)
    {
        var conversation = new Conversation();
        var message = conversation.AddMessage("user", text, Now);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        return (new MemoryExtractionSource(conversation.Id, message.Id, text, Now, []), message);
    }

    private static MemoryClaimExtractionInput Input(ChatMessage message, IReadOnlyList<MemoryClaimCandidate> claims,
        IReadOnlyList<MemoryClaimEntityCandidate> entities) =>
        new(Owner, message.Id, message.Content, Now, [], claims, entities);

    private static MemoryClaimProposalParticipant OwnerParticipant(Guid quoteMessage) =>
        new("p1", "sujeito", "eu", Owner, null, "owner", null, "Trabalhei", quoteMessage.ToString());

    private static MemoryClaimProposalParticipant Participant(string key, string role, string mention, string identity,
        string? entity, string quote, Guid quoteMessage) =>
        new(key, role, mention, mention, null, identity, entity, quote, quoteMessage.ToString());

    private static MemoryClaimProposal Proposal(string text, string quote, Guid quoteMessage, string operation = "new",
        string? target = null, string mode = "actual", IReadOnlyList<MemoryClaimProposalParticipant>? participants = null,
        MemoryClaimProposalLabel? label = null, IReadOnlyList<MemoryClaimProposalEffect>? effects = null) =>
        new(text, quote, operation, target, mode, "firm", "stated", null, null, null,
            new(null, null, null, "unknown"), participants ?? [OwnerParticipant(quoteMessage)], label, effects ?? []);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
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
