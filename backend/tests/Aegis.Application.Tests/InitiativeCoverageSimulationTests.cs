// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Xunit;
using Xunit.Abstractions;

namespace Aegis.Application.Tests;

// Does every memory reach the thinking step within the stated bound, and does every notice reach the owner exactly once? The real
// InitiativeSource runs for 45 days with a fake clock, a fake model and a fake researcher, moving the way the worker moves it.
// 1,400 memories (or 3,000 of up to 400 characters with a full ledger, reminders, followed subjects, lessons and a full near block);
// memories added in the middle of the key order and removed every day; one failing day a week; an owner who never talks, who talks
// several times a day, and one who talks all day while a memory and a date arrive every day. A memory is "seen" when its text was
// in the evidence of a think call that the model answered. The test measures only that, so it does not copy a rule of the source.
public sealed partial class InitiativeCoverageSimulationTests(ITestOutputHelper output)
{
    public enum Talk { Never, Several, Relentless, Evening, Wall }

    // Pseudo-words that share no five-letter start with each other, so no two invented questions look like one subject.
    private static string Word(int n)
    {
        var letters = new char[7];
        for (var index = 0; index < 5; index++) { letters[index] = (char)('b' + n % 19); n /= 19; }
        letters[5] = 'a'; letters[6] = 'o';
        return new string(letters);
    }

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
        AssertNotices(run);
        AssertStatusFollowsTheWait(run);
        Assert.All(run.DayCosts, cost => Assert.True(cost < 1.0, $"a day cost {cost:0.00}"));
        // The screen's own numbers agree: the bound is kept, so the state does not say it is late.
        var status = InitiativeSource.ReadStatus(run.Cursor, run.End, run.End);
        Assert.False(status.Late);
        Assert.Equal(InitiativeSource.CoverageDays, status.BoundDays);
        Assert.InRange(status.Covered, 1, status.Pool);
    }

    // The data of a real owner: 3,000 memories of 120 to 400 characters, a full ledger of 60 subjects with questions of 200 characters,
    // 30 reminders, 4,000 characters of followed subjects, lessons, a near block that is always full, and a failing day each week.
    [Theory]
    [MemberData(nameof(RealisticCases))]
    public async Task EveryMemoryIsSeenWithinTheBoundWithRealisticData(int interval, Talk talk)
    {
        var run = await Run(interval, 0, talk, Days, failEvery: 7, realistic: true, memoryCount: 3000);
        Report(run, interval, 0, talk);
        AssertBound(run);
        AssertNotices(run);
        AssertStatusFollowsTheWait(run);
        Assert.All(run.DayCosts, cost => Assert.True(cost < 1.0, $"a day cost {cost:0.00}"));
        Assert.True(run.MostCharacters <= InitiativeSource.ThinkBudget, $"a look sent {run.MostCharacters} characters");
        var status = InitiativeSource.ReadStatus(run.Cursor, run.End, run.End);
        Assert.False(status.Late);
        Assert.False(status.TooBig);
    }

    // Past this size of memory the bound cannot be kept inside the limits: the state says so, and says it before anything is late.
    [Fact]
    public async Task WhenTheMemoryIsTooBigTheStateSaysSoAndNeverHidesTheDelay()
    {
        var count = InitiativeSource.ReadableCharacters / 418 + 400;
        var run = await Run(1440, 0, Talk.Several, Days, failEvery: 7, realistic: true, memoryCount: count, everyLength: 400);
        Report(run, 1440, 400, Talk.Several);
        var status = InitiativeSource.ReadStatus(run.Cursor, run.End, run.End);
        Assert.True(status.TooBig);
        Assert.True(status.MemoryChars > status.ReadableChars);
        Assert.True(status.Late);
        AssertStatusFollowsTheWait(run);
        Assert.All(run.DayCosts, cost => Assert.True(cost < 1.0, $"a day cost {cost:0.00}"));
        Assert.True(run.Samples.Any(sample => sample.Real > BoundDays), "the memory was big enough to break the bound, yet no wait passed it");
    }

    // Just under the size where the bound stops being possible, it still holds.
    [Fact]
    public async Task JustBelowTheLimitOfSizeTheBoundStillHolds()
    {
        var count = InitiativeSource.ReadableCharacters * 85 / 100 / 418;
        var run = await Run(1440, 0, Talk.Wall, Days, failEvery: 7, realistic: true, memoryCount: count, everyLength: 400);
        Report(run, 1440, 400, Talk.Wall);
        AssertBound(run);
        AssertNotices(run);
        Assert.False(InitiativeSource.ReadStatus(run.Cursor, run.End, run.End).TooBig);
    }

    // Every notice the judge finds reaches the owner once, in order, even when all of them notify: more than the day allows, while he
    // talks all day, with looks that find a second notice before the first is delivered. None is dropped, none told twice.
    [Theory]
    [InlineData(Talk.Wall)]
    [InlineData(Talk.Several)]
    [InlineData(Talk.Relentless)]
    public async Task EveryNoticeReachesTheOwnerExactlyOnceEvenWhenAllOfThemNotify(Talk talk)
    {
        var run = await Run(240, 150, talk, Days, failEvery: 7, notifyEvery: 1);
        Say($"talk={talk} found={run.Found.Count} delivered={run.Delivered.Count} held at the end={run.HeldAtEnd}");
        Assert.True(run.Found.Count >= 10, "the model found too few notices for the test to mean anything");
        AssertNotices(run);
    }

    // A routine look reads its guaranteed part of the budget even when every other block is full at its cap.
    [Fact]
    public async Task TheRotationKeepsItsMinimumWhenEveryOtherBlockIsFull()
    {
        var run = await Run(1440, 0, Talk.Never, 1, failEvery: 99, realistic: true, memoryCount: 3000, everyLength: 400);
        // What the look showed, less the near block (the told memories, in order, while they fit the near cap of the look).
        var nearLeft = InitiativeSource.NearLimit;
        var nearSent = 0;
        foreach (var memory in run.Memories.Where(memory => memory.Added > Start.AddDays(-30)))
        {
            if (memory.Text.Length + 20 > nearLeft) break;
            nearLeft -= memory.Text.Length + 20;
            nearSent += memory.Text.Length + 20;
        }
        var rotation = run.Memories.Where(memory => memory.Seen.Count > 0).Sum(memory => memory.Text.Length + 20) - nearSent;
        Say($"rotation characters in the first look {rotation}, minimum {InitiativeSource.RotationMinimum}, most sent {run.MostCharacters}");
        Assert.True(rotation >= InitiativeSource.RotationMinimum - 440, $"the rotation read only {rotation} characters");
        Assert.True(run.MostCharacters <= InitiativeSource.ThinkBudget);
    }

    // Nothing is behind: one routine look a day, and the day costs little. The thinking alone is printed, and the bill with the
    // invented questions (three looks in five ask one, at the real price of a question).
    [Fact]
    public async Task AnOrdinaryDayCostsLittleWhenNothingIsBehind()
    {
        var run = await Run(1440, 150, Talk.Several, Days, failEvery: 7, memoryCount: 300);
        var thinking = run.ThinkCosts.Average();
        Say($"ordinary day: thinking US$ {thinking:0.000}, with invented questions US$ {run.DayCosts.Average():0.00}, looks a day {run.Looks / (double)Days:0.0}, routine {run.Routine / (double)Days:0.0}");
        Assert.True(thinking < 0.12, $"thinking cost {thinking:0.000} a day");
        Assert.True(run.Routine / (double)Days < 1.6, "routine looks kept coming although nothing was behind");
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
        var source = new InitiativeSource(new Researcher(() => now, []), new Model(() => now, _ => false, memories.ToDictionary(memory => memory.Id), thinks, [], 4, []),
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
        var source = new InitiativeSource(new Researcher(() => now, []), new Model(() => now, _ => false, memories.ToDictionary(memory => memory.Id), thinks, [], 4, []),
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
        var source = new InitiativeSource(new Researcher(() => now, []), new Model(() => now, _ => false, memories.ToDictionary(memory => memory.Id), thinks, [], 4, []),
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

    public static IEnumerable<object[]> RealisticCases() =>
        from interval in new[] { 1440, 720, 240 }
        from talk in new[] { Talk.Never, Talk.Several, Talk.Wall }
        select new object[] { interval, talk };

    // Real is the longest wait of any memory at that moment, counted from the start or its arrival; Cursor is what the screen reads.
    private sealed record Sample(DateTimeOffset At, string? Cursor, double Real);
    private sealed record Result(List<Mem> Memories, List<double> DayCosts, string? Cursor, DateTimeOffset End, int Looks, int Routine,
        List<string> Found, List<string> Delivered, int HeldAtEnd, List<Sample> Samples, List<double> ThinkCosts, int MostCharacters);

    // The lines are also kept in a file next to the test binary, because a passing test prints nothing.
    private void Say(string line)
    {
        output.WriteLine(line);
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "sim-report.txt"), line + "\n");
    }

    private void Report(Result run, int interval, int length, Talk talk)
    {
        var worst = run.Memories.Select(Gaps).Max();
        var gaps = run.Samples.Where(sample => InitiativeSource.ReadStatus(sample.Cursor, sample.At, sample.At).LongestWaitDays is not null)
            .Select(sample => Math.Abs(InitiativeSource.ReadStatus(sample.Cursor, sample.At, sample.At).LongestWaitDays!.Value - sample.Real)).DefaultIfEmpty(0).ToList();
        Say($"interval={interval} line={length} talk={talk} memories={run.Memories.Count} looks={run.Looks} routine={run.Routine} " +
            $"worst wait={worst.TotalDays:0.0} days, mean cost/day={run.DayCosts.Average():0.00} max={run.DayCosts.Max():0.00}, thinking/day={run.ThinkCosts.Average():0.000}, " +
            $"notices found={run.Found.Count} delivered={run.Delivered.Count} held={run.HeldAtEnd}, state vs real wait: mean gap {gaps.Average():0.0} max {gaps.Max():0.0} days");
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

    // Every notice found is delivered once and in the order found, or is still waiting in the cursor: none lost, none told twice.
    private static void AssertNotices(Result run)
    {
        Assert.Equal(run.Delivered.Count, run.Delivered.Distinct().Count());
        var positions = run.Delivered.Select(text => run.Found.IndexOf(text)).ToList();
        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order().ToList(), positions);
        Assert.True(run.Found.Count == run.Delivered.Count + run.HeldAtEnd,
            $"{run.Found.Count} notices found, {run.Delivered.Count} delivered and {run.HeldAtEnd} waiting: {run.Found.Count - run.Delivered.Count - run.HeldAtEnd} lost");
    }

    // The state knows the wait of the memory that waits longest, within a few days, so it never hides a breach of the bound:
    // whenever a memory waited more than the bound, the state said late; while the bound held, it did not.
    private static void AssertStatusFollowsTheWait(Result run)
    {
        foreach (var sample in run.Samples)
        {
            var status = InitiativeSource.ReadStatus(sample.Cursor, sample.At, sample.At);
            if (status.Pool == 0) continue; // before the first routine look nothing is known
            if (sample.Real > BoundDays) Assert.True(status.Late, $"at {sample.At:yyyy-MM-dd} a memory waited {sample.Real:0.0} days and the state did not say late");
            else if (sample.Real < BoundDays - 3) Assert.False(status.Late, $"at {sample.At:yyyy-MM-dd} the longest wait was {sample.Real:0.0} days and the state said late");
            Assert.NotNull(status.LongestWaitDays);
            // The cursor keeps the sightings of the last 16 days: a longer wait is known to be past the bound, not to the day.
            if (sample.Real <= BoundDays + 2)
                Assert.True(Math.Abs(status.LongestWaitDays!.Value - sample.Real) <= 3, $"at {sample.At:yyyy-MM-dd} the state said {status.LongestWaitDays} days and the longest wait was {sample.Real:0.0}");
        }
    }

    private async Task<Result> Run(int interval, int lineLength, Talk talk, int days, int failEvery, bool realistic = false, int memoryCount = BaseMemories,
        int? everyLength = null, int notifyEvery = 4)
    {
        var random = new Random(2027);
        var memories = new List<Mem>();
        string Line(string id, int length) => ($"Memória fictícia «{id}»: " + new string('x', length))[..length];
        int LengthOf(int index) => everyLength ?? (realistic ? 120 + index * 37 % 281 : lineLength);
        // Realistic data: the first 150 memories were told a few days before the start, so the near block is full from the first look.
        for (var index = 0; index < memoryCount; index++)
            memories.Add(new($"b{index:D4}", Line($"b{index:D4}", LengthOf(index)), index.ToString("D5"), realistic && index < 150 ? Start.AddDays(-3) : Start.AddYears(-1), null));
        // Every day three memories arrive in the middle of the key order and two old ones are removed.
        for (var day = 1; day < days; day++)
        {
            for (var n = 0; n < 3; n++)
            {
                var id = $"a{day:D2}{n}";
                memories.Add(new(id, Line(id, realistic ? 400 : lineLength), random.Next(memoryCount).ToString("D5") + "m" + id, Start.AddDays(day).AddHours(10), null));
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
        var found = new List<string>();
        var byId = memories.ToDictionary(memory => memory.Id);
        var sizes = new List<int>();
        var model = new Model(() => current, FailingDay, byId, thinks, found, notifyEvery, sizes);
        var researcher = new Researcher(() => current, questions);
        var followed = realistic ? Enumerable.Range(0, 20).Select(index => $"Acompanho: " + string.Join(' ', Enumerable.Range(0, 24).Select(word => Word(900_000 + index * 40 + word)))).ToList() : [];
        var reminders = realistic ? Enumerable.Range(0, 30).Select(index => $"2027-03-{1 + index % 28:D2}: Lembrete fictício " + string.Join(' ', Enumerable.Range(0, 20 + index % 15).Select(word => Word(800_000 + index * 40 + word)))).ToList() : [];
        var lessons = new FakeLessons(realistic ? Enumerable.Range(0, 8).Select(index => "Lição: " + string.Join(' ', Enumerable.Range(0, 30).Select(word => Word(700_000 + index * 40 + word)))).ToList() : []);
        var watch = new Watch((watermark, since, now) =>
        {
            var news = fresh.Where(at => at > watermark && at <= now).ToList();
            var last = LastChat(now);
            var marks = dates.Count(at => at > since && at <= now);
            return new InitiativeWatch(news.Count, news.Count > 0 ? news.Max() : null, last == default ? null : last, false, marks, marks > 0, talk == Talk.Never ? 0 : 1, followed);
        });
        // A full ledger of 60 subjects, each with a public question of 200 characters, none due inside the simulation.
        string? cursor = realistic ? JsonSerializer.Serialize(new
        {
            ledger = Enumerable.Range(0, 60).Select(index => new
            {
                subject = $"Assunto {Word(600_000 + index)} {Word(600_100 + index)}",
                question = ("Qual regra vale para " + string.Join(' ', Enumerable.Range(0, 30).Select(word => Word(500_000 + index * 40 + word))))[..200],
                outcome = "silent", reason = "not_relevant", date = "2027-02-20", next = "2027-12-31",
            }),
            position = (string?)null, day = "2027-02-28", failures = 0, reported = false, covered = 0, pool = 0,
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web)) : null;
        var notices = new Dictionary<DateOnly, int>();
        var delivered = new List<string>();
        var samples = new List<Sample>();
        var at = Start;
        var end = Start.AddDays(days);
        var nextSample = Start.AddDays(1);
        while (at < end)
        {
            current = at;
            var local = DateOnly.FromDateTime(at.ToOffset(Zone).DateTime);
            var available = Math.Max(0, 2 - notices.GetValueOrDefault(local));
            var source = new InitiativeSource(researcher, model, (now, _) => Task.FromResult(new InitiativeContext(
                    memories.Where(memory => memory.Added <= now && (memory.Removed is null || memory.Removed > now))
                        .Select(memory => new InitiativeMemory(memory.Guid, memory.Text, memory.Key, realistic && memory.Added > now.AddDays(-30), memory.Added)).ToList(), reminders, [], [])),
                lessons, new Clock(at), null, watch: watch, draw: random.NextDouble);
            if (at >= nextSample)
            {
                samples.Add(new(at, cursor, RealWait(memories, at)));
                nextSample = nextSample.AddDays(1);
            }
            var batch = await source.ReadAsync(cursor, null, new SentinelSourceContext(InitiativeSource.Objective, [], available, null, interval), default);
            cursor = batch.Cursor;
            if (batch.Observations.Count > 0) notices[local] = notices.GetValueOrDefault(local) + batch.Observations.Count;
            delivered.AddRange(batch.Observations.Select(notice => notice.Text));
            var next = at + TimeSpan.FromMinutes(interval);
            if (batch.RecheckAt is { } recheck && recheck < next) next = recheck;
            at = next > at ? next : at.AddMinutes(1);
        }
        samples.Add(new(end, cursor, RealWait(memories, end)));
        var costs = Enumerable.Range(0, days).Select(day =>
            thinks.Where(call => (int)Math.Floor((call.At - Start).TotalDays) == day).Sum(call => call.Cost)
            + questions.Count(asked => (int)Math.Floor((asked - Start).TotalDays) == day) * InitiativeSource.QuestionCost).ToList();
        var thinkCosts = Enumerable.Range(0, days).Select(day => thinks.Where(call => (int)Math.Floor((call.At - Start).TotalDays) == day).Sum(call => call.Cost)).ToList();
        var held = cursor is null ? 0 : JsonDocument.Parse(cursor).RootElement.TryGetProperty("held", out var heldList) && heldList.ValueKind == JsonValueKind.Array ? heldList.GetArrayLength() : 0;
        return new(memories, costs, cursor, end, thinks.Count, thinks.Count(call => call.Reason == "quiet"), found, delivered, held, samples, thinkCosts, sizes.DefaultIfEmpty(0).Max());
    }

    // The longest wait of the memories that exist at a moment: since they were last seen, or since the start or their arrival.
    private static double RealWait(List<Mem> memories, DateTimeOffset at) => memories.Where(memory => memory.Added <= at && (memory.Removed is null || memory.Removed > at))
        .Max(memory => (at - new[] { memory.Added < Start ? Start : memory.Added, memory.Seen.LastOrDefault(seen => seen <= at) }.Max()).TotalDays);

    private sealed class FakeLessons(List<string> texts) : INoticeLessons
    {
        public Task<NoticeLesson> SaveAsync(string text, string? sourceKind, Guid? sourceMessageId, Guid? sourceConversationId, bool suppressExtraction, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<NoticeLesson>> ReadAsync(string? sourceKind, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<NoticeLesson>>(texts.Select(text => new NoticeLesson(Guid.NewGuid(), text, sourceKind, Start)).ToList());

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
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

    // Think asks one public question in three of five looks; the judge notifies one in notifyEvery. A failing day answers nothing readable.
    private sealed class Model(Func<DateTimeOffset> now, Func<DateTimeOffset, bool> failing, Dictionary<string, Mem> memories,
        List<(DateTimeOffset At, double Cost, string Reason)> thinks, List<string> found, int notifyEvery, List<int> sizes) : IAegisModelClient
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
                sizes.Add(policy.Length + evidence.Length);
                if (failing(now())) content = "resposta sem objeto";
                else
                {
                    foreach (var line in input.RootElement.GetProperty("memories").EnumerateArray())
                        if (Mark().Match(line.GetProperty("text").GetString()!) is { Success: true } mark)
                            memories[mark.Groups[1].Value].Seen.Add(now());
                    var ask = reason != "revisit" && asked++ % 5 < 3;
                    content = ask
                        ? JsonSerializer.Serialize(new { items = new[] { new { subject = $"{Word(asked).ToUpperInvariant()[..1]}{Word(asked)[1..]} e {Word(asked + 5000)}",
                            publicQuestion = $"Qual regra vale para {Word(asked)} e {Word(asked + 5000)}?",
                            why = "Pode haver prazo.", revisitDays = 30, supports = Array.Empty<int>(), followed = (int?)null } } })
                        : """{"items":[]}""";
                }
            }
            else
            {
                var notify = judged++ % notifyEvery == 0;
                var text = $"Aviso fictício {judged} sobre um prazo.";
                if (notify) found.Add(text);
                content = JsonSerializer.Serialize(new { notify, reason = notify ? "deadline" : "not_relevant", text = notify ? text : null });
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
