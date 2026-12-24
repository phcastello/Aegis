// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Who a message is about: the first reading, the second one, what the code accepts and what the sentence says. All names are invented.
public sealed class MemoryReferenceTests
{
    internal static readonly DateTimeOffset Now = new(2026, 12, 24, 18, 44, 0, TimeSpan.Zero);
    private const string Owner = "Luís";

    [Fact]
    public void PartOfANameIsOnlyACandidate()
    {
        var fernanda = new MemoryEntity("Lia Fernanda", "person", Now);
        var beatriz = new MemoryEntity("Lia Beatriz", "person", Now);
        var farol = new MemoryEntity("Projeto Farol", "project", Now);
        var names = new MemoryNameIndex([(fernanda, "Lia Fernanda"), (beatriz, "Lia Beatriz"), (beatriz, "Bia"), (farol, "Projeto Farol")]);
        Assert.Equal([fernanda.Id, beatriz.Id], names.Parts(MemoryNameIndex.Words("o caio falou com a lia")).Single().Entities.ToHashSet());
        Assert.Equal(farol.Id, names.Parts(MemoryNameIndex.Words("o farol caiu")).Single().Entities.Single());
        Assert.Empty(names.Parts(MemoryNameIndex.Words("lia fernanda chegou")));
        Assert.False(names.Proves("Lia", fernanda.Id));
        Assert.False(names.Proves("ela", fernanda.Id));
        Assert.True(names.Proves("a LIA fernanda", fernanda.Id));
        Assert.True(names.Proves("Bia", beatriz.Id));
    }

    [Fact]
    public void ANameInsideALongerOneOrWithAHomonymProvesNobody()
    {
        var lia = new MemoryEntity("Lia", "person", Now);
        var other = new MemoryEntity("Lia Fernanda", "person", Now);
        Assert.False(new MemoryNameIndex([(lia, "Lia"), (other, "Lia Fernanda")]).Proves("Lia", lia.Id));
        var twin = new MemoryEntity("Lia", "person", Now);
        Assert.False(new MemoryNameIndex([(lia, "Lia"), (twin, "Lia")]).Proves("Lia", lia.Id));
        Assert.True(new MemoryNameIndex([(lia, "Lia")]).Proves("Lia", lia.Id));
    }

    [Theory]
    // Nobody identified: a name heard before gives way to the word that was said.
    [InlineData("Luís quer se aproximar da Lia Beatriz antes de julho.", null, "Pending", "Luís quer se aproximar da \"ela\" antes de julho.")]
    [InlineData("Luís quer se aproximar de \"ela\".", "Lia Fernanda", "Resolved", "Luís quer se aproximar de Lia Fernanda.")]
    [InlineData("Luís quer se aproximar de “Ela”.", "Lia Fernanda", "Probable", "Luís quer se aproximar de Lia Fernanda (não confirmado).")]
    [InlineData("Luís quer se aproximar da Lia Fernanda.", "Lia Fernanda", "Probable", "Luís quer se aproximar da Lia Fernanda (não confirmado).")]
    // The sentence and the link say different people: the link wins.
    [InlineData("Luís quer se aproximar da Lia Beatriz.", "Lia Fernanda", "Resolved", "Luís quer se aproximar da Lia Fernanda.")]
    // A place the model spelled out is not a person.
    [InlineData("\"ela\" vai morar em São Paulo.", null, "Pending", "\"ela\" vai morar em São Paulo.")]
    [InlineData("A irmã de Luís vai morar em São Paulo.", "Lia Fernanda", "Resolved", "A irmã de Luís vai morar em São Paulo.")]
    public void TheSentenceIsNeverSurerThanTheLink(string text, string? name, string link, string expected)
    {
        var fernanda = new MemoryEntity("Lia Fernanda", "person", Now);
        var beatriz = new MemoryEntity("Lia Beatriz", "person", Now);
        var city = new MemoryEntity("São Paulo", "place", Now);
        var names = new MemoryNameIndex([(fernanda, "Lia Fernanda"), (beatriz, "Lia Beatriz"), (city, "São Paulo")]);
        Assert.Equal(expected, MemoryClaimText.Reconcile(text, [new(name, "ela", Enum.Parse<MemoryParticipantLink>(link), name is null ? null : fernanda.EntityType)],
            "quero chegar mais perto dela, ela vai pra sp", "a namorada do téo é lia beatriz", Owner, names));
    }

    [Fact]
    public void ANameNobodyStoredButHeardInTheConversationGivesWayToo() =>
        Assert.Equal("Luís quer viajar com \"ela\".", MemoryClaimText.Reconcile("Luís quer viajar com Rita Moura.", [new(null, "ela", MemoryParticipantLink.Pending)],
            "quero viajar com ela", "o nome dela é rita moura", Owner, new([])));

