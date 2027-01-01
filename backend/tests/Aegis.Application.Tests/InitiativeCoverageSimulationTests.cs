// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Xunit;
using Xunit.Abstractions;

namespace Aegis.Application.Tests;

// Does every memory reach the thinking step within the stated bound? The real InitiativeSource runs for 45 days with a fake clock,
// a fake model and a fake researcher, moving the way the worker moves it. 1,400 memories; memories added in the middle of the key
// order and removed every day; days on which the model answers nothing readable; an owner who never talks, who talks several times
// a day, and one who talks from morning to 22:30 while a memory and a date arrive every day. A memory is "seen" when its text was
// in the evidence of a think call that the model answered. The test measures only that, so it does not copy a rule of the source.
public sealed partial class InitiativeCoverageSimulationTests(ITestOutputHelper output)
{
    public enum Talk { Never, Several, Relentless, Evening, Wall }

    private static readonly TimeSpan Zone = TimeSpan.FromHours(-3);
    private static readonly DateTimeOffset Start = new(2027, 3, 1, 3, 0, 0, TimeSpan.Zero); // 00:00 local
    private const int Days = 45;
    private const int BaseMemories = 1400;
    // The bound the product promises: every memory of the rotation is seen at least once in this many days.
    private const int BoundDays = 14;

    [GeneratedRegex(@"«(\w+)»")]
    private static partial Regex Mark();

    private sealed class Mem(string id, string text, string key, DateTimeOffset added, DateTimeOffset? removed)
    {
        public string Id { get; } = id;
        public string Text { get; } = text;
        public string Key { get; } = key;
        public DateTimeOffset Added { get; } = added;
        public DateTimeOffset? Removed { get; set; } = removed;
        public List<DateTimeOffset> Seen { get; } = [];
        public Guid Guid { get; } = Guid.NewGuid();
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task EveryMemoryIsSeenWithinTheBoundWhateverTheTalkPattern(int interval, int lineLength, Talk talk)
    {
        var run = await Run(interval, lineLength, talk, Days, failEvery: 7);
        Report(run, interval, lineLength, talk);
        AssertBound(run);
        Assert.All(run.DayCosts, cost => Assert.True(cost < 1.0, $"a day cost {cost:0.00}"));
        // The screen's own numbers agree: the bound is kept, so the state does not say it is late.
        var status = InitiativeSource.ReadStatus(run.Cursor, run.End, run.End);
        Assert.False(status.Late);
        Assert.Equal(InitiativeSource.CoverageDays, status.BoundDays);
        Assert.InRange(status.Covered, 1, status.Pool);
    }

    // The bound cannot be kept when every round fails: the state says so instead of hiding it, and nothing is counted as seen.
    [Fact]
    public async Task WhenEveryRoundFailsTheStateSaysTheBoundIsNotKept()
    {
        var run = await Run(1440, 150, Talk.Never, 20, failEvery: 1);
        Assert.All(run.Memories, memory => Assert.Empty(memory.Seen));
        var status = InitiativeSource.ReadStatus(run.Cursor, run.End, run.End);
        Assert.True(status.Late);
        Assert.Equal(0, status.Covered);
        Assert.NotNull(status.Problem);
    }

