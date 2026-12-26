// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Xunit;

namespace Aegis.Application.Tests;

// The rhythm of the initiative: when a check looks, what a look reads, and the guard rails. Fakes only, with a fixed clock.
// 2027-02-10 12:00 UTC is 09:00 in the owner's zone, a time with no quiet hours.
public sealed class InitiativeRhythmTests
{
    private static readonly DateTimeOffset Now = new(2027, 2, 10, 12, 0, 0, TimeSpan.Zero);
    private const string Question = "Qual é o prazo oficial da matrícula do curso técnico de enfermagem?";
    private const string Url = "https://escola.example.test/matricula";
    private static readonly string Empty = """{"items":[]}""";

    [Fact]
    public async Task ASilentCheckCallsNoModelAndWritesNoRound()
    {
        var model = new QueueModel(Empty);
        var watch = new FakeWatch();
        var first = await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1);
        var second = await CheckAt(first.Cursor, Now.AddMinutes(20), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Single(model.Inputs);
        Assert.Null(second.Round);
        Assert.Equal(Now.AddMinutes(40), second.RecheckAt);
    }

    [Fact]
    public async Task NothingIsLookedAtInQuietHoursEvenWithNewsAndAUrgentDate()
    {
        var model = new QueueModel(Empty, Empty);
        var watch = new FakeWatch();
        var first = await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1);
        // 02:00 UTC is 23:00 in the owner's zone.
        var night = new DateTimeOffset(2027, 2, 11, 2, 0, 0, TimeSpan.Zero);
        watch.Result = new(1, night.AddMinutes(-60), null, false, 1, true, 1, []);
        var batch = await CheckAt(first.Cursor, night, model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Single(model.Inputs);
        Assert.Null(batch.Round);
        Assert.True(batch.RecheckAt >= new DateTimeOffset(2027, 2, 11, 10, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task ANewMemoryWaitsForASettledConversationThenGetsItsOwnLook()
    {
        var memories = new List<InitiativeMemory>
        {
            Mem("Memória antiga: viajei para a praia no ano passado.", Now.AddYears(-1), 1),
            Mem("Memória nova: vou começar a matrícula do curso técnico em fevereiro.", Now.AddMinutes(60), 2),
        };
        var model = new QueueModel(Empty, Empty);
        var watch = new FakeWatch();
        var first = await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1, memories: memories);
        // The owner writes at +61 minutes; the memory is told then and the conversation is still open at +70.
        watch.Result = new(1, Now.AddMinutes(60), Now.AddMinutes(61), false, 0, false, 0, []);
        var busy = await CheckAt(first.Cursor, Now.AddMinutes(70), model, watch, new FakeResearcher(), draw: () => 1, memories: memories);
        Assert.Single(model.Inputs);
        Assert.Equal(Now.AddMinutes(90), busy.RecheckAt);
        var settled = await CheckAt(busy.Cursor, Now.AddMinutes(90), model, watch, new FakeResearcher(), draw: () => 1, memories: memories);
        Assert.Equal(2, model.Inputs.Count);
        var sent = Memories(model.Inputs[1]);
        Assert.Single(sent);
        Assert.Contains("Memória nova", sent[0]);
        Assert.Equal("new", LastLook(settled.Cursor!));
    }

    [Fact]
    public async Task AnExtractionStillRunningHoldsTheLook()
    {
        var model = new QueueModel(Empty, Empty);
        var watch = new FakeWatch();
        var first = await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1);
        watch.Result = new(1, Now.AddMinutes(30), Now.AddHours(-3), true, 0, false, 0, []);
        var held = await CheckAt(first.Cursor, Now.AddMinutes(60), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Single(model.Inputs);
        Assert.Null(held.Round);
    }

    [Fact]
    public async Task ADateMarkFiresOnceAndTheDistanceHoldsItUnlessItIsUrgent()
    {
        var model = new QueueModel(Empty, Empty);
        var watch = new FakeWatch();
        var first = await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1);
        watch.Result = new(0, null, null, false, 1, false, 0, []);
        var tooSoon = await CheckAt(first.Cursor, Now.AddMinutes(10), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Single(model.Inputs);
        Assert.Null(tooSoon.Round);
        var due = await CheckAt(tooSoon.Cursor, Now.AddMinutes(61), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(2, model.Inputs.Count);
        Assert.Equal("date", LastLook(due.Cursor!));
        // Nothing crosses a mark now, so the next check has nothing to do.
        watch.Result = InitiativeWatch.None;
        var after = await CheckAt(due.Cursor, Now.AddHours(3), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(2, model.Inputs.Count);
        Assert.Null(after.Round);
    }

    [Fact]
    public async Task AnUrgentDateIgnoresTheDistanceButNotTheCaps()
    {
        var model = new QueueModel(Empty, Empty);
        var watch = new FakeWatch();
        var first = await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1);
        watch.Result = new(0, null, null, false, 1, true, 0, []);
        var urgent = await CheckAt(first.Cursor, Now.AddMinutes(5), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(2, model.Inputs.Count);
        Assert.Equal("date", LastLook(urgent.Cursor!));
        // The routine look cost two, the date look one: the day has three looks and the next one waits.
        await CheckAt(urgent.Cursor, Now.AddMinutes(10), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(2, model.Inputs.Count);
    }

    [Fact]
    public async Task ADayStartIsLookedAtOnceWhenThereIsSomethingWithinTwoDays()
    {
        var model = new QueueModel(Empty, Empty);
        var watch = new FakeWatch();
        var first = await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1);
        // Next morning at 07:30 local, the owner's last activity was at 07:00 local and is settled.
        var morning = new DateTimeOffset(2027, 2, 11, 10, 30, 0, TimeSpan.Zero);
        watch.Result = new(0, null, morning.AddHours(-0.5), false, 0, false, 1, []);
        var day = await CheckAt(first.Cursor, morning, model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(2, model.Inputs.Count);
        Assert.Equal("day", LastLook(day.Cursor!));
        var again = await CheckAt(day.Cursor, morning.AddMinutes(20), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(2, model.Inputs.Count);
        Assert.Null(again.Round);
    }

    [Fact]
    public async Task ADayStartWithNothingWithinTwoDaysCostsNoModelCallAndIsNotRepeated()
    {
        var model = new QueueModel(Empty);
        var watch = new FakeWatch();
        var first = await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1);
        var morning = new DateTimeOffset(2027, 2, 11, 10, 30, 0, TimeSpan.Zero);
        watch.Result = new(0, null, morning.AddHours(-0.5), false, 0, false, 0, []);
        var day = await CheckAt(first.Cursor, morning, model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Single(model.Inputs);
        Assert.Null(day.Round);
        using var state = JsonDocument.Parse(day.Cursor!);
        Assert.Equal("2027-02-11", state.RootElement.GetProperty("dayStartDone").GetString());
    }

    [Fact]
    public async Task ARevisitDateFiresOnceForASubjectWhoseDateCame()
    {
        var model = new QueueModel(Think("Prazo da matrícula", Question, 1), Judge(notify: false, "not_relevant"), Empty);
        var watch = new FakeWatch();
        var first = await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1);
        var nextDay = await CheckAt(first.Cursor, Now.AddDays(1), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal("revisit", LastLook(nextDay.Cursor!));
        var later = await CheckAt(nextDay.Cursor, Now.AddDays(1).AddHours(1), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(3, model.Inputs.Count);
        Assert.Null(later.Round);
    }

    [Fact]
    public async Task AFailedResearchDoesNotFireARevisit()
    {
        const string cursor = """
            {"ledger":[{"subject":"Prazo da matrícula","question":null,"outcome":"silent","reason":"research_failed","date":"2027-02-10","next":"2027-02-11"}],
            "position":null,"watermark":"2027-02-10T12:00:00+00:00","lastLookAt":"2027-02-10T12:00:00+00:00",
            "nextQuietAt":"2027-02-11T12:00:00+00:00"}
            """;
        var model = new QueueModel(Empty);
        var batch = await CheckAt(cursor, Now.AddDays(1), model, new FakeWatch(), new FakeResearcher(), draw: () => 1);
        Assert.Equal("quiet", LastLook(batch.Cursor!));
    }

    [Fact]
    public async Task ARoutineLookIsDrawnBetweenSixtyAndHundredPercentOfThePeriod()
    {
        // Starts at 07:00 in the owner's zone, so the drawn times are not in quiet hours and are not moved.
        var start = new DateTimeOffset(2027, 2, 10, 10, 0, 0, TimeSpan.Zero);
        var early = await CheckAt(null, start, new QueueModel(Empty), new FakeWatch(), new FakeResearcher(), draw: () => 0);
        var late = await CheckAt(null, start, new QueueModel(Empty), new FakeWatch(), new FakeResearcher(), draw: () => 1);
        Assert.Equal(start.AddHours(14.4), QuietAt(early.Cursor!));
        Assert.Equal(start.AddHours(24), QuietAt(late.Cursor!));
    }

    [Fact]
    public async Task EveryCalendarDayHasALookOutsideQuietHoursWhenTheRoutineIsEarliest()
    {
        var random = new Random(7);
        var watch = new FakeWatch();
        var answers = Enumerable.Repeat(Empty, 400).ToArray();
        var model = new QueueModel(answers);
        var cursor = (string?)null;
        var at = Now;
        var looks = new List<DateTimeOffset>();
        while (at < Now.AddDays(6))
        {
            var batch = await CheckAt(cursor, at, model, watch, new FakeResearcher(), draw: random.NextDouble);
            if (batch.Round is not null) looks.Add(at);
            cursor = batch.Cursor;
            at = batch.RecheckAt is { } recheck && recheck > at ? recheck : at.AddMinutes(20);
        }
        Assert.All(looks, look => Assert.InRange(look.ToOffset(TimeSpan.FromHours(-3)).Hour, 7, 21));
        // Six complete owner's days, from the first look on 10 February to 15 February; the sixth day is not complete yet.
        var days = looks.Select(look => look.ToOffset(TimeSpan.FromHours(-3)).Date).Where(date => date < new DateTime(2027, 2, 16)).Distinct().Count();
        Assert.Equal(6, days);
        Assert.All(looks.Zip(looks.Skip(1)), pair => Assert.True(pair.Second - pair.First <= TimeSpan.FromHours(25)));
    }

    [Fact]
    public async Task ThreeLooksAndThreeQuestionsAreTheDayLimitAndTheCountsResetOnTheOwnerDay()
    {
        var model = new QueueModel(
            Think2("Prazo da matrícula", "Bolsas de estudo técnico", Question), Judge(notify: false, "not_relevant"), Judge(notify: false, "not_relevant"),
            Think2("Calendário escolar", "Exame de proficiência", Question), Judge(notify: false, "not_relevant"),
            Empty, Empty);
        var watch = new FakeWatch();
        // 20:00 local: a routine look (two) and an urgent date (one). Two questions are used, one question is left.
        var t0 = new DateTimeOffset(2027, 2, 10, 23, 0, 0, TimeSpan.Zero);
        var first = await CheckAt(null, t0, model, watch, new FakeResearcher(), draw: () => 1);
        watch.Result = new(0, null, null, false, 1, true, 0, []);
        var second = await CheckAt(first.Cursor, t0.AddMinutes(5), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(5, model.Inputs.Count);
        // 21:30 local is already the next UTC day, but the owner's day has not ended: the look is still refused.
        var sameDay = await CheckAt(second.Cursor, new DateTimeOffset(2027, 2, 11, 0, 30, 0, TimeSpan.Zero), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(5, model.Inputs.Count);
        Assert.Null(sameDay.Round);
        // 07:30 local the next day: the counts start again.
        var nextDay = await CheckAt(sameDay.Cursor, new DateTimeOffset(2027, 2, 11, 10, 30, 0, TimeSpan.Zero), model, watch, new FakeResearcher(), draw: () => 1);
        Assert.Equal(6, model.Inputs.Count);
        Assert.Equal("date", LastLook(nextDay.Cursor!));
    }

    [Fact]
    public async Task AFollowedSubjectIsRefusedAfterThinkWithoutResearch()
    {
        var model = new QueueModel(Think("Prazo da matrícula", Question, 30));
        var researcher = new FakeResearcher();
        var watch = new FakeWatch { Result = new(0, null, null, false, 0, false, 0, ["Prazo da matrícula do curso técnico de enfermagem"]) };
        var batch = await CheckAt(null, Now, model, watch, researcher, draw: () => 1);
        Assert.Empty(researcher.Calls);
        Assert.Equal("already_followed", batch.Round);
        using var state = JsonDocument.Parse(batch.Cursor!);
        var entry = state.RootElement.GetProperty("ledger").EnumerateArray().Single();
        Assert.Equal("already_followed", entry.GetProperty("reason").GetString());
        Assert.Equal("2027-02-17", entry.GetProperty("next").GetString());
    }

    [Fact]
    public async Task ASubjectWithoutAFollowedTwinIsResearched()
    {
        var model = new QueueModel(Think("Prazo da matrícula", Question, 30), Judge(notify: false, "not_relevant"));
        var researcher = new FakeResearcher();
        var watch = new FakeWatch { Result = new(0, null, null, false, 0, false, 0, ["Previsão do tempo em Curitiba para a semana"]) };
        await CheckAt(null, Now, model, watch, researcher, draw: () => 1);
        Assert.Single(researcher.Calls);
        Assert.Contains("Previsão do tempo", model.Inputs[0]);
    }

    [Fact]
    public async Task TheFollowedSubjectsReachTheThinkingStepAsFollowed()
    {
        var model = new QueueModel(Empty);
        var watch = new FakeWatch { Result = new(0, null, null, false, 0, false, 0, ["Relatório mensal do aplicativo de e-mail"]) };
        await CheckAt(null, Now, model, watch, new FakeResearcher(), draw: () => 1);
        using var input = JsonDocument.Parse(model.Inputs[0]);
        Assert.Equal("Relatório mensal do aplicativo de e-mail", input.RootElement.GetProperty("followed")[0].GetString());
        Assert.Equal("quiet", input.RootElement.GetProperty("lookReason").GetString());
    }

    [Fact]
    public async Task AnOlderCursorWaitsForItsRoutineLookAndKeepsItsLedger()
    {
        const string old = """[{"subject":"Prazo da matrícula","question":null,"outcome":"silent","reason":"not_relevant","date":"2027-02-01","next":"2027-03-20"}]""";
        var model = new QueueModel(Empty);
        var batch = await CheckAt(old, Now, model, new FakeWatch(), new FakeResearcher(), draw: () => 1);
        Assert.Empty(model.Inputs);
        Assert.Null(batch.Round);
        Assert.Equal(Now.AddMinutes(20), batch.RecheckAt);
        using var state = JsonDocument.Parse(batch.Cursor!);
        Assert.Equal("Prazo da matrícula", state.RootElement.GetProperty("ledger")[0].GetProperty("subject").GetString());
        Assert.Equal(Now.AddHours(12), QuietAt(batch.Cursor!));
    }

    [Fact]
    public async Task ACursorWrittenNowKeepsTheFieldsTheOldShapeReads()
    {
        var batch = await CheckAt(null, Now, new QueueModel(Empty), new FakeWatch(), new FakeResearcher(), draw: () => 1);
        using var state = JsonDocument.Parse(batch.Cursor!);
        foreach (var field in new[] { "ledger", "position", "covered", "pool", "day", "failures" })
            Assert.True(state.RootElement.TryGetProperty(field, out _), field);
    }

    [Fact]
    public async Task TheDailyLimitWaitsForTheNextUtcMidnightOutsideQuietHours()
    {
        var batch = await CheckAt(null, Now, new QueueModel(), new FakeWatch(), new FakeResearcher(), available: 0);
        Assert.Equal("daily_limit_reached", batch.Round);
        Assert.Equal(new DateTimeOffset(2027, 2, 11, 0, 0, 0, TimeSpan.Zero), batch.RecheckAt);
    }

    [Fact]
    public async Task TheStatusShowsTheLooksAndTheLatestTimeTheRoutineLookCanWait()
    {
        var batch = await CheckAt(null, Now, new QueueModel(Empty), new FakeWatch(), new FakeResearcher(), draw: () => 1);
        var status = InitiativeSource.ReadStatus(batch.Cursor!, Now.AddMinutes(20));
        var look = Assert.Single(status.Looks!);
        Assert.Equal("10/02/2027 09:00 · olhada de rotina · 0 pergunta(s)", look);
        Assert.Equal(Now.AddHours(24), status.NextRunAt);
    }

    [Fact]
    public async Task AShorterIntervalShortensTheRoutineLook()
    {
        var batch = await CheckAt(null, Now, new QueueModel(Empty), new FakeWatch(), new FakeResearcher(), draw: () => 1, interval: 240);
        Assert.Equal(Now.AddHours(4), QuietAt(batch.Cursor!));
    }

    private static async Task<SentinelSourceBatch> CheckAt(string? cursor, DateTimeOffset at, QueueModel model, FakeWatch watch,
        FakeResearcher researcher, Func<double>? draw = null, int interval = 1440, int available = 2, IReadOnlyList<InitiativeMemory>? memories = null)
    {
        var source = new InitiativeSource(researcher, model, (_, _) => Task.FromResult(new InitiativeContext(memories ?? [], [], [], [])),
            null, new FixedClock(at), null, watch: watch, draw: draw ?? (() => 1));
        return await source.ReadAsync(cursor, null, new SentinelSourceContext(InitiativeSource.Objective, [], available, null, interval), default);
    }

    private static DateTimeOffset QuietAt(string cursor)
    {
        using var state = JsonDocument.Parse(cursor);
        return state.RootElement.GetProperty("nextQuietAt").GetDateTimeOffset();
    }

    private static string LastLook(string cursor)
    {
        using var state = JsonDocument.Parse(cursor);
        var looks = state.RootElement.GetProperty("looks").EnumerateArray().ToList();
        return looks[^1].GetProperty("kind").GetString()!;
    }

    private static List<string> Memories(string evidence)
    {
        using var input = JsonDocument.Parse(evidence);
        return input.RootElement.GetProperty("memories").EnumerateArray().Select(item => item.GetProperty("text").GetString()!).ToList();
    }

    private static InitiativeMemory Mem(string line, DateTimeOffset created, int key) =>
        new(Guid.NewGuid(), line, key.ToString("D5"), false, created);

    private static string Think(string subject, string question, int days) => JsonSerializer.Serialize(new
    {
        items = new[] { new { subject, publicQuestion = question, why = "Pode haver prazo que o proprietário não viu.", revisitDays = days, supports = Array.Empty<int>() } }
    });

    private static string Think2(string first, string second, string question) => JsonSerializer.Serialize(new
    {
        items = new[]
        {
            new { subject = first, publicQuestion = question, why = "Pode haver prazo.", revisitDays = 30, supports = Array.Empty<int>() },
            new { subject = second, publicQuestion = "Quais bolsas de estudo técnico abriram inscrições neste semestre?", why = "Pode haver prazo.", revisitDays = 30, supports = Array.Empty<int>() },
        }
    });

    private static string Judge(bool notify, string reason, string? text = null) => JsonSerializer.Serialize(new { notify, reason, text });

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeWatch : IInitiativeWatch
    {
        public InitiativeWatch Result { get; set; } = InitiativeWatch.None;

        public Task<InitiativeWatch> ReadAsync(DateTimeOffset watermark, DateTimeOffset since, DateTimeOffset now, CancellationToken ct) =>
            Task.FromResult(Result);
    }

    private sealed class FakeResearcher : ISentinelTaskResearcher
    {
        public List<string> Calls { get; } = [];

        public Task<SentinelTaskRound> ResearchAsync(string objective, IReadOnlyList<SentinelKnownFact> recent, int maximum,
            CancellationToken ct, bool withLessons = true)
        {
            Calls.Add(objective);
            var fact = new SentinelTaskFact("matricula-prazo", "inscricoes-abertas", "A escola publicou o calendário da matrícula.",
                [new SentinelEvidenceLink("Escola Oficial", "escola.example.test", Url)]);
            return Task.FromResult(new SentinelTaskRound(Now, [fact], null));
        }
    }

    // Answers the calls in order: think first, then judge. A call with no answer left fails the test.
    private sealed class QueueModel(params string[] responses) : IAegisModelClient
    {
        private readonly Queue<string> queue = new(responses);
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
