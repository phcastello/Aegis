// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Xunit;

namespace Aegis.Application.Tests;

// Initiative uses fakes only: a queued model (think, then judge), a fake researcher and a fixed clock.
public sealed class InitiativeSourceTests
{
    private static readonly DateTimeOffset Now = new(2027, 2, 10, 12, 0, 0, TimeSpan.Zero);
    private const string Question = "Qual é o prazo oficial da matrícula do curso técnico de enfermagem?";
    private const string Url = "https://escola.example.test/matricula";

    [Fact]
    public async Task ResearchGetsOnlyThePublicQuestionAndNoHistory()
    {
        var model = new QueueModel(Think("Prazo da matrícula", Question, 30), Judge(notify: false, "not_relevant"));
        var researcher = new FakeResearcher();
        var source = Source(model, researcher, blockedNames: ["Beatriz Campos"],
            memories: ["Beatriz Campos cursa enfermagem e mora na cidade de teste."]);

        await source.ReadAsync(null, null, Context(), default);

        var call = Assert.Single(researcher.Calls);
        Assert.EndsWith(Question, call.Objective);
        Assert.Empty(call.Recent);
        Assert.DoesNotContain("Beatriz", call.Objective);
    }

    // The question is public, but the subject title names a person: the screen and the chat show a neutral text, never the name.
    [Fact]
    public async Task ASubjectTitleThatNamesAPersonIsNotShown()
    {
        var model = new QueueModel(Think("Transferência da Marta Lobo", "Quais são as regras públicas de transferência entre cursos técnicos?", 30), Judge(notify: false, "not_relevant"));
        var researcher = new FakeResearcher();
        var batch = await Source(model, researcher, blockedNames: ["Marta Lobo"]).ReadAsync(null, null, Context(), default);

        Assert.Single(researcher.Calls);
        var status = InitiativeSource.ReadStatus(batch.Cursor, Now, Now);
        var subject = Assert.Single(status.Subjects!);
        Assert.DoesNotContain("Marta", subject.Subject);
        Assert.Contains("não mostrado", subject.Subject);
        Assert.NotNull(subject.Question);
        Assert.DoesNotContain("Marta", string.Join(' ', status.Recent));
    }

    [Fact]
    public async Task RefusesAQuestionWithAKnownPersonsName()
    {
        var model = new QueueModel(Think("Regras de transferência", "Quais são as regras de transferência para a Marta Lobo?", 30));
        var researcher = new FakeResearcher();
        var batch = await Source(model, researcher, blockedNames: ["Marta Lobo"]).ReadAsync(null, null, Context(), default);

        Assert.Empty(researcher.Calls);
        Assert.Empty(batch.Observations);
        Assert.Equal("contains_person_name", batch.Round);
        Assert.Contains("contains_person_name", batch.Cursor);
        Assert.DoesNotContain("Marta", batch.Cursor);
    }

    [Fact]
    public async Task DoesNotRepeatASubjectBeforeItsReviewDate()
    {
        var researcher = new FakeResearcher();
        var first = await Source(new QueueModel(Think("Prazo da matrícula", Question, 30), Judge(notify: false, "not_relevant")),
            researcher, clock: Now).ReadAsync(null, null, Context(), default);
        var second = await Source(new QueueModel(Think("Prazo da matrícula", Question, 30)), researcher, clock: Due(first.Cursor, Now.AddDays(1)))
            .ReadAsync(first.Cursor, null, Context(), default);

        Assert.Single(researcher.Calls);
        Assert.Equal("no_new_subject", second.Round);
    }