    // The cursor of the running production (the fields it has today, none of the new ones) continues where it stopped.
    [Fact]
    public async Task ThePresentProductionCursorContinuesWithoutReset()
    {
        const string cursor = """
            {"ledger":[{"subject":"Regras de um exame","question":"Quais são as regras públicas do exame?","outcome":"silent","reason":"not_relevant","date":"2026-12-25","next":"2027-02-23"},
            {"subject":"Tema recusado","question":null,"outcome":"refused","reason":"contains_person_name","date":"2026-12-29","next":"2027-01-05"}],
            "position":"00229","day":"2026-12-31","failures":0,"reported":false,"covered":230,"pool":1382,"watermark":"2026-12-31T20:00:00+00:00",
            "lastLookAt":"2026-12-31T20:00:00+00:00","lastModelAt":"2026-12-31T20:00:00+00:00","nextQuietAt":"2027-01-01T13:00:00+00:00","lookDay":"2026-12-31",
            "dayLooks":1,"daySpent":0.3,"dayDone":1,"period":1440,"lastRevisitAt":"2026-12-28T10:00:00+00:00","dayStartDone":"2026-12-31",
            "looks":[{"at":"2026-12-31T20:00:00+00:00","kind":"new","questions":1,"failed":false}]}
            """;
        var now = new DateTimeOffset(2027, 1, 1, 14, 0, 0, TimeSpan.Zero);
        var memories = Enumerable.Range(0, 1382).Select(index => new Mem($"b{index:D4}", ($"Memória fictícia «b{index:D4}»: " + new string('x', 150))[..150],
            index.ToString("D5"), now.AddYears(-1), null)).ToList();
        var thinks = new List<(DateTimeOffset At, double Cost, string Reason)>();
        var source = new InitiativeSource(new Researcher(() => now, []), new Model(() => now, _ => false, memories, thinks),
            (_, _) => Task.FromResult(new InitiativeContext(memories.Select(memory => new InitiativeMemory(memory.Guid, memory.Text, memory.Key, false, memory.Added)).ToList(), [], [], [])),
            null, new Clock(now), null, watch: new Watch((_, _, _) => InitiativeWatch.None), draw: () => 0.5);
        var batch = await source.ReadAsync(cursor, null, new SentinelSourceContext(InitiativeSource.Objective, [], 2, null, 1440), default);

        Assert.Equal("quiet", Assert.Single(thinks).Reason);
        var seen = memories.Where(memory => memory.Seen.Count > 0).Select(memory => memory.Key).Order().ToList();
        Assert.True(seen.Count > 50);
        Assert.True(string.CompareOrdinal(seen[0], "00229") > 0, "the look resumed before the stored position");
        var status = InitiativeSource.ReadStatus(batch.Cursor, now, now);
        Assert.Equal(1382, status.Pool);
        Assert.Equal(230 + seen.Count, status.Covered);
        Assert.Equal(new DateOnly(2027, 1, 1), status.PassSince);
        Assert.False(status.Late);
        // The ledger is the same two entries (the look may have added its own); the refused one has no question to show.
        Assert.Contains(status.Subjects!, subject => subject.Subject == "Regras de um exame" && subject.Question is not null && !subject.Told);
        Assert.Contains(status.Subjects!, subject => subject.Subject == "Tema recusado" && subject.Question is null);
        Assert.DoesNotContain(status.Subjects!, subject => subject.Why.Contains('_'));
    }

    // The last free place of the day belongs to the routine look: a new memory arriving when four looks are used does not take it.
    [Fact]
    public async Task TheLastPlaceOfTheDayIsKeptForTheRoutineLook()
    {
        const string cursor = """
            {"ledger":[],"position":"00010","day":"2027-01-01","covered":10,"pool":1382,"watermark":"2027-01-01T10:00:00+00:00",
            "lastLookAt":"2027-01-01T10:00:00+00:00","lastModelAt":"2027-01-01T10:00:00+00:00","nextQuietAt":"2027-01-01T13:00:00+00:00","lookDay":"2027-01-01",
            "dayLooks":4,"daySpent":0.2,"dayDone":0,"period":1440,"lastRevisitAt":"2027-01-01T10:00:00+00:00","dayStartDone":"2027-01-01","passStart":"2027-01-01"}
            """;
        var now = new DateTimeOffset(2027, 1, 1, 14, 0, 0, TimeSpan.Zero);
        var memories = Enumerable.Range(0, 100).Select(index => new Mem($"b{index:D4}", $"Memória fictícia «b{index:D4}»: xxxx", index.ToString("D5"), now.AddYears(-1), null)).ToList();
        var thinks = new List<(DateTimeOffset At, double Cost, string Reason)>();
        var source = new InitiativeSource(new Researcher(() => now, []), new Model(() => now, _ => false, memories, thinks),
            (_, _) => Task.FromResult(new InitiativeContext(memories.Select(memory => new InitiativeMemory(memory.Guid, memory.Text, memory.Key, false, memory.Added)).ToList(), [], [], [])),
            null, new Clock(now), null, watch: new Watch((_, _, _) => new InitiativeWatch(1, now.AddHours(-1), now.AddHours(-3), false, 0, false, 0, [])), draw: () => 0.5);
        await source.ReadAsync(cursor, null, new SentinelSourceContext(InitiativeSource.Objective, [], 2, null, 1440), default);
        Assert.Equal("quiet", Assert.Single(thinks).Reason);
    }

