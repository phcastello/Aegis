// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Invented stories only. Claims are seeded directly through the store; every test runs on a disposable database.
public sealed class MemoryClaimRetrievalTests
{
    private static readonly DateTimeOffset Dec1 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec10 = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec20 = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec25 = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Jan1 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Feb1 = new(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec28 = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);

    private static MemoryClaimAttributes Stated() =>
        new(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);

    private static async Task<MemoryEntity> PersonAsync(AegisDbContext db, string name, string type = "pessoa")
    {
        var entity = new MemoryEntity(name, type, Dec1);
        db.MemoryEntities.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private static async Task<MemoryRecord> ClaimAsync(MemoryClaimStore store, string text, DateTimeOffset now,
        MemoryEntity[] people, MemoryClaimAttributes? attributes = null, DateTimeOffset? from = null, DateTimeOffset? until = null)
    {
        var claim = new MemoryRecord(text, from, until, now, attributes ?? Stated());
        await store.CreateClaimAsync(claim, people.Select(p => new MemoryParticipant(claim.Id, p.Id, "pessoa", p.CanonicalName,
            null, null, MemoryParticipantLink.Resolved, now)).ToArray(), now, CancellationToken.None);
        return claim;
    }

    private static MemoryClaimRetriever Retriever(AegisDbContext db) =>
        new(new MemoryStore(db), new MemoryClaimRetrieverOptions(), TimeProvider.System);

    private static MemoryClaimQuery Query(string text, DateTimeOffset? validAt = null, DateTimeOffset? knownAt = null,
        string? about = null, int limit = 10, int maxChars = 4000) =>
        new([text], [], about, validAt ?? Dec20, knownAt, limit, maxChars);

    [NodePostgresTests.PostgresFact]
    public Task AnIntentionThatStartsInTheFutureIsFoundByText() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var intended = new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);
        await ClaimAsync(store, "Pretende reformar a varanda", Dec1, [], intended, from: Dec28);
        var found = await Retriever(db).SearchAsync(Query("varanda"), CancellationToken.None);
        Assert.Equal("found", found.Status);
        Assert.Contains(found.Items, x => x.Line.Contains("varanda") && x.Line.Contains("planejado"));
    }, null);

    // Story: a plan whose planned period passed is not confirmed by the calendar; a later claim that realizes it ends it.
    [NodePostgresTests.PostgresFact]
    public Task APlanWhosePeriodPassedStaysOpenUntilAClaimEndsIt() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var intended = new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);
        var plan = await ClaimAsync(store, "Pretende reformar a varanda", Dec1, [], intended, from: Jan1, until: Feb1);
        var retriever = Retriever(db);
        var open = await retriever.SearchAsync(Query("varanda", validAt: Dec20), CancellationToken.None);
        var line = open.Items.Single(x => x.Id == plan.Id).Line;
        Assert.Contains("planejado", line);
        Assert.Contains("a data passou e não há confirmação do que aconteceu", line);
        Assert.Empty(await store.IntentionOutcomesAsync([plan.Id], CancellationToken.None));
        var later = await ClaimAsync(store, "Reformou a varanda", Dec20, []);
        await store.AddEffectAsync(later.Id, plan.Id, MemoryClaimEffect.Realizes, Dec20, CancellationToken.None);
        // Its planned period ended in February: after a realization it reads in the history, not as current.
        var history = await retriever.SearchAsync(new MemoryClaimQuery(["varanda"], [], null, null, null, 10, 4000), CancellationToken.None);
        var realizedLine = history.Items.Single(x => x.Id == plan.Id).Line;
        Assert.Contains("realizado", realizedLine);
        Assert.DoesNotContain("planejado", realizedLine);
        Assert.Equal(MemoryClaimEffect.Realizes, (await store.IntentionOutcomesAsync([plan.Id], CancellationToken.None))[plan.Id]);
    }, null);

    // Story: an outing that is over still answers a question months later, but not a question about another date.
    [NodePostgresTests.PostgresFact]
    public Task APastEventIsStillKnownAndStaysOutOfAnotherDate() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var person = await PersonAsync(db, "Noêmia");
        await ClaimAsync(store, "Almoçou com Noêmia", Dec1, [person], from: Dec1.AddDays(-2), until: Dec1.AddDays(-1));
        var retriever = Retriever(db);

        var later = await retriever.SearchAsync(Query("e a Noêmia?") with { ValidAt = null }, CancellationToken.None);
        Assert.Contains(later.Items, x => x.Line.Contains("Almoçou com Noêmia"));
        var byText = await retriever.SearchAsync(Query("almoçou") with { ValidAt = null }, CancellationToken.None);
        Assert.Contains(byText.Items, x => x.Line.Contains("Almoçou com Noêmia"));
        var otherDate = await retriever.SearchAsync(Query("Noêmia") with { ValidAt = Dec1.AddDays(5) }, CancellationToken.None);
        Assert.Empty(otherDate.Items);
    }, null);

    // Story: the oldest fact about a person answers the question, although many newer ones exist.
    [NodePostgresTests.PostgresFact]
    public Task AnOldFactThatSharesWordsWithTheQuestionComesBeforeNewerOnes() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var person = await PersonAsync(db, "Noêmia");
        await ClaimAsync(store, "Baltazar apresentou Noêmia na feira", Dec1.AddDays(-90), [person]);
        for (var i = 0; i < 20; i++) await ClaimAsync(store, $"Noêmia plantou a muda número {i}", Dec1.AddDays(i - 30), [person]);

        var found = await Retriever(db).SearchAsync(Query("quem apresentou a Noêmia?", limit: 12) with { ValidAt = null }, CancellationToken.None);
        Assert.Contains(found.Items, x => x.Line.Contains("Baltazar"));
    }, null);

    // Story: a plan whose planned day passed without a word about it is not read as done; the passed date is said as such.
    [Fact]
    public void APlanWhosePassedDateIsNotReadAsDone()
    {
        var vague = new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);
        var line = MemoryClaimRetriever.FormatLine(new MemoryRecord("Pretende visitar Lagoa Funda", null, Dec1, Dec1, vague), new Dictionary<Guid, string>(), Dec10);
        // Precision Unknown: the planned end is only a month and a year, never the day.
        Assert.Contains("previsto até dezembro de 2026", line);
        Assert.DoesNotContain("até 2026-12-01", line);
        Assert.Contains("a data passou e não há confirmação do que aconteceu", line);
        Assert.DoesNotContain("realizado", line);
    }

    // Story: a history of years about one person. The question brings the fact that answers it, however old, before the newest ones.
    [NodePostgresTests.PostgresFact]
    public Task ALongHistoryAnswersWithTheFactThatWasAskedAndNotWithTheNewest() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var bento = await PersonAsync(db, "Bento");
        var asked = await ClaimAsync(store, "Rute é a mãe de Bento", Dec1, [bento]);
        for (var i = 0; i < 60; i++) await ClaimAsync(store, $"Bento correu {i + 3} km no parque", Dec10.AddMinutes(i), [bento]);

        var result = await Retriever(db).SearchAsync(Query("Quem é a mãe de Bento?", validAt: Dec20), CancellationToken.None);
        Assert.Equal(asked.Id, result.Items[0].Id);
    }, null);

    // Story: one ordinary word shared with many claims says nothing about the question; the same word in a few claims does.
    [NodePostgresTests.PostgresFact]
    public Task ASingleSharedWordOnlyCountsWhenItIsSelective() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var bento = await PersonAsync(db, "Bento");
        for (var i = 0; i < 40; i++) await ClaimAsync(store, $"Bento treinou uma hora na semana {i + 1}", Dec1.AddMinutes(i), [bento]);
        var tattoo = await ClaimAsync(store, "Bento fez uma tatuagem de farol", Dec10, [bento]);

        Assert.Empty((await Retriever(db).SearchAsync(Query("Que horas são?", validAt: Dec20), CancellationToken.None)).Items);
        Assert.Equal(tattoo.Id, Assert.Single((await Retriever(db).SearchAsync(Query("E as tatuagens?", validAt: Dec20), CancellationToken.None)).Items).Id);
    }, null);

    // Story: an intention that a later claim says happened reads as done, with its day unknown, never as still planned.
    [NodePostgresTests.PostgresFact]
    public Task ARealizedIntentionReadsAsDoneWithUnknownDay() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var bento = await PersonAsync(db, "Bento");
        var intention = await ClaimAsync(store, "Bento quer convidar Dora para jantar", Dec1, [bento],
            new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        var later = await ClaimAsync(store, "Bento jantou com Dora", Dec20, [bento]);
        await store.AddEffectAsync(later.Id, intention.Id, MemoryClaimEffect.Realizes, Dec20, CancellationToken.None);

        var result = await Retriever(db).SearchAsync(Query("Bento", validAt: Dec20), CancellationToken.None);
        var line = result.Items.Single(x => x.Id == intention.Id).Line;
        Assert.Contains("realizado", line);
        Assert.DoesNotContain("planejado", line);
        Assert.Contains("data do fato desconhecida", line);
    }, null);

    [Fact]
    public void RealizedFlagReplacesPlannedWithoutAnUnknownDate()
    {
        var intention = new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown);
        var open = new MemoryRecord("Pretende visitar Lagoa Funda", null, null, Dec1, intention);
        var ended = new MemoryRecord("Pretende visitar Lagoa Funda", null, Dec20, Dec1, intention);
        var names = new Dictionary<Guid, string>();
        Assert.Contains("planejado", MemoryClaimRetriever.FormatLine(open, names, Dec10));
        Assert.Contains("realizado", MemoryClaimRetriever.FormatLine(open, names, Dec10, outcome: MemoryClaimEffect.Realizes));
        Assert.DoesNotContain("planejado", MemoryClaimRetriever.FormatLine(open, names, Dec10, outcome: MemoryClaimEffect.Realizes));
        // Unknown precision: the realization date is not known, so the planned end is not shown as the day it happened.
        var realizedLine = MemoryClaimRetriever.FormatLine(ended, names, Dec20, outcome: MemoryClaimEffect.Realizes);
        Assert.Contains("realizado; data do fato desconhecida", realizedLine);
        Assert.DoesNotContain("planejado", realizedLine);
    }

    // Story: a memory saved before its person was known is reached by "forget everything about"; a longer name is someone else.
    [NodePostgresTests.PostgresFact]
    public Task ForgettingReachesAMemoryThatOnlyNamesThePerson() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var person = await PersonAsync(db, "Noêmia");
        await PersonAsync(db, "Noêmia Prado");
        var named = await ClaimAsync(store, "A Noêmia está de licença", Dec1, []);
        await ClaimAsync(store, "Noêmia Prado abriu uma loja", Dec1, []);

        var reach = await store.MeasureForgetReachAsync(person.Id, CancellationToken.None);
        Assert.Equal([named.Id], reach.ClaimIds);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task WholeWordMentionsOfAnyLengthMatchButSubstringsDoNot() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var li = await PersonAsync(db, "Li");
        var ana = await PersonAsync(db, "Ana");
        await ClaimAsync(store, "Li trabalha com cerâmica", Dec1, [li]);
        await ClaimAsync(store, "Ana mora em Goiânia", Dec1, [ana]);
        var retriever = Retriever(db);

        var found = await retriever.SearchAsync(Query("quem é a li?"), CancellationToken.None);
        Assert.Equal("found", found.Status);
        Assert.Contains(found.Items, x => x.Line.Contains("Li trabalha"));
        Assert.DoesNotContain(found.Items, x => x.Line.Contains("Goiânia"));

        // "Anapolis" contains "Ana" but not as a whole word, and no stored text contains it.
        var substring = await retriever.SearchAsync(Query("Anapolis"), CancellationToken.None);
        Assert.Equal("not_found", substring.Status);
        Assert.Empty(substring.Items);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task HomonymsAreBothKeptAndReportedAsConflict() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var person = await PersonAsync(db, "Rafa", "pessoa");
        var animal = await PersonAsync(db, "Rafa", "animal");
        var a = await ClaimAsync(store, "Rafa gosta de correr", Dec1, [person]);
        var b = await ClaimAsync(store, "Rafa dorme no sofá", Dec1, [animal]);

        var result = await Retriever(db).SearchAsync(Query("Rafa"), CancellationToken.None);

        Assert.Equal("conflict", result.Status);
        Assert.Equal(new HashSet<Guid> { a.Id, b.Id }, result.Items.Select(x => x.Id).ToHashSet());
        var homonym = Assert.Single(result.Homonyms);
        Assert.Contains("pessoa", homonym);
        Assert.Contains("animal", homonym);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task SharedClaimsReachPeopleButTheOwnerNeverOpensItsNeighbourhood() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var owner = await PersonAsync(db, "Lia");
        await store.MarkOwnerAsync(owner.Id, Dec1, CancellationToken.None);
        var bento = await PersonAsync(db, "Bento");
        var dora = await PersonAsync(db, "Dora");
        var caio = await PersonAsync(db, "Caio");
        var lake = await ClaimAsync(store, "Lia e Bento foram ao lago", Dec1, [owner, bento]);
        var trip = await ClaimAsync(store, "Bento e Dora fizeram a viagem", Dec1, [bento, dora]);
        var caioClaim = await ClaimAsync(store, "Caio mora em Recife", Dec1, [owner, caio]);
        var coffee = await ClaimAsync(store, "Lia prefere café", Dec1, [owner]);
        var retriever = Retriever(db);

        // Bento's own claim, then Dora through the shared trip claim. Lia is the owner, so nothing opens through her.
        var fromBento = await retriever.SearchAsync(Query("Bento"), CancellationToken.None);
        Assert.Equal(new HashSet<Guid> { lake.Id, trip.Id }, fromBento.Items.Select(x => x.Id).ToHashSet());

        // Caio's only shared claim is with the owner: Lia's other claims stay out.
        var fromCaio = await retriever.SearchAsync(Query("Caio"), CancellationToken.None);
        Assert.Equal(new[] { caioClaim.Id }, fromCaio.Items.Select(x => x.Id));
        Assert.DoesNotContain(fromCaio.Items, x => x.Id == coffee.Id);
    }, null);

    // Story: a neighbour linked only by a probable association. Retrieval says so instead of stating the identity as firm.
    [NodePostgresTests.PostgresFact]
    public Task AProbableIdentityIsMarkedInTheLineForRetrieval() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var ana = await PersonAsync(db, "Ana");
        var firm = await PersonAsync(db, "Iara");
        var doubtful = new MemoryRecord("Ana cuida da horta do prédio", null, null, Dec1, Stated());
        await store.CreateClaimAsync(doubtful, [new MemoryParticipant(doubtful.Id, ana.Id, "vizinha", "Ana", null, null, MemoryParticipantLink.Probable, Dec1)], Dec1, CancellationToken.None);
        var clear = await ClaimAsync(store, "Ana e Iara fazem a horta juntas", Dec1, [firm]);
        var found = await Retriever(db).SearchAsync(Query("horta"), CancellationToken.None);
        Assert.Contains(found.Items, x => x.Id == doubtful.Id && x.Line.Contains("identidade provável"));
        Assert.DoesNotContain(found.Items, x => x.Id == clear.Id && x.Line.Contains("identidade provável"));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task AboutTargetsTheEntityAndOwnerWithoutTheTextMention() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var owner = await PersonAsync(db, "Lia");
        await store.MarkOwnerAsync(owner.Id, Dec1, CancellationToken.None);
        var dora = await PersonAsync(db, "Dora");
        var doraClaim = await ClaimAsync(store, "Dora toca violoncelo", Dec1, [dora]);
        var ownerClaim = await ClaimAsync(store, "Lia prefere café", Dec1, [owner]);
        var retriever = Retriever(db);

        var dora1 = await retriever.SearchAsync(Query("zzz", about: "Dora"), CancellationToken.None);
        Assert.Equal(new[] { doraClaim.Id }, dora1.Items.Select(x => x.Id));
        var mine = await retriever.SearchAsync(Query("zzz", about: "owner"), CancellationToken.None);
        Assert.Equal(new[] { ownerClaim.Id }, mine.Items.Select(x => x.Id));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task SupersededClaimsStayOutUntilAskedForWhatWasKnownThen() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await PersonAsync(db, "Marina");
        var first = await ClaimAsync(store, "Marina trabalhou no projeto Farol em janeiro", Dec1, [marina], from: Jan1);
        var corrected = await store.ReviseAsync(first.Id, MemorySupersessionKind.Correction,
            "Marina não trabalhou no projeto Farol em janeiro", Jan1, Feb1, Dec20, CancellationToken.None);
        var retriever = Retriever(db);

        var now = await retriever.SearchAsync(Query("Marina", validAt: Jan1.AddDays(10)), CancellationToken.None);
        Assert.Equal(new[] { corrected.Id }, now.Items.Select(x => x.Id));

        // Asked as of Dec 10, with what was known then: the first version, still positive.
        var known = await retriever.SearchAsync(Query("Marina", validAt: Jan1.AddDays(10), knownAt: Dec10), CancellationToken.None);
        Assert.Equal(new[] { first.Id }, known.Items.Select(x => x.Id));
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task ErasedClaimsNeverComeBackEvenForPastReads() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var marina = await PersonAsync(db, "Marina");
        var claim = await ClaimAsync(store, "Marina prefere trilhas", Dec1, [marina]);
        await store.EraseLineageAsync(claim.Id, MemoryForgetReason.OwnerRequest, Dec25, CancellationToken.None);
        var retriever = Retriever(db);

        Assert.Equal("not_found", (await retriever.SearchAsync(Query("Marina"), CancellationToken.None)).Status);
        var past = await retriever.SearchAsync(Query("Marina", knownAt: Dec10), CancellationToken.None);
        Assert.Empty(past.Items);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task UpcomingIntentionIsFoundBeforeItStartsWithItsPeriod() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var bento = await PersonAsync(db, "Bento");
        var intention = new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null,
            MemoryTimePrecision.Approximate);
        await ClaimAsync(store, "Bento quer convidar Dora para jantar", Dec1, [bento], intention, from: Dec28);

        var result = await Retriever(db).SearchAsync(Query("Bento", validAt: Dec20), CancellationToken.None);

        var line = Assert.Single(result.Items).Line;
        Assert.Contains("planejado", line);
        // Approximate time is never printed as an exact start date: only the month and year.
        Assert.Contains("previsto a partir de dezembro de 2026", line);
        Assert.DoesNotContain("2026-12-28", line);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task LinesCarryTheirQualificationAndLongLinesAreLeftWhole() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var dora = await PersonAsync(db, "Dora");
        var reported = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Tentative, MemoryBasis.Reported, null,
            "a irmã", null, null, MemoryTimePrecision.Unknown);
        await ClaimAsync(store, "Dora talvez volte para a cidade natal", Dec1, [dora], reported);
        var padding = new string('x', 300);
        await ClaimAsync(store, $"Dora {padding}", Dec1, [dora]);
        var retriever = Retriever(db);

        var result = await retriever.SearchAsync(Query("Dora", maxChars: 220), CancellationToken.None);

        var line = Assert.Single(result.Items).Line;
        Assert.StartsWith("- Dora talvez volte", line);
        Assert.EndsWith(")", line);
        Assert.Contains("relatado por a irmã", line);
        Assert.Contains("incerto", line);
        Assert.Contains("contado em 2026-12-01", line);
    }, null);

    [NodePostgresTests.PostgresFact]
    public Task MemorySearchToolReportsStatusAndNeverReturnsErasedText() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var dora = await PersonAsync(db, "Dora");
        var cello = await ClaimAsync(store, "Dora toca violoncelo", Dec1, [dora]);
        var gone = await ClaimAsync(store, "Dora guarda um segredo", Dec1, [dora]);
        await store.EraseLineageAsync(gone.Id, MemoryForgetReason.OwnerRequest, Dec25, CancellationToken.None);
        using var metrics = new AegisMetrics();
        var service = new MemoryService(new MemoryStore(db), TimeProvider.System, metrics);
        var tool = new MemorySearchTool(service, Retriever(db), new MemoryAutomaticOptions { ClaimsEnabled = true });
        // Results are observed in the conversation, so it must exist.
        var conversation = new Conversation();
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var context = new ToolExecutionContext(conversation.Id, Guid.NewGuid(), "Com o que a Dora se ocupa?");

        var found = await tool.ExecuteAsync(System.Text.Json.JsonSerializer.SerializeToElement(new { query = "Dora", about = "Dora" }), context);
        Assert.True(found.Success);
        using (var json = System.Text.Json.JsonDocument.Parse(found.Content))
        {
            Assert.Equal("found", json.RootElement.GetProperty("status").GetString());
            var memories = json.RootElement.GetProperty("memories").EnumerateArray().ToArray();
            Assert.Equal(new[] { cello.Id.ToString() }, memories.Select(x => x.GetProperty("memoryId").GetString()));
            Assert.DoesNotContain("segredo", memories[0].GetProperty("line").GetString());
        }

        var missing = await tool.ExecuteAsync(System.Text.Json.JsonSerializer.SerializeToElement(new { query = "Nadia", about = "Nadia" }), context);
        using var none = System.Text.Json.JsonDocument.Parse(missing.Content);
        Assert.Equal("not_found", none.RootElement.GetProperty("status").GetString());
    }, null);

    [Fact]
    public void MemorySearchSchemaChangesOnlyWhenTheClaimsFlagAndRetrieverArePresent()
    {
        var off = new MemorySearchTool(null!, null, new MemoryAutomaticOptions { ClaimsEnabled = true });
        var disabled = new MemorySearchTool(null!, new MemoryClaimRetriever(null!, new(), TimeProvider.System), new MemoryAutomaticOptions());
        var on = new MemorySearchTool(null!, new MemoryClaimRetriever(null!, new(), TimeProvider.System), new MemoryAutomaticOptions { ClaimsEnabled = true });

        Assert.False(off.ParametersSchema.GetProperty("properties").TryGetProperty("about", out _));
        Assert.False(disabled.ParametersSchema.GetProperty("properties").TryGetProperty("about", out _));
        Assert.True(on.ParametersSchema.GetProperty("properties").TryGetProperty("about", out _));
        Assert.True(on.ParametersSchema.GetProperty("properties").TryGetProperty("knownAt", out _));
    }

    [Fact]
    public void UnambiguousMentionsHandleAccentsAliasesHomonymsAndLongerNames()
    {
        MemoryEntity P(string n) => new(n, "pessoa", Dec1);
        var joana = P("Joana"); var bia = P("Beatriz Lima"); var luz1 = P("Luz"); var luz2 = P("Luz");
        var rita = P("Rita"); var ritaLonga = P("Rita Souza");
        var names = new List<(MemoryEntity Entity, string Name)>
            { (joana, "Joana"), (bia, "Beatriz Lima"), (bia, "Bia"), (luz1, "Luz"), (luz2, "Luz"), (rita, "Rita"), (ritaLonga, "Rita Souza") };

        Assert.Equal([joana.Id], MemoryClaimRetriever.UnambiguousMentions(names, "JOANA gosta de chá").Select(x => x.Id));
        Assert.Equal([bia.Id], MemoryClaimRetriever.UnambiguousMentions(names, "a Bia chegou").Select(x => x.Id));
        Assert.Empty(MemoryClaimRetriever.UnambiguousMentions(names, "a Luz chegou"));
        Assert.Equal([ritaLonga.Id], MemoryClaimRetriever.UnambiguousMentions(names, "Rita Souza chegou").Select(x => x.Id));
        Assert.Equal([rita.Id], MemoryClaimRetriever.UnambiguousMentions(names, "Rita chegou").Select(x => x.Id));
        Assert.Empty(MemoryClaimRetriever.UnambiguousMentions(names, "Joanaldo chegou"));
    }

    [Fact]
    public void QualifiedNameIsMatchedByItsBaseOnlyWhenNoOtherNameIsTheBase()
    {
        MemoryEntity P(string n) => new(n, "pessoa", Dec1);
        var lia = P("Lia (prima da Rute)"); var rute = P("Rute");
        var names = new List<(MemoryEntity Entity, string Name)> { (lia, "Lia (prima da Rute)"), (rute, "Rute") };
        Assert.Equal([lia.Id], MemoryClaimRetriever.UnambiguousMentions(names, "A Lia chegou").Select(x => x.Id));
        Assert.Contains(lia.Id, MemoryClaimRetriever.UnambiguousMentions(names, "Lia (prima da Rute) chegou").Select(x => x.Id));
        Assert.Empty(MemoryClaimRetriever.UnambiguousMentions(names, "A Liana chegou"));

        var otherLia = P("Lia");
        var homonyms = new List<(MemoryEntity Entity, string Name)> { (lia, "Lia (prima da Rute)"), (rute, "Rute"), (otherLia, "Lia") };
        Assert.Empty(MemoryClaimRetriever.UnambiguousMentions(homonyms, "A Lia chegou"));
        Assert.Equal([rute.Id], MemoryClaimRetriever.UnambiguousMentions(homonyms, "Rute chegou").Select(x => x.Id));
    }

    [NodePostgresTests.PostgresFact]
    public Task HomonymsByBaseNameAreReportedAsAConflict() => NodePostgresTests.WithDatabase(async create =>
    {
        await using var db = create();
        var store = new MemoryClaimStore(db);
        var lia = await PersonAsync(db, "Lia (prima da Rute)");
        var otherLia = await PersonAsync(db, "Lia");
        await ClaimAsync(store, "Lia (prima da Rute) mora em Goiânia", Dec1, [lia]);
        await ClaimAsync(store, "Lia gosta de chá", Dec1, [otherLia]);

        var result = await Retriever(db).SearchAsync(Query("A Lia chegou"), CancellationToken.None);
        Assert.Equal("conflict", result.Status);
        Assert.Single(result.Homonyms);
    }, null);
}