    // The prompt carries only the subject of a held entry, so the code itself refuses the same question under another title.
    [Fact]
    public async Task DoesNotRepeatAHeldSubjectUnderAnotherTitle()
    {
        var researcher = new FakeResearcher();
        var first = await Source(new QueueModel(Think("Prazo da matrícula", Question, 30), Judge(notify: false, "not_relevant")),
            researcher, clock: Now).ReadAsync(null, null, Context(), default);
        var second = await Source(new QueueModel(Think("Datas de abertura da inscrição", Question, 30)), researcher, clock: Due(first.Cursor, Now.AddDays(1)))
            .ReadAsync(first.Cursor, null, Context(), default);

        Assert.Single(researcher.Calls);
        Assert.Equal("no_new_subject", second.Round);
    }

    [Fact]
    public async Task SilentPathRecordsItsReason()
    {
        var batch = await Source(new QueueModel(Think("Prazo da matrícula", Question, 30), Judge(notify: false, "already_known")),
            new FakeResearcher()).ReadAsync(null, null, Context(), default);

        Assert.Empty(batch.Observations);
        Assert.Equal("already_known", batch.Round);
        Assert.Contains("already_known", batch.Cursor);
    }

    [Fact]
    public async Task NoticeCarriesTheResearchedSourceAndTheReason()
    {
        var text = "A escola publicou que a matrícula abre em 12 de março, segundo o próprio site oficial.";
        var batch = await Source(new QueueModel(Think("Prazo da matrícula", Question, 30), Judge(notify: true, "deadline_near", text)),
            new FakeResearcher()).ReadAsync(null, null, Context(), default);

        var observation = Assert.Single(batch.Observations);
        Assert.Equal(text, observation.Text);
        Assert.Equal(InitiativeSource.InitiativeSelected, batch.Round);
        Assert.Equal(Url, Assert.Single(observation.ConfirmedFact!.Links).Url);
        Assert.Contains("deadline_near", batch.Cursor);
    }

    [Fact]
    public async Task ChecksTheSecondQuestionWhenTheFirstStaysSilent()
    {
        var think = JsonSerializer.Serialize(new { items = new[]
        {
            new { subject = "Prazo da matrícula", publicQuestion = Question, why = "Pode haver prazo.", revisitDays = 30 },
            new { subject = "Exame de proficiência", publicQuestion = "Quando é o próximo exame de proficiência do conselho regional?", why = "Pode ser exigido.", revisitDays = 60 },
        } });
        var researcher = new FakeResearcher();
        var batch = await Source(new QueueModel(think, Judge(notify: false, "already_known"),
            Judge(notify: true, "deadline_near", "O conselho regional informa que o exame será em abril, segundo o próprio site.")), researcher)
            .ReadAsync(null, null, Context(), default);

        Assert.Equal(2, researcher.Calls.Count);
        Assert.Equal("Exame de proficiência", Assert.Single(batch.Observations).Subject);
    }

    [Fact]
    public async Task AnAnswerWithASentenceAndAFenceAroundTheObjectIsRead()
    {
        var text = "A escola publicou que a matrícula abre em 12 de março, segundo o próprio site oficial.";
        var model = new QueueModel("Pensei no que vence antes.\n```json\n" + Think("Prazo da matrícula", Question, 30) + "\n```",
            "```json\n" + Judge(notify: true, "deadline_near", text) + "\n```");
        var batch = await Source(model, new FakeResearcher()).ReadAsync(null, null, Context(), default);
        Assert.Equal(text, Assert.Single(batch.Observations).Text);
    }

    [Fact]
    public async Task AFailedResearchIsTriedAgainTodayAndKeepsTheOtherQuestion()
    {
        var text = "A escola publicou que a matrícula abre em 12 de março, segundo o próprio site oficial.";
        var two = JsonSerializer.Serialize(new
        {
            items = new[] { "Exame de proficiência", "Prazo da matrícula" }.Select(subject =>
                new { subject, publicQuestion = Question, why = "Pode haver prazo que o proprietário não viu.", revisitDays = 90 })
        });
        var batch = await Source(new QueueModel(two, Judge(notify: true, "deadline_near", text)), new FakeResearcher { FailFirst = true })
            .ReadAsync(null, null, Context(), default);

        Assert.Equal("Prazo da matrícula", Assert.Single(batch.Observations).Subject);
        using var ledger = JsonDocument.Parse(batch.Cursor!);
        var failed = ledger.RootElement.GetProperty("ledger").EnumerateArray().Single(x => x.GetProperty("reason").GetString() == "research_failed");
        Assert.Equal(DateOnly.FromDateTime(Now.UtcDateTime).ToString("yyyy-MM-dd"), failed.GetProperty("next").GetString());
    }