    // The incident: the words are true, the person is not. The first reading left "ela" open and named someone in the sentence.
    [NodePostgresTests.PostgresFact]
    public Task SecondReadingNamesThePersonTheConversationIsAbout() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("o nome da namorada do téo é lia beatriz", "o caio ta me ajudando com a lia fernanda", "quero ir ganhando intimidade com ela aos poucos");
        var claim = await w.LearnAsync(source, input, "Luís quer ganhar intimidade com a Lia Beatriz.", "ela", "unsure", null, new("p1", "clear", w.Ref(input, w.Fernanda)));
        Assert.Contains("Lia Fernanda", claim.Content);
        Assert.DoesNotContain("Beatriz", claim.Content);
        Assert.Contains(await w.Claims.ActiveClaimsForEntitiesAsync([w.Fernanda.Id], Now, default), x => x.Id == claim.Id);
        Assert.DoesNotContain(await w.Claims.ActiveClaimsForEntitiesAsync([w.Beatriz.Id], Now, default), x => x.Id == claim.Id);
    });

    [Theory]
    [InlineData("person", "Lia Fernanda", "Lia Beatriz", "ela")]
    [InlineData("project", "Projeto Farol", "Projeto Vela", "ele")]
    [InlineData("organization", "Oficina Norte", "Oficina Sul", "essa empresa")]
    [InlineData("animal", "Nina", "Mel", "a gata")]
    [InlineData("object", "Monitor AOC", "Monitor LG", "o monitor")]
    public Task TrueQuoteWithTwoDifferentAnswersNamesNobody(string kind, string first, string second, string mention) => WithWorld(async w =>
    {
        var a = w.Entity(first, kind); var b = w.Entity(second, kind);
        await w.Db.SaveChangesAsync();
        var (source, input) = await w.SayAsync($"falei de {first}", $"e de {second}", $"{mention} mudou tudo ontem");
        var claim = await w.LearnAsync(source, input, $"{first} mudou tudo.", mention, "known", w.Ref(input, a), new("p1", "clear", w.Ref(input, b)));
        Assert.DoesNotContain(first, claim.Content);
        Assert.Contains($"\"{mention}\"", claim.Content);
        var link = await w.Db.MemoryParticipants.SingleAsync(x => x.ClaimId == claim.Id && x.Mention == mention);
        Assert.Equal((MemoryParticipantLink.Pending, null), (link.Link, link.EntityId));
    }, seedPeople: false);

    [NodePostgresTests.PostgresFact]
    public Task WithoutTheSecondReadingTheDoubtIsWritten() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("a lia beatriz chegou", "a lia fernanda também", "ela adora teatro");
        var claim = await w.LearnAsync(source, input, "Lia Fernanda adora teatro.", "ela", "known", w.Ref(input, w.Fernanda), null);
        Assert.Equal("Lia Fernanda (não confirmado) adora teatro.", claim.Content);
        Assert.Equal(MemoryParticipantLink.Probable, (await w.Db.MemoryParticipants.SingleAsync(x => x.ClaimId == claim.Id && x.Mention == "ela")).Link);
    });

    [NodePostgresTests.PostgresFact]
    public Task AWholeUniqueNameOrALoneCandidateNeedsNoSecondReading() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("a lia beatriz chegou", "e a lia fernanda?", "a lia fernanda adora teatro");
        await w.LearnAsync(source, input, "Lia Fernanda adora teatro.", "a lia fernanda", "known", w.Ref(input, w.Fernanda), null);
        var (alone, lone) = await w.SayAsync("a lia fernanda chegou", "que bom", "ela adora cinema");
        var claim = await w.LearnAsync(alone, lone, "Lia Fernanda adora cinema.", "ela", "known", w.Ref(lone, w.Fernanda), null);
        Assert.Equal(0, w.Client.Readings);
        Assert.Equal("Lia Fernanda adora cinema.", claim.Content);
    });

    [NodePostgresTests.PostgresFact]
    public Task ANewPersonUnderPartOfAKnownNameIsReadAgain() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("o caio falou da lia fernanda", "legal", "a lia adora teatro");
        var claim = await w.LearnAsync(source, input, "Lia adora teatro.", "a lia", "new", null, new("p1", "clear", w.Ref(input, w.Fernanda)), name: "Lia");
        Assert.Contains(await w.Claims.ActiveClaimsForEntitiesAsync([w.Fernanda.Id], Now, default), x => x.Id == claim.Id);
        Assert.False(await w.Db.MemoryEntities.AnyAsync(x => x.CanonicalName == "Lia"));
        var (other, again) = await w.SayAsync("oi", "oi", "conheci outra lia na academia");
        await w.LearnAsync(other, again, "Luís conheceu uma Lia na academia.", "outra lia", "new", null, new("p1", "none", null), name: "Lia");
        Assert.True(await w.Db.MemoryEntities.AnyAsync(x => x.CanonicalName == "Lia"));
    });

    [NodePostgresTests.PostgresFact]
    public Task CandidatesComeFromTheConversationAndFromPartOfAName() => WithWorld(async w =>
    {
        await w.FactAsync(w.Fernanda, "Lia Fernanda é amiga do Caio.", Now.AddDays(-300), "AMIGA_DE", w.Caio);
        for (var i = 0; i < 4; i++) await w.FactAsync(w.Fernanda, $"Lia Fernanda comeu bolo número {i}.", Now.AddDays(-i));
        var (_, input) = await w.SayAsync("o caio falou bem de mim", "de quem?", "a lia perguntou de mim");
        Assert.Contains(input.Entities, x => x.Entity.Id == w.Fernanda.Id);
        Assert.Contains(input.Entities, x => x.Entity.Id == w.Beatriz.Id);
        Assert.Contains(w.Ref(input, w.Caio), input.Recent[0].About!);
        Assert.Contains("Lia Fernanda é amiga do Caio.", input.Entities.Single(x => x.Entity.Id == w.Fernanda.Id).Facts);
    });

    // What an earlier message was found to be about guides the next ones.
    [NodePostgresTests.PostgresFact]
    public Task AnEarlierReadingOfTheConversationIsOffered() => WithWorld(async w =>
    {
        var conversation = new Conversation();
        var before = conversation.AddMessage("user", "a lia é muito religiosa", Now.AddMinutes(-8));
        var now = conversation.AddMessage("user", "ela vai viajar", Now);
        w.Db.Conversations.Add(conversation);
        await w.Db.SaveChangesAsync();
        await w.FactAsync(w.Fernanda, "Lia Fernanda é religiosa.", Now.AddMinutes(-8), message: before);
        var input = (await w.Ingestion.BuildInputAsync(new(conversation.Id, now.Id, now.Content, Now, [new("user", before.Content, before.Id)]), default))!;
        Assert.Equal([w.Ref(input, w.Fernanda)], input.Recent.Single().About!);
        Assert.Contains(input.Claims, x => x.Record.Content == "Lia Fernanda é religiosa.");
    });

    // "ela" of one message is not "ela" of another, not even in the same conversation.
    [NodePostgresTests.PostgresFact]
    public Task AnOpenPronounIsNeverTiedAfterwardsButANameIs() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("a lia beatriz e a lia fernanda vieram", "legal", "ela me contou um segredo da Dora");
        var open = await w.LearnAsync(source, input, "\"ela\" contou um segredo a Luís.", "ela", "unsure", null, new("p1", "ambiguous", null));
        var next = await w.NextAsync(source, "mudando de assunto, a lia beatriz foi embora. ela chorou");
        await w.LearnAsync(next.Source, next.Input, "Lia Beatriz chorou.", "ela", "known", w.Ref(next.Input, w.Beatriz), new("p1", "clear", w.Ref(next.Input, w.Beatriz)));
        Assert.Equal(MemoryParticipantLink.Pending, (await w.Db.MemoryParticipants.AsNoTracking().SingleAsync(x => x.ClaimId == open.Id && x.Mention == "ela")).Link);

        w.Db.MemoryParticipants.Add(new(open.Id, null, "dona do segredo", "Dora", null, null, MemoryParticipantLink.Pending, Now));
        var dora = w.Entity("Dora", "person");
        await w.Db.SaveChangesAsync();
        var named = await w.SayAsync("oi", "oi", "a dora é minha tia");
        await w.LearnAsync(named.Source, named.Input, "Dora é tia de Luís.", "dora", "known", w.Ref(named.Input, dora), null);
        Assert.Equal(dora.Id, (await w.Db.MemoryParticipants.AsNoTracking().SingleAsync(x => x.ClaimId == open.Id && x.Mention == "Dora")).EntityId);
    });

    [NodePostgresTests.PostgresFact]
    public Task ALaterExplanationReplacesTheOpenClaim() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("a lia beatriz e a lia fernanda vieram", "legal", "ela vai morar fora");
        var open = await w.LearnAsync(source, input, "\"ela\" vai morar fora.", "ela", "unsure", null, new("p1", "ambiguous", null));
        var next = await w.NextAsync(source, "tava falando da lia fernanda");
        var target = next.Input.Claims.Single(x => x.Record.Id == open.Id).Ref;
        var fixedClaim = await w.LearnAsync(next.Source, next.Input, "Lia Fernanda vai morar fora.", "lia fernanda", "known", w.Ref(next.Input, w.Fernanda), null,
            operation: "correct", target: target);
        Assert.Equal(MemoryStatus.Superseded, (await w.Db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == open.Id)).Status);
        Assert.Contains(await w.Claims.ActiveClaimsForEntitiesAsync([w.Fernanda.Id], Now, default), x => x.Id == fixedClaim.Id);
    });

    [NodePostgresTests.PostgresFact]
    public Task ADeclaredNameBecomesAnAliasUnlessSomeoneHasIt() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("oi", "oi", "o caio se chama carlos rocha");
        await w.LearnAsync(source, input, "Caio se chama Carlos Rocha.", "caio", "known", w.Ref(input, w.Caio), null, alias: "carlos rocha");
        Assert.Equal(w.Caio.Id, (await w.Db.MemoryEntityAliases.SingleAsync(x => x.NormalizedAlias == "CARLOS ROCHA")).EntityId);
        var (other, taken) = await w.SayAsync("oi", "oi", "o caio também é lia beatriz");
        await w.LearnAsync(other, taken, "Caio também usa o nome Lia Beatriz.", "caio", "known", w.Ref(taken, w.Caio), null, alias: "lia beatriz");
        Assert.False(await w.Db.MemoryEntityAliases.AnyAsync(x => x.NormalizedAlias == "LIA BEATRIZ"));
    });

    [NodePostgresTests.PostgresFact]
    public Task TheTraceExplainsTheLinkWithoutKeepingTexts() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("a lia beatriz chegou", "a lia fernanda também", "ela adora teatro");
        await w.LearnAsync(source, input, "Lia Beatriz adora teatro.", "ela", "known", w.Ref(input, w.Beatriz), new("p1", "clear", w.Ref(input, w.Fernanda)));
        var trace = w.Last.Trace!;
        var link = trace.Claims.Single().People.Single();
        Assert.Equal((w.Beatriz.Id, "known", "clear", w.Fernanda.Id, null, "Pending"), (link.First, link.FirstIdentity, link.Verdict, link.Second, link.EntityId, link.Link));
        Assert.Equal("scripted", trace.Model);
        Assert.True(trace.Claims.Single().SentenceChanged);
        Assert.DoesNotContain("teatro", System.Text.Json.JsonSerializer.Serialize(trace));
    });

    [NodePostgresTests.PostgresFact]
    public Task ADateWithoutOffsetIsADayWhereTheOwnerLives() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("oi", "oi", "o caio casou em 3 de maio");
        var claim = await w.LearnAsync(source, input, "Caio casou.", "caio", "known", w.Ref(input, w.Caio), null, time: new("2026-05-03", "2026-05-03", null, "exact"));
        Assert.Equal(new DateTimeOffset(2026, 5, 3, 3, 0, 0, TimeSpan.Zero), claim.ValidFrom);
        Assert.Equal(new DateTimeOffset(2026, 5, 4, 3, 0, 0, TimeSpan.Zero), claim.ValidUntil);
    });

    // The sentence names someone the list of people forgot: said in the message it is a fact, brought by the model it follows the rest of the message.
    [NodePostgresTests.PostgresFact]
    public Task SomeoneNamedOnlyInTheSentenceIsTiedToo() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("a lia fernanda viaja em março", "Certo.", "eu e o caio vamos nos mudar quando ela voltar");
        w.Client.Verdict = new("p1", "clear", w.Ref(input, w.Fernanda));
        MemoryClaimProposalParticipant Ela(string key) => new(key, "viajante", "ela", null, null, "unsure", null, "ela", input.CurrentMessageId.ToString());
        MemoryClaimProposalParticipant Eu() => new("o", "sujeito", "eu", null, null, "owner", null, "eu", input.CurrentMessageId.ToString());
        MemoryClaimProposal Claim(string text, params MemoryClaimProposalParticipant[] people) => new(text, input.Current, "new", null, "intended", "firm", "stated", null, null, null,
            new(null, null, null, "unknown"), people, null, []);
        var output = new MemoryClaimExtractionOutput([Claim("Lia Fernanda vai viajar e voltar.", Ela("a")), Claim("Luís e Caio vão se mudar quando Lia Fernanda voltar.", Eu()),
            Claim("Luís vai se mudar perto de Lia Beatriz.", Eu())]) { Model = "scripted" };
        var summary = await w.Ingestion.ApplyAsync(source, input, output, default, await w.Ingestion.ReviewAsync(w.Client, input, output, default));
        Assert.True(summary.Created == 3, string.Join(",", summary.SkipReasons!.Select(x => x.Key)));
        var ids = summary.Trace!.Claims.Select(x => x.ClaimId!.Value).ToArray();
        async Task<(Guid?, MemoryParticipantLink)[]> People(Guid id) => (await w.Db.MemoryParticipants.AsNoTracking().Where(x => x.ClaimId == id).ToArrayAsync()).Select(x => (x.EntityId, x.Link)).ToArray();
        var second = await People(ids[1]);
        Assert.Contains((w.Fernanda.Id, MemoryParticipantLink.Resolved), second);
        Assert.Contains((w.Caio.Id, MemoryParticipantLink.Resolved), second);
        Assert.Contains((w.Beatriz.Id, MemoryParticipantLink.Probable), await People(ids[2]));
        Assert.Contains("Lia Beatriz (não confirmado)", (await w.Db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == ids[2])).Content);
    });

    [Theory]
    [InlineData("2015", "2018", "2015-01-01T02:00Z", "2019-01-01T02:00Z")] // summer time still existed
    [InlineData("2026-03", "2026-03", "2026-03-01T03:00Z", "2026-04-01T03:00Z")]
    [InlineData("março", null, null, null)]
    [InlineData("2027-05-01", "2027-02-01", null, null)]
    public Task ADateCostsTheDateNeverTheFact(string from, string? until, string? starts, string? ends) => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("a lia fernanda morou fora");
        var claim = await w.LearnAsync(source, input, "Lia Fernanda morou fora.", "a lia fernanda", "known", w.Ref(input, w.Fernanda), null, time: new(from, until, "o que foi dito", "approximate"));
        Assert.Equal((starts is null ? null : DateTimeOffset.Parse(starts), ends is null ? null : DateTimeOffset.Parse(ends)), (claim.ValidFrom, claim.ValidUntil));
        Assert.Equal("o que foi dito", claim.TimeText);
    });

    // "desistiu" written as a new version of the plan: the plan is closed in its own history and the outcome is another fact.
    [NodePostgresTests.PostgresFact]
    public Task WhatEndsAPlanIsAFactOfItsOwn() => WithWorld(async w =>
    {
        var plan = new MemoryRecord("Lia Fernanda vai estudar fora.", null, null, Now.AddDays(-30), new(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, "março de 2027", MemoryTimePrecision.Approximate));
        await w.Claims.CreateClaimAsync(plan, [new(plan.Id, w.Fernanda.Id, "sujeito", "Lia Fernanda", null, null, MemoryParticipantLink.Resolved, Now)], Now.AddDays(-30), default);
        var (source, input) = await w.SayAsync("a lia fernanda desistiu de estudar fora");
        var known = input.Claims.Single(x => x.Record.Id == plan.Id).Ref;
        MemoryClaimProposal Claim(string effect) => new("Lia Fernanda desistiu de estudar fora.", input.Current, "revise", known, "actual", "firm", "stated", null, null, null, new(null, null, null, "unknown"),
            [new("a", "sujeito", "lia fernanda", null, null, "known", w.Ref(input, w.Fernanda), "lia fernanda", input.CurrentMessageId.ToString())], null, [new(known, effect)]);
        var summary = await w.Ingestion.ApplyAsync(source, input, new([Claim("abandons")]), default);
        Assert.Equal((1, 0), (summary.Created, summary.Skipped));
        var active = await w.Db.MemoryRecords.AsNoTracking().Where(x => x.Status == MemoryStatus.Active).ToArrayAsync();
        Assert.Equal(source.ObservedAt, active.Single(x => x.Mode == MemoryMode.Intended).ValidUntil);
        Assert.Contains(active, x => x.Mode == MemoryMode.Actual && x.Content.Contains("desistiu"));
        Assert.Equal(MemoryClaimEffect.Abandons, (await w.Db.MemoryClaimLinks.AsNoTracking().SingleAsync()).Effect);
    });

    // An outcome told days later: neither the planned day nor the day it was told becomes the day it happened.
    [NodePostgresTests.PostgresFact]
    public Task ARealizedPlanDoesNotTakeTheDayItWasTold() => WithWorld(async w =>
    {
        var plan = await w.PlanAsync("Lia Fernanda vai ao dentista.", Now.AddDays(-10), Now.AddDays(-9), MemoryTimePrecision.Exact);
        var (source, input) = await w.SayAsync("a lia fernanda foi ao dentista");
        Assert.Equal(0, (await w.EffectAsync(source, input, plan, "Lia Fernanda foi ao dentista.", "realizes")).Skipped);
        var (closed, outcome) = await w.StandingAsync(plan);
        Assert.Equal(MemoryClaimEffect.Realizes, outcome);
        Assert.Equal("realizado; data do fato desconhecida", MemoryTimePhrase.ForModel(closed, Now, outcome));
        Assert.Equal("Realizado", MemoryTimePhrase.ForMap(closed, Now, outcome));
    });

    [NodePostgresTests.PostgresFact]
    public Task APlanTakenUpAgainIsOpenEvenAfterItsNewDatePasses() => WithWorld(async w =>
    {
        var plan = await w.PlanAsync("Lia Fernanda vai viajar.", null, null, MemoryTimePrecision.Unknown);
        var (source, input) = await w.SayAsync("a lia fernanda vai viajar", "que bom", "a lia fernanda desistiu de viajar");
        // The plan had been told in this conversation, so its ended version is still offered in it.
        w.Db.MemoryEvidences.Add(new(plan.Id, MemorySourceKind.UserStatement, source.ConversationId, source.Recent[0].MessageId, Now.AddDays(-30), Now.AddDays(-30)));
        await w.Db.SaveChangesAsync();
        await w.EffectAsync(source, input, plan, "Lia Fernanda desistiu de viajar.", "abandons");
        var (closed, outcome) = await w.StandingAsync(plan);
        Assert.Equal(MemoryClaimEffect.Abandons, outcome);
        Assert.Empty(await w.Claims.OpenIntentionsAsync([w.Fernanda.Id], Now.AddDays(1), 10, default));

        var (again, next) = await w.NextAsync(source, "a lia fernanda voltou atrás, vai viajar em março");
        var known = next.Claims.Single(x => x.Record.Id == closed.Id).Ref;
        var summary = await MemoryClaimIngestionTests.Ingestion(w.Db, Owner, again.ObservedAt.AddMinutes(1)).ApplyAsync(again, next, new([new("Lia Fernanda vai viajar em março.", next.Current, "revise", known, "intended", "firm", "stated", null, null, null,
            new("2027-03", "2027-03", null, "approximate"), [new("a", "sujeito", "lia fernanda", null, null, "known", w.Ref(next, w.Fernanda), "lia fernanda", next.CurrentMessageId.ToString())], null, [])]), default);
        Assert.Equal(0, summary.Skipped);
        (var open, outcome) = await w.StandingAsync(plan);
        Assert.Null(outcome);
        Assert.StartsWith("planejado", MemoryTimePhrase.ForModel(open, Now, outcome));
        var later = new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Contains(await w.Claims.OpenIntentionsAsync([w.Fernanda.Id], later, 10, default), x => x.Id == open.Id);
        Assert.Contains(await w.Claims.ActiveClaimsForEntitiesAsync([w.Fernanda.Id], later, default), x => x.Id == open.Id);
        Assert.Contains(await w.Claims.ClaimsForEntitiesAsync([w.Fernanda.Id], later, null, 10, default), x => x.Id == open.Id);
    });

    [NodePostgresTests.PostgresFact]
    public Task AnOutcomeIsGoneWithTheClaimThatToldIt() => WithWorld(async w =>
    {
        var plan = await w.PlanAsync("Lia Fernanda vai viajar.", null, null, MemoryTimePrecision.Unknown);
        var (source, input) = await w.SayAsync("a lia fernanda desistiu de viajar");
        await w.EffectAsync(source, input, plan, "Lia Fernanda desistiu de viajar.", "abandons");
        var told = (await w.Db.MemoryClaimLinks.AsNoTracking().SingleAsync()).SourceClaimId;
        await w.Claims.EraseLineageAsync(told, MemoryForgetReason.OwnerRequest, Now, default);
        await w.Db.SaveChangesAsync();
        Assert.Null((await w.StandingAsync(plan)).Outcome);
    });

    [NodePostgresTests.PostgresFact]
    public Task AnOldMessageDoesNotEndAPlanRestatedLater() => WithWorld(async w =>
    {
        var plan = await w.PlanAsync("Lia Fernanda vai viajar.", null, null, MemoryTimePrecision.Unknown);
        var (source, input) = await w.SayAsync("a lia fernanda desistiu de viajar");
        w.Db.MemoryEvidences.Add(new(plan.Id, MemorySourceKind.UserStatement, source.ConversationId, source.UserMessageId, Now.AddDays(1), Now.AddDays(1)));
        await w.Db.SaveChangesAsync();
        await w.EffectAsync(source, input, plan, "Lia Fernanda desistiu de viajar.", "abandons");
        Assert.Empty(await w.Db.MemoryClaimLinks.AsNoTracking().ToArrayAsync());
        Assert.Null((await w.StandingAsync(plan)).Outcome);
    });

    [NodePostgresTests.PostgresFact]
    public Task APrecisionNobodyGaveIsUnknown() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("a lia fernanda morou fora no começo do ano");
        var claim = await w.LearnAsync(source, input, "Lia Fernanda morou fora.", "lia fernanda", "known", w.Ref(input, w.Fernanda), null, time: new("2026-01", "2026-03", null, null));
        Assert.Equal(MemoryTimePrecision.Unknown, claim.TimePrecision);
    });

    // The doubt between two people never opens a way around "do not learn about her".
    [Theory]
    [InlineData("ambiguous")]
    [InlineData("clear")]
    public Task ARestrictedPersonInDoubtIsStillRestricted(string verdict) => WithWorld(async w =>
    {
        await w.Claims.SetRestrictionAsync(MemoryRestrictionKind.DoNotLearn, w.Fernanda.Id, Now.AddDays(-1), default);
        var (source, input) = await w.SayAsync("a lia fernanda chegou", "a lia beatriz também", "a lia foi demitida");
        w.Client.Verdict = new("p1", verdict, verdict == "clear" ? w.Ref(input, w.Beatriz) : null);
        var output = new MemoryClaimExtractionOutput([new("Lia Fernanda foi demitida.", input.Current, "new", null, "actual", "firm", "stated", null, null, null, new(null, null, null, "unknown"),
            [new("a", "sujeito", "lia", null, null, "known", w.Ref(input, w.Fernanda), "lia", input.CurrentMessageId.ToString())], null, [])]);
        var summary = await w.Ingestion.ApplyAsync(source, input, output, default, await w.Ingestion.ReviewAsync(w.Client, input, output, default));
        Assert.Equal((0, 1), (summary.Created, summary.SkipReasons!.GetValueOrDefault("restricted")));
    });

    [NodePostgresTests.PostgresFact]
    public Task AClaimThatCannotBeReadIsDroppedAlone() => WithWorld(async w =>
    {
        var (source, input) = await w.SayAsync("a lia fernanda adora teatro");
        MemoryClaimProposal Claim(string text, string mention, string? until) => new(text, input.Current, "new", null, "actual", "firm", "stated", null, null, null, new(null, until, null, "exact"),
            [new("a", "sujeito", mention, null, null, "known", w.Ref(input, w.Fernanda), "lia fernanda", input.CurrentMessageId.ToString())], null, []);
        var summary = await w.Ingestion.ApplyAsync(source, input, new([Claim("Lia Fernanda adora teatro.", "lia fernanda", "9999-12-31"),
            Claim("Lia Fernanda gosta de peças.", new string('x', 201), null)]), default);
        Assert.Equal((1, 1), (summary.Created, summary.SkipReasons!.GetValueOrDefault("invalid_structure")));
    });

    internal static Task WithWorld(Func<World, Task> run, bool seedPeople = true) => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var world = new World(db);
        if (seedPeople) await world.SeedAsync();
        await run(world);
    }, null);

    internal sealed class World
    {
        public World(AegisDbContext db)
        {
            Db = db; Claims = new(db);
            Ingestion = MemoryClaimIngestionTests.Ingestion(db, Owner);
        }
        public AegisDbContext Db { get; }
        public MemoryClaimStore Claims { get; }
        public MemoryClaimIngestionService Ingestion { get; }
        public Script Client { get; } = new();
        public MemoryEntity Fernanda { get; private set; } = null!;
        public MemoryEntity Beatriz { get; private set; } = null!;
        public MemoryEntity Caio { get; private set; } = null!;
        public MemoryExtractionSummary Last { get; private set; } = null!;

        public MemoryEntity Entity(string name, string kind) { var e = new MemoryEntity(name, kind, Now); Db.MemoryEntities.Add(e); return e; }
        public async Task SeedAsync()
        {
            Fernanda = Entity("Lia Fernanda", "person"); Beatriz = Entity("Lia Beatriz", "person"); Caio = Entity("Caio", "person");
            await Db.SaveChangesAsync();
        }
        public string Ref(MemoryClaimExtractionInput input, MemoryEntity e) => input.Entities.Single(x => x.Entity.Id == e.Id).Ref;

        public async Task<MemoryRecord> FactAsync(MemoryEntity about, string text, DateTimeOffset told, string? relation = null, MemoryEntity? other = null, ChatMessage? message = null)
        {
            var claim = new MemoryRecord(text, null, null, told, new(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
            await Claims.CreateClaimAsync(claim, [new(claim.Id, about.Id, "sujeito", about.CanonicalName, null, message?.Id, MemoryParticipantLink.Resolved, told)], told, default);
            if (message is not null) Db.MemoryEvidences.Add(new(claim.Id, MemorySourceKind.UserStatement, message.ConversationId, message.Id, told, told));
            await Claims.ConfirmByOwnerAsync(claim.Id, told, default);
            if (relation is not null) await Claims.AddRelationAsync(about.Id, relation, other!.Id, null, null, claim.Id, told, default);
            return claim;
        }

        public async Task<MemoryRecord> PlanAsync(string text, DateTimeOffset? from, DateTimeOffset? until, MemoryTimePrecision precision)
        {
            var told = Now.AddDays(-30);
            var plan = new MemoryRecord(text, from, until, told, new(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, precision));
            await Claims.CreateClaimAsync(plan, [new(plan.Id, Fernanda.Id, "sujeito", "Lia Fernanda", null, null, MemoryParticipantLink.Resolved, told)], told, default);
            return plan;
        }
        public Task<MemoryExtractionSummary> EffectAsync(MemoryExtractionSource source, MemoryClaimExtractionInput input, MemoryRecord plan, string text, string effect) =>
            Ingestion.ApplyAsync(source, input, new([new(text, input.Current, "new", null, "actual", "firm", "stated", null, null, null, new(null, null, null, "unknown"),
                [new("a", "sujeito", "lia fernanda", null, null, "known", Ref(input, Fernanda), "lia fernanda", input.CurrentMessageId.ToString())], null,
                [new(input.Claims.Single(x => x.Record.Id == plan.Id).Ref, effect)])]), default);
        // The version of the plan that stands now, and what is said to have become of it.
        public async Task<(MemoryRecord Record, MemoryClaimEffect? Outcome)> StandingAsync(MemoryRecord plan)
        {
            var now = await Db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Status == MemoryStatus.Active && (x.LineageId ?? x.Id) == (plan.LineageId ?? plan.Id));
            return (now, (await Claims.IntentionOutcomesAsync([now.Id], default)).TryGetValue(now.Id, out var effect) ? effect : null);
        }

        // Every turn but the last is earlier talk, owner and assistant alternating.
        public async Task<(MemoryExtractionSource Source, MemoryClaimExtractionInput Input)> SayAsync(params string[] turns)
        {
            var conversation = new Conversation();
            var messages = turns.Select((t, i) => conversation.AddMessage(i == turns.Length - 1 || i % 2 == 0 ? "user" : "assistant", t, Now.AddMinutes(i - turns.Length))).ToArray();
            Db.Conversations.Add(conversation);
            await Db.SaveChangesAsync();
            return await ReadAsync(conversation.Id, messages);
        }
        public async Task<(MemoryExtractionSource Source, MemoryClaimExtractionInput Input)> NextAsync(MemoryExtractionSource before, string text)
        {
            var conversation = await Db.Conversations.Include(x => x.Messages).SingleAsync(x => x.Id == before.ConversationId);
            Db.Add(conversation.AddMessage("user", text, Now.AddMinutes(5)));
            await Db.SaveChangesAsync();
            return await ReadAsync(conversation.Id, conversation.Messages.OrderBy(x => x.CreatedAt).ToArray());
        }
        private async Task<(MemoryExtractionSource, MemoryClaimExtractionInput)> ReadAsync(Guid conversation, IReadOnlyList<ChatMessage> messages)
        {
            var source = new MemoryExtractionSource(conversation, messages[^1].Id, messages[^1].Content, messages[^1].CreatedAt,
                messages.SkipLast(1).Select(x => new MemoryRecentMessage(x.Role, x.Content, x.Id)).ToArray());
            return (source, (await Ingestion.BuildInputAsync(source, default))!);
        }

        public async Task<MemoryRecord> LearnAsync(MemoryExtractionSource source, MemoryClaimExtractionInput input, string text, string mention, string identity,
            string? entity, MemoryReferenceVerdict? second, string? name = null, string operation = "new", string? target = null, string? alias = null, MemoryClaimProposalTime? time = null)
        {
            Client.Verdict = second;
            var output = new MemoryClaimExtractionOutput([new(text, input.Current, operation, target, "actual", "firm", "stated", null, null, null,
                time ?? new(null, null, null, "unknown"), [new("a", "sujeito", mention, name, null, identity, entity, mention, input.CurrentMessageId.ToString(), Alias: alias)], null, [])]) { Model = "scripted" };
            Last = await Ingestion.ApplyAsync(source, input, output, default, await Ingestion.ReviewAsync(Client, input, output, default));
            var id = Last.Trace!.Claims.Single().ClaimId;
            Assert.True(id is not null, string.Join(",", Last.SkipReasons!.Keys));
            return await Db.MemoryRecords.AsNoTracking().SingleAsync(x => x.Id == id);
        }
    }

    internal sealed class Script : IMemoryClaimExtractionClient
    {
        public MemoryReferenceVerdict? Verdict { get; set; }
        public int Readings { get; private set; }
        public Task<MemoryClaimExtractionOutput> ExtractAsync(MemoryClaimExtractionInput input, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<MemoryReferenceVerdict>> ReadReferencesAsync(MemoryClaimExtractionInput input, IReadOnlyList<MemoryClaimReference> references, CancellationToken ct)
        {
            Readings++;
            return Verdict is { } v ? Task.FromResult<IReadOnlyList<MemoryReferenceVerdict>>([v]) : throw new MemoryExtractionException("memory_extraction_timeout");
        }
    }
}