    // The day's routine look has not happened: a new-memory look that would leave less than its thinking under the cap does not start.
    [Fact]
    public async Task TheMoneyForTheRoutineLookIsKeptByTheOtherLooks()
    {
        const string cursor = """
            {"ledger":[],"position":"00010","day":"2027-01-01","covered":10,"pool":1382,"watermark":"2027-01-01T10:00:00+00:00",
            "lastLookAt":"2027-01-01T10:00:00+00:00","lastModelAt":"2027-01-01T10:00:00+00:00","nextQuietAt":"2027-01-01T13:00:00+00:00","lookDay":"2027-01-01",
            "dayLooks":1,"daySpent":0.70,"dayDone":0,"period":1440,"lastRevisitAt":"2027-01-01T10:00:00+00:00","dayStartDone":"2027-01-01","passStart":"2027-01-01"}
            """;
        var now = new DateTimeOffset(2027, 1, 1, 14, 0, 0, TimeSpan.Zero);
        var memories = Enumerable.Range(0, 100).Select(index => new Mem($"b{index:D4}", $"Memória fictícia «b{index:D4}»: xxxx", index.ToString("D5"), now.AddYears(-1), null)).ToList();
        var thinks = new List<(DateTimeOffset At, double Cost, string Reason)>();
        var source = new InitiativeSource(new Researcher(() => now, []), new Model(() => now, _ => false, memories, thinks),
            (_, _) => Task.FromResult(new InitiativeContext(memories.Select(memory => new InitiativeMemory(memory.Guid, memory.Text, memory.Key, false, memory.Added)).ToList(), [], [], [])),
            null, new Clock(now), null, watch: new Watch((_, _, _) => new InitiativeWatch(1, now.AddHours(-1), now.AddHours(-3), false, 0, false, 0, [])), draw: () => 0.5);
        await source.ReadAsync(cursor, null, new SentinelSourceContext(InitiativeSource.Objective, [], 2, null, 1440), default);
        Assert.Empty(thinks);
    }

    public static IEnumerable<object[]> Cases() =>
        from interval in new[] { 1440, 720, 240 }
        from length in new[] { 150, 400 }
        from talk in Enum.GetValues<Talk>()
        select new object[] { interval, length, talk };

    private sealed record Result(List<Mem> Memories, List<double> DayCosts, string? Cursor, DateTimeOffset End, int Looks, int Routine);

    private void Report(Result run, int interval, int length, Talk talk)
    {
        var worst = run.Memories.Select(Gaps).Max();
        output.WriteLine($"interval={interval} line={length} talk={talk} memories={run.Memories.Count} looks={run.Looks} routine={run.Routine} " +
            $"worst gap={worst.TotalDays:0.0} days mean cost/day={run.DayCosts.Average():0.00} max={run.DayCosts.Max():0.00}");
    }

    // Longest time a memory waited without being seen while it existed, counted from the start or its arrival.
    private static TimeSpan Gaps(Mem memory)
    {
        var to = memory.Removed ?? Start.AddDays(Days);
        var worst = TimeSpan.Zero;
        var last = memory.Added < Start ? Start : memory.Added;
        foreach (var at in memory.Seen.Where(at => at <= to))
        {
            if (at - last > worst) worst = at - last;
            last = at;
        }
        return to - last > worst ? to - last : worst;
    }

    private static void AssertBound(Result run)
    {
        var late = run.Memories.Where(memory => Gaps(memory) > TimeSpan.FromDays(BoundDays))
            .Select(memory => $"{memory.Id} waited {Gaps(memory).TotalDays:0.0} days").Take(5).ToList();
        Assert.True(late.Count == 0, "memories seen too late: " + string.Join("; ", late));
    }