    [Fact]
    public async Task AResearchStreakRaisesOneWarningAndStaysWhileRoundsNeverResearch()
    {
        string? cursor = null;
        var incidents = new List<string?>();
        for (var day = 0; day < 3; day++)
        {
            // The retry an hour later settles the routine look; the next one is drawn for the next day, so each day starts at its drawn time.
            var clock = Due(cursor, Now.AddHours(25 * day + 1));
            var failed = await Source(new QueueModel(Think("Prazo da matrícula", Question, 30)), new FakeResearcher { FailFirst = true }, clock: clock, draw: () => 0)
                .ReadAsync(cursor, null, Context(), default);
            Assert.Equal("research_failed", failed.Round);
            Assert.Equal(clock.AddHours(1), failed.RecheckAt);
            // The same-day retry asks nothing, so the research stage does not run and the streak stays.
            var quiet = await Source(new QueueModel("{\"items\":[]}"), new FakeResearcher(), clock: clock.AddHours(1), draw: () => 0)
                .ReadAsync(failed.Cursor, null, Context(), default);
            Assert.Equal("nothing_to_ask", quiet.Round);
            Assert.NotNull(InitiativeSource.ReadStatus(quiet.Cursor!, Now).Problem);
            incidents.Add(failed.Incident ?? quiet.Incident);
            cursor = quiet.Cursor;
        }
        Assert.Equal(new string?[] { null, null, "research_failed" }, incidents);
    }

    [Fact]
    public async Task AResearchThatWorksAgainEndsTheStreak()
    {
        var failed = await Source(new QueueModel(Think("Prazo da matrícula", Question, 30)), new FakeResearcher { FailFirst = true })
            .ReadAsync(null, null, Context(), default);
        Assert.NotNull(InitiativeSource.ReadStatus(failed.Cursor!, Now).Problem);

        var worked = await Source(new QueueModel(Think("Prazo da matrícula", Question, 30), Judge(notify: false, "not_relevant")),
            new FakeResearcher(), clock: Due(failed.Cursor, Now.AddDays(1))).ReadAsync(failed.Cursor, null, Context(), default);
        Assert.Null(InitiativeSource.ReadStatus(worked.Cursor!, Now).Problem);
    }

    [Fact]
    public async Task ALaterLookAtTheSameSubjectIsANewNotice()
    {
        var text = "A escola publicou que a matrícula abre em 12 de março, segundo o próprio site oficial.";
        var first = await Source(new QueueModel(Think("Prazo da matrícula", Question, 1), Judge(notify: true, "deadline_near", text)),
            new FakeResearcher(), clock: Now).ReadAsync(null, null, Context(), default);
        var second = await Source(new QueueModel(Think("Prazo da matrícula", Question, 1), Judge(notify: true, "deadline_near", text)),
            new FakeResearcher(), clock: Now.AddDays(2)).ReadAsync(first.Cursor, null, Context(), default);

        Assert.NotEqual(Assert.Single(first.Observations).Id, Assert.Single(second.Observations).Id);
    }