    private async Task<Result> Run(int interval, int lineLength, Talk talk, int days, int failEvery)
    {
        var random = new Random(2027);
        var memories = new List<Mem>();
        string Line(string id) => ($"Memória fictícia «{id}»: " + new string('x', lineLength))[..lineLength];
        for (var index = 0; index < BaseMemories; index++)
            memories.Add(new($"b{index:D4}", Line($"b{index:D4}"), index.ToString("D5"), Start.AddYears(-1), null));
        // Every day three memories arrive in the middle of the key order and two old ones are removed.
        for (var day = 1; day < days; day++)
        {
            for (var n = 0; n < 3; n++)
            {
                var id = $"a{day:D2}{n}";
                memories.Add(new(id, Line(id), random.Next(BaseMemories).ToString("D5") + "m" + id, Start.AddDays(day).AddHours(10), null));
            }
            for (var n = 0; n < 2; n++)
            {
                var active = memories.Where(memory => memory.Removed is null && memory.Added < Start.AddDays(day)).ToList();
                active[random.Next(active.Count)].Removed = Start.AddDays(day).AddHours(11);
            }
        }
        var chats = new List<DateTimeOffset>();
        var fresh = new List<DateTimeOffset>();
        var dates = new List<DateTimeOffset>();
        if (talk != Talk.Never)
            for (var day = 0; day < days; day++)
            {
                DateTimeOffset At(double hour) => Start.AddDays(day).AddHours(hour);
                void Chat(double from, double to) { for (var at = At(from); at <= At(to); at = at.AddMinutes(5)) chats.Add(at); }
                if (talk == Talk.Several) { Chat(7.67, 7.92); Chat(12, 12.33); Chat(16, 16.33); fresh.AddRange([At(7.83), At(12.17), At(16.17)]); }
                else if (talk == Talk.Evening) { if (day % 3 != 2) Chat(18, 22.5); fresh.AddRange([At(18.2), At(19.2), At(20.2), At(21.2), At(22.2)]); }
                else if (talk == Talk.Wall) { Chat(0, 23.9); for (var hour = 0; hour < 24; hour++) fresh.Add(At(hour + 0.1)); }
                else { Chat(7.5, 22.5); fresh.AddRange([At(9), At(12), At(15), At(18), At(20)]); }
                dates.Add(At(14));
            }
        DateTimeOffset LastChat(DateTimeOffset now) => chats.LastOrDefault(at => at <= now);
        var current = Start;
        bool FailingDay(DateTimeOffset now) => (int)Math.Floor((now - Start).TotalDays) % failEvery == failEvery - 1;

        var thinks = new List<(DateTimeOffset At, double Cost, string Reason)>();
        var questions = new List<DateTimeOffset>();
        var model = new Model(() => current, FailingDay, memories, thinks);
        var researcher = new Researcher(() => current, questions);
        var watch = new Watch((watermark, since, now) =>
        {
            var news = fresh.Where(at => at > watermark && at <= now).ToList();
            var last = LastChat(now);
            var marks = dates.Count(at => at > since && at <= now);
            return new InitiativeWatch(news.Count, news.Count > 0 ? news.Max() : null, last == default ? null : last, false, marks, marks > 0, talk == Talk.Never ? 0 : 1, []);
        });
        string? cursor = null;
        var notices = new Dictionary<DateOnly, int>();
        var at = Start;
        var end = Start.AddDays(days);
        while (at < end)
        {
            current = at;
            var local = DateOnly.FromDateTime(at.ToOffset(Zone).DateTime);
            var available = Math.Max(0, 2 - notices.GetValueOrDefault(local));
            var source = new InitiativeSource(researcher, model, (now, _) => Task.FromResult(new InitiativeContext(
                    memories.Where(memory => memory.Added <= now && (memory.Removed is null || memory.Removed > now))
                        .Select(memory => new InitiativeMemory(memory.Guid, memory.Text, memory.Key, false, memory.Added)).ToList(), [], [], [])),
                null, new Clock(at), null, watch: watch, draw: random.NextDouble);
            var batch = await source.ReadAsync(cursor, null, new SentinelSourceContext(InitiativeSource.Objective, [], available, null, interval), default);
            cursor = batch.Cursor;
            if (batch.Observations.Count > 0) notices[local] = notices.GetValueOrDefault(local) + batch.Observations.Count;
            var next = at + TimeSpan.FromMinutes(interval);
            if (batch.RecheckAt is { } recheck && recheck < next) next = recheck;
            at = next > at ? next : at.AddMinutes(1);
        }
        var costs = Enumerable.Range(0, days).Select(day =>
            thinks.Where(call => (int)Math.Floor((call.At - Start).TotalDays) == day).Sum(call => call.Cost)
            + questions.Count(asked => (int)Math.Floor((asked - Start).TotalDays) == day) * InitiativeSource.QuestionCost).ToList();
        return new(memories, costs, cursor, end, thinks.Count, thinks.Count(call => call.Reason == "quiet"));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Watch(Func<DateTimeOffset, DateTimeOffset, DateTimeOffset, InitiativeWatch> read) : IInitiativeWatch
    {
        public Task<InitiativeWatch> ReadAsync(DateTimeOffset watermark, DateTimeOffset since, DateTimeOffset now, CancellationToken ct) =>
            Task.FromResult(read(watermark, since, now));
    }

    // Think asks one public question in three of five looks; the judge notifies one in four. A failing day answers nothing readable.
    private sealed class Model(Func<DateTimeOffset> now, Func<DateTimeOffset, bool> failing, List<Mem> memories,
        List<(DateTimeOffset At, double Cost, string Reason)> thinks) : IAegisModelClient
    {
        private int asked;
        private int judged;

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            var policy = request.Request.InputItems![0].GetProperty("content").GetString()!;
            var evidence = request.Request.InputItems![1].GetProperty("content").GetString()!;
            string content;
            if (request.Request.Metadata!["purpose"] == "sentinel_initiative_think")
            {
                using var input = JsonDocument.Parse(evidence);
                var reason = input.RootElement.GetProperty("lookReason").GetString()!;
                thinks.Add((now(), InitiativeSource.ThinkBase + InitiativeSource.ThinkPerChar * (policy.Length + evidence.Length), reason));
                if (failing(now())) content = "resposta sem objeto";
                else
                {
                    foreach (var line in input.RootElement.GetProperty("memories").EnumerateArray())
                        if (Mark().Match(line.GetProperty("text").GetString()!) is { Success: true } mark)
                            memories.First(memory => memory.Id == mark.Groups[1].Value).Seen.Add(now());
                    var ask = reason != "revisit" && asked++ % 5 < 3;
                    content = ask
                        ? JsonSerializer.Serialize(new { items = new[] { new { subject = $"Tema fictício {asked}", publicQuestion = $"Qual é a regra pública número {asked} sobre o tema fictício {asked}?",
                            why = "Pode haver prazo.", revisitDays = 30, supports = Array.Empty<int>(), followed = (int?)null } } })
                        : """{"items":[]}""";
                }
            }
            else
            {
                var notify = judged++ % 4 == 0;
                content = JsonSerializer.Serialize(new { notify, reason = notify ? "deadline" : "not_relevant", text = notify ? "Aviso fictício sobre um prazo." : null });
            }
            return Task.FromResult(new ModelToolResponse(content, "fixture", "fixture", ModelPurpose.Chat, [], [], null, null,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Researcher(Func<DateTimeOffset> now, List<DateTimeOffset> questions) : ISentinelTaskResearcher
    {
        public Task<SentinelTaskRound> ResearchAsync(string objective, IReadOnlyList<SentinelKnownFact> recent, int maximum,
            CancellationToken ct, bool withLessons = true)
        {
            questions.Add(now());
            var fact = new SentinelTaskFact("fato-" + questions.Count, "regra", "A fonte oficial publicou a regra.",
                [new SentinelEvidenceLink("Fonte Oficial", "fonte.example.test", "https://fonte.example.test/regra" + questions.Count)]);
            return Task.FromResult(new SentinelTaskRound(now(), [fact], null));
        }
    }
}