    [Theory]
    [InlineData("Qual é o prazo da matrícula segundo a lei numero 198 de 2026?")]
    [InlineData("Quais são as regras da resolução 45/2020 para bolsas de estudo?")]
    [InlineData("Qual a versão 10.2.1 do programa oficial de matrícula?")]
    [InlineData("Quais editais foram publicados entre 2019-2026 para bolsas?")]
    [InlineData("Quais datas valem: 25/12/2026 e 01/01/2027 para a matrícula?")]
    [InlineData("Quanto custa a taxa de R$ 1.234.567,89 no edital de bolsas?")]
    [InlineData("Qual o prazo da matrícula do curso de rua técnica de enfermagem?")]
    [InlineData("Qual é a Regra número 198 para a matrícula de bolsas?")]
    [InlineData("Qual o horário da Praça da Sé em São Paulo para a matrícula?")]
    [InlineData("Quais avenidas de Curitiba têm obras previstas em 2027?")]
    public async Task AQuestionCitingALawDateOrPriceIsResearched(string question)
    {
        Assert.Null(await RefusalOf(question));
    }

    [Theory]
    [InlineData("Qual o prazo de entrega na rua das Flores, 120 em Curitiba?", "contains_street_number")]
    [InlineData("Como funciona a av. Paulista, 1000 para a entrega?", "contains_street_number")]
    [InlineData("Qual o telefone (11) 98765-4321 da secretaria de matrícula?", "contains_phone")]
    [InlineData("Qual o telefone +55 11 98765-4321 do posto de saúde?", "contains_phone")]
    [InlineData("Qual o CEP 12345-678 da unidade de matrícula?", "contains_postal_code")]
    [InlineData("Qual o prazo de entrega na rua das Flores, número 120 em Curitiba?", "contains_street_number")]
    [InlineData("Qual o prazo de entrega na rua das Flores, n. 120 em Curitiba?", "contains_street_number")]
    [InlineData("Qual o telefone 98765-4321 da secretaria de matrícula?", "contains_phone")]
    [InlineData("Qual o telefone:11987654321 da secretaria de matrícula?", "contains_phone")]
    [InlineData("Qual o telefone +351 912 345 678 do consulado?", "contains_phone")]
    [InlineData("Qual o prazo para entregar em 01310100 em São Paulo?", "contains_postal_code")]
    [InlineData("Qual o prazo para o CPF 123.456.789-09 no cadastro?", "contains_document_number")]
    [InlineData("Qual o prazo do CNPJ 12.345.678/0001-90 do fornecedor?", "contains_document_number")]
    [InlineData("Qual o cartão 1234 5678 9012 3456 cobrado na taxa de matrícula?", "contains_document_number")]
    public async Task AStreetPhoneOrPostalCodeIsRefused(string question, string reason)
    {
        Assert.Equal(reason, await RefusalOf(question));
    }

    [Fact]
    public async Task AFirstNameAsACommonLowerCaseWordIsNotRefused()
    {
        Assert.Null(await RefusalOf("Qual é o prazo do exame de marta no calendário oficial de matrícula?"));
    }

    [Fact]
    public async Task AFirstNameCapitalisedMidSentenceIsRefused()
    {
        Assert.Equal("contains_person_name", await RefusalOf("Qual é o prazo do exame para a Marta no calendário oficial?"));
    }

    [Fact]
    public async Task AFirstNameAtTheStartOfASentenceIsRefused()
    {
        Assert.Equal("contains_person_name", await RefusalOf("Marta precisa de visto para estudar em Portugal?"));
    }

    [Fact]
    public async Task AFullPersonNameIsRefusedEvenWhenWrittenLowerCase()
    {
        Assert.Equal("contains_person_name", await RefusalOf("Quais são as notas de beatriz campos no curso técnico?"));
    }

    [Theory]
    [InlineData("pessoa", true)]
    [InlineData("PESSOAS", true)]
    [InlineData("Person", true)]
    [InlineData("people", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("personagem", false)]
    [InlineData("pessoal", false)]
    [InlineData("local", false)]
    public void OnlyRealPeopleKindsCountAsPeople(string? kind, bool person) =>
        Assert.Equal(person, InitiativeSource.IsPersonKind(kind));

    [Fact]
    public async Task ATechnicalFailureIsRetriedInAnHourAndLeavesTheRotationWhereItWasUntilASecondDay()
    {
        var model = new QueueModel("resposta sem objeto", "outra resposta sem objeto", "e mais uma sem objeto");
        var memories = new[] { "Memória um.", "Memória dois." };
        var batch = await Source(model, new FakeResearcher(), memories: memories).ReadAsync(null, null, Context(), default);

        Assert.Equal("model_output_invalid", batch.Round);
        Assert.Equal(Now.AddHours(1), batch.RecheckAt);
        Assert.Empty(batch.Observations);
        // The failed look saw nothing: the slice is not passed and not counted, so the retry reads it again.
        using var first = JsonDocument.Parse(batch.Cursor!);
        Assert.Equal(JsonValueKind.Null, first.RootElement.GetProperty("position").ValueKind);
        Assert.Equal(0, first.RootElement.GetProperty("covered").GetInt32());
        var again = await Source(model, new FakeResearcher(), memories: memories, clock: Now.AddHours(1)).ReadAsync(batch.Cursor, null, Context(), default);
        using var retry = JsonDocument.Parse(again.Cursor!);
        Assert.Equal(JsonValueKind.Null, retry.RootElement.GetProperty("position").ValueKind);
        // A reply still unreadable on the next day passes the slice, uncounted, so one bad slice cannot block the rotation.
        var nextDay = await Source(model, new FakeResearcher(), memories: memories, clock: Now.AddDays(1)).ReadAsync(again.Cursor, null, Context(), default);
        using var passed = JsonDocument.Parse(nextDay.Cursor!);
        Assert.Equal("00001", passed.RootElement.GetProperty("position").GetString());
        Assert.Equal(0, passed.RootElement.GetProperty("covered").GetInt32());
    }

    [Fact]
    public async Task AFailingDayStopsRetryingAfterThreeRetries()
    {
        var model = new QueueModel("x", "x", "x", "x", "x");
        var cursor = (string?)null;
        DateTimeOffset? recheck = Now;
        var attempts = 0;
        // As the worker does: the next run is the recheck; with none, a whole interval away, which this test does not wait for.
        while (recheck is { } at && attempts < 5)
        {
            var batch = await Source(model, new FakeResearcher(), memories: ["Memória um."], clock: at).ReadAsync(cursor, null, Context(), default);
            cursor = batch.Cursor;
            recheck = batch.RecheckAt;
            attempts++;
        }
        // The first look and three retries, an hour apart; then no more rechecks that day.
        Assert.Equal(4, model.Inputs.Count);
        Assert.Null(recheck);
    }

    [Fact]
    public async Task ThreeDaysWithoutASuccessfulRoundRaiseOneIncidentUntilItWorksAgain()
    {
        var incidents = new List<string?>();
        string? cursor = null;
        // Days 1 to 4 fail, day 5 works (nothing to ask), days 6 to 8 fail again.
        var days = new[] { false, false, false, false, true, false, false, false };
        for (var day = 0; day < days.Length; day++)
        {
            var model = new QueueModel(days[day] ? "{\"items\":[]}" : "x");
            var clock = Due(cursor, Now.AddDays(day));
            var batch = await Source(model, new FakeResearcher(), memories: ["Memória um."], clock: clock)
                .ReadAsync(cursor, null, Context(), default);
            cursor = batch.Cursor;
            incidents.Add(batch.Incident);
        }
        Assert.Equal(new string?[] { null, null, "model_output_invalid", null, null, null, null, "model_output_invalid" }, incidents);
    }

    // The time a routine look is next due, or the floor when that is later: the day's look has a drawn time of its own.
    private static DateTimeOffset Due(string? cursor, DateTimeOffset floor)
    {
        if (cursor is null) return floor;
        using var state = JsonDocument.Parse(cursor);
        var due = state.RootElement.GetProperty("nextQuietAt").GetDateTimeOffset();
        return due > floor ? due : floor;
    }

    private static SentinelSourceContext Context() => new(InitiativeSource.Objective, [], 2);

    private static InitiativeSource Source(QueueModel model, FakeResearcher researcher, IReadOnlyList<string>? blockedNames = null,
        IReadOnlyList<string>? memories = null, DateTimeOffset? clock = null, bool near = false, IReadOnlyList<string>? blockedWords = null,
        Func<double>? draw = null) =>
        new(researcher, model, (_, _) => Task.FromResult(new InitiativeContext(Memories(memories, near), [], blockedNames ?? [], blockedWords ?? [])),
            null, new FixedClock(clock ?? Now), null, draw: draw ?? (() => 1));

    // Asks one public question and returns what the round decided: the refusal code, or no refusal when the researcher was called.
    private static async Task<string?> RefusalOf(string question)
    {
        var researcher = new FakeResearcher();
        var batch = await Source(new QueueModel(Think("Assunto público", question, 30), Judge(notify: false, "not_relevant")), researcher,
            blockedNames: ["Beatriz Campos"], blockedWords: ["Marta"]).ReadAsync(null, null, Context(), default);
        return researcher.Calls.Count == 0 ? batch.Round : null;
    }

    // Test memories are not near in time; the key keeps their order in the rotation.
    private static List<InitiativeMemory> Memories(IReadOnlyList<string>? lines, bool near = false) =>
        (lines ?? []).Select((line, index) => new InitiativeMemory(Guid.NewGuid(), line, index.ToString("D5"), near)).ToList();

    private static string Think(string subject, string question, int days, int[]? supports = null) => JsonSerializer.Serialize(new
    {
        items = new[] { new { subject, publicQuestion = question, why = "Pode haver prazo que o proprietário não viu.", revisitDays = days, supports = supports ?? [] } }
    });

    [Fact]
    public async Task EveryMemoryIsSentWithinTenRoundsAndNoRoundPassesTheBudget()
    {
        var lines = Enumerable.Range(0, 1500).Select(index => $"Memória fictícia {index:D4}: " + new string('x', 120)).ToList();
        var seen = new HashSet<string>();
        string? cursor = null;
        var rounds = 0;
        while (seen.Count < lines.Count && rounds < 10)
        {
            var model = new QueueModel("{\"items\":[]}");
            var batch = await Source(model, new FakeResearcher(), memories: lines, clock: Due(cursor, Now.AddDays(rounds)))
                .ReadAsync(cursor, null, Context(), default);
            cursor = batch.Cursor;
            rounds++;
            using var input = JsonDocument.Parse(model.Inputs.Single());
            var sent = input.RootElement.GetProperty("memories").EnumerateArray().Select(item => item.GetProperty("text").GetString()!).ToList();
            Assert.True(sent.Sum(text => text.Length) <= InitiativeSource.ThinkBudget);
            Assert.Equal(sent.Count, sent.Distinct().Count());
            seen.UnionWith(sent);
        }
        Assert.Equal(lines.Count, seen.Count);
        Assert.True(rounds <= 10);
        // A finished pass reads as complete, not as zero, and the next round starts a new pass.
        Assert.Equal((lines.Count, lines.Count), (InitiativeSource.ReadStatus(cursor!, Now).Covered, InitiativeSource.ReadStatus(cursor!, Now).Pool));
        var next = await Source(new QueueModel("{\"items\":[]}"), new FakeResearcher(), memories: lines, clock: Due(cursor, Now.AddDays(rounds)))
            .ReadAsync(cursor, null, Context(), default);
        Assert.InRange(InitiativeSource.ReadStatus(next.Cursor!, Now).Covered, 1, lines.Count - 1);
    }

    [Fact]
    public async Task NearMemoriesBeyondTheNearBudgetStillReachTheRotation()
    {
        // A bulk load told on one day is all near in time; what does not fit the near budget must not be lost.
        var lines = Enumerable.Range(0, 600).Select(index => $"Memória próxima {index:D4}: " + new string('x', 120)).ToList();
        var seen = new HashSet<string>();
        string? cursor = null;
        for (var round = 0; round < 6 && seen.Count < lines.Count; round++)
        {
            var model = new QueueModel("{\"items\":[]}");
            var batch = await Source(model, new FakeResearcher(), memories: lines, near: true, clock: Due(cursor, Now.AddDays(round)))
                .ReadAsync(cursor, null, Context(), default);
            cursor = batch.Cursor;
            using var input = JsonDocument.Parse(model.Inputs.Single());
            seen.UnionWith(input.RootElement.GetProperty("memories").EnumerateArray().Select(item => item.GetProperty("text").GetString()!));
        }
        Assert.Equal(lines.Count, seen.Count);
    }

    [Fact]
    public async Task AnOldLedgerCursorIsStillReadAndKeepsItsEntries()
    {
        const string old = """[{"subject":"Prazo da matrícula","question":null,"outcome":"silent","reason":"not_relevant","date":"2027-02-01","next":"2027-03-20"}]""";
        var batch = await Source(new QueueModel(Think("Prazo da matrícula", Question, 30)), new FakeResearcher(), draw: () => 0)
            .ReadAsync(old, null, Context(), default);

        Assert.Equal("no_new_subject", batch.Round);
        Assert.Contains("\"subject\":\"Prazo da matr", batch.Cursor);
    }

    [Fact]
    public async Task TheJudgeGetsTheSupportingMemoryAndNotAnUnrelatedOne()
    {
        var model = new QueueModel(Think("Prazo da matrícula", Question, 30, [1]), Judge(notify: false, "not_relevant"));
        await Source(model, new FakeResearcher(), memories: ["Vou fazer a matrícula do curso de enfermagem em fevereiro.",
            "Comprei pão na padaria da esquina ontem."]).ReadAsync(null, null, Context(), default);

        var judgeInput = model.Inputs[1];
        Assert.Contains("enfermagem", judgeInput);
        Assert.DoesNotContain("padaria", judgeInput);
    }

    private static string Judge(bool notify, string reason, string? text = null) =>
        JsonSerializer.Serialize(new { notify, reason, text });

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeResearcher : ISentinelTaskResearcher
    {
        public List<(string Objective, IReadOnlyList<SentinelKnownFact> Recent)> Calls { get; } = [];
        public bool FailFirst { get; init; }

        public Task<SentinelTaskRound> ResearchAsync(string objective, IReadOnlyList<SentinelKnownFact> recent, int maximum,
            CancellationToken ct, bool withLessons = true)
        {
            Assert.False(withLessons);
            Calls.Add((objective, recent));
            if (FailFirst && Calls.Count <= 2) throw new SentinelSourceException("sentinel_invalid_task_output");
            var fact = new SentinelTaskFact("matricula-prazo", "inscricoes-abertas", "A escola publicou o calendário da matrícula.",
                [new SentinelEvidenceLink("Escola Oficial", "escola.example.test", Url)]);
            return Task.FromResult(new SentinelTaskRound(Now, [fact], null));
        }
    }

    // Answers the calls in order: think first, then judge.
    private sealed class QueueModel(params string[] responses) : IAegisModelClient
    {
        private readonly Queue<string> queue = new(responses);

        // The evidence sent to each call, in order: think first, then judge.
        public List<string> Inputs { get; } = [];

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Inputs.Add(request.Request.InputItems![1].GetProperty("content").GetString()!);
            var content = queue.Dequeue();
            return Task.FromResult(new ModelToolResponse(content, "fixture", "fixture", ModelPurpose.Chat, [], [], null, null,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
