// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Sentinels;
using Xunit;
using Xunit.Abstractions;

namespace Aegis.Application.Tests;

// Sixty days through the real InitiativeSource, with the clock moving the way the worker moves it (the next check is the recheck the
// source asks for, or a whole interval later). Only the world is fake: the owner's messages, new memories, dates, the model and the
// researcher. Nothing here copies a rule of the source; the numbers come from what the source did.
public sealed class InitiativeSimulationTests(ITestOutputHelper output)
{
    private enum Day { Quiet, Ordinary, Busy, Failing, Evening }

    private static readonly TimeSpan Zone = TimeSpan.FromHours(-3);
    private static readonly DateTimeOffset Start = new(2027, 3, 1, 3, 0, 0, TimeSpan.Zero); // 00:00 local
    private const int Days = 60;
    private static readonly Day[] Pattern = [Day.Quiet, Day.Ordinary, Day.Quiet, Day.Busy, Day.Quiet, Day.Failing, Day.Ordinary, Day.Evening, Day.Quiet, Day.Evening];

    private sealed record Call(DateTimeOffset At, string Reason, double Cost);

    [Fact]
    public async Task SixtyDaysOfQuietOrdinaryBusyFailingAndEveningChatDays()
    {
        var world = new World();
        var thinks = new List<Call>();
        var questions = new List<DateTimeOffset>();
        var notices = new List<DateTimeOffset>();
        var current = Start;
        var model = new SimModel(() => current, world, thinks);
        var researcher = new SimResearcher(() => current, questions);
        var random = new Random(2027);
        var contextMemories = Enumerable.Range(0, 1500).Select(index =>
            new InitiativeMemory(Guid.NewGuid(), $"Memória fictícia {index:D4}: " + new string('x', 120), index.ToString("D5"), false, Start.AddYears(-1))).ToList();
        var cursor = (string?)null;
        var perDayNotices = new Dictionary<DateOnly, int>();
        var at = Start;
        var end = Start.AddDays(Days);
        var checks = 0;
        while (at < end)
        {
            current = at;
            var local = DateOnly.FromDateTime(at.ToOffset(Zone).DateTime);
            var available = Math.Max(0, 2 - perDayNotices.GetValueOrDefault(local));
            var source = new InitiativeSource(researcher, model,
                (now, _) => Task.FromResult(new InitiativeContext(contextMemories.Concat(world.MemoriesUntil(now)).ToList(), [], [], [])),
                null, new FixedClock(at), null, watch: new SimWatch(world), draw: random.NextDouble);
            var batch = await source.ReadAsync(cursor, null, new SentinelSourceContext(InitiativeSource.Objective, [], available, null, 1440), default);
            checks++;
            cursor = batch.Cursor;
            if (batch.Observations.Count > 0)
            {
                perDayNotices[local] = perDayNotices.GetValueOrDefault(local) + batch.Observations.Count;
                notices.AddRange(batch.Observations.Select(_ => at));
                // Never on top of a conversation: the owner's last message is at least 15 minutes old.
                Assert.True(at - world.LastMessage(at) >= TimeSpan.FromMinutes(15), $"notice during a conversation at {at.ToOffset(Zone):u}");
            }
            var next = at + TimeSpan.FromMinutes(1440);
            if (batch.RecheckAt is { } recheck && recheck < next) next = recheck;
            at = next > at ? next : at.AddMinutes(1);
        }

        var perDay = Enumerable.Range(0, Days).Select(day => (Day: day, Kind: Pattern[day % Pattern.Length],
            Looks: thinks.Where(call => LocalDayIndex(call.At) == day).ToList())).ToList();
        output.WriteLine($"checks={checks} thinkCalls={thinks.Count} questions={questions.Count} notices={notices.Count}");
        output.WriteLine("day kind      looks hours                                  calls cost(US$)");
        var costs = new List<double>();
        foreach (var (day, kind, looks) in perDay)
        {
            var asked = questions.Count(at => LocalDayIndex(at) == day);
            var cost = looks.Sum(call => call.Cost) + asked * InitiativeSource.QuestionCost;
            costs.Add(cost);
            output.WriteLine($"{day,3} {kind,-9} {looks.Count,5} {string.Join(' ', looks.Select(call => call.At.ToOffset(Zone).ToString("HH:mm") + "/" + call.Reason[..1])),-40} {looks.Count + asked,5} {cost,8:0.00}");
        }
        foreach (var kind in Enum.GetValues<Day>())
        {
            var of = perDay.Zip(costs).Where(pair => pair.First.Kind == kind).ToList();
            output.WriteLine($"{kind,-9} days={of.Count} looks/day={of.Average(pair => pair.First.Looks.Count):0.0} cost/day mean={of.Average(pair => pair.Second):0.00} max={of.Max(pair => pair.Second):0.00}");
        }
        output.WriteLine($"mean cost per day {costs.Average():0.000}; highest {costs.Max():0.000}; mean over the 24 quiet days {perDay.Zip(costs).Where(pair => pair.First.Kind == Day.Quiet).Average(pair => pair.Second):0.000}");

        // At least one look a day, every day, and never more than five.
        Assert.All(perDay, day => Assert.InRange(day.Looks.Count, 1, 5));
        // No look and no notice in quiet hours (22:00 to 07:00).
        Assert.All(thinks.Select(call => call.At).Concat(notices), moment => Assert.InRange(moment.ToOffset(Zone).Hour, 7, 21));
        // A day costs under US$ 1, and the average day is not above today's US$ 0.50.
        Assert.All(costs, cost => Assert.True(cost < 1.0, $"a day cost {cost:0.00}"));
        Assert.True(costs.Average() <= 0.50, $"mean {costs.Average():0.000}");
        // The routine look does not settle at a fixed hour: on quiet days the looks fall in many hours and no hour holds a third of them.
        var quietHours = perDay.Where(day => day.Kind == Day.Quiet).SelectMany(day => day.Looks).Where(call => call.Reason == "quiet")
            .Select(call => call.At.ToOffset(Zone).Hour).ToList();
        Assert.True(quietHours.Distinct().Count() >= 7, $"hours {string.Join(',', quietHours.Distinct().Order())}");
        Assert.True(quietHours.GroupBy(hour => hour).Max(group => group.Count()) <= quietHours.Count / 3.0, "one hour holds too many looks");
        // The failing days still have their look, and their money stays under the cap.
        Assert.All(perDay.Where(day => day.Kind == Day.Failing), day => Assert.True(day.Looks.Count >= 1));
        // The evening-chat days get a look even though the owner talks until 22:30, and the day has notices only after the chat settles.
        Assert.All(perDay.Where(day => day.Kind == Day.Evening), day => Assert.True(day.Looks.Count >= 1));
    }

    private static int LocalDayIndex(DateTimeOffset at) => (int)Math.Floor((at - Start).TotalDays);

    // Messages, new memories and dates of each kind of day.
    private sealed class World
    {
        private readonly List<DateTimeOffset> messages = [];
        private readonly List<DateTimeOffset> memories = [];
        private readonly List<DateTimeOffset> dates = [];

        public World()
        {
            for (var day = 0; day < Days; day++)
            {
                DateTimeOffset At(double hour) => Start.AddDays(day).AddHours(hour);
                switch (Pattern[day % Pattern.Length])
                {
                    case Day.Ordinary:
                        Chat(At(8.17), At(8.67));
                        memories.Add(At(8.5));
                        break;
                    case Day.Busy:
                        Chat(At(7.67), At(7.92));
                        memories.Add(At(7.83));
                        Chat(At(12.0), At(12.33));
                        memories.Add(At(12.17));
                        Chat(At(16.0), At(16.33));
                        memories.Add(At(16.17));
                        dates.Add(At(14.0));
                        break;
                    case Day.Evening:
                        Chat(At(19.0), At(22.5));
                        break;
                }
            }
        }

        private void Chat(DateTimeOffset from, DateTimeOffset to)
        {
            for (var at = from; at <= to; at = at.AddMinutes(5)) messages.Add(at);
        }

        public DateTimeOffset LastMessage(DateTimeOffset now) => messages.LastOrDefault(at => at <= now);

        public IEnumerable<InitiativeMemory> MemoriesUntil(DateTimeOffset now) => memories.Where(at => at <= now)
            .Select(at => new InitiativeMemory(Guid.NewGuid(), $"Memória nova de {at:u}: vou resolver uma pendência.", "z" + at.Ticks, false, at));

        public InitiativeWatch Read(DateTimeOffset watermark, DateTimeOffset since, DateTimeOffset now)
        {
            var fresh = memories.Where(at => at > watermark && at <= now).ToList();
            var last = LastMessage(now);
            var marks = dates.Count(at => at > since && at <= now);
            var kind = Pattern[LocalDayIndex(now) % Pattern.Length];
            return new(fresh.Count, fresh.Count > 0 ? fresh.Max() : null, last == default ? null : last, false, marks, marks > 0,
                kind is Day.Ordinary or Day.Busy ? 1 : 0, []);
        }

        public bool Failing(DateTimeOffset now) => Pattern[LocalDayIndex(now) % Pattern.Length] == Day.Failing;
    }

    private sealed class SimWatch(World world) : IInitiativeWatch
    {
        public Task<InitiativeWatch> ReadAsync(DateTimeOffset watermark, DateTimeOffset since, DateTimeOffset now, CancellationToken ct) =>
            Task.FromResult(world.Read(watermark, since, now));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // Think asks one public question in three of five looks; the judge notifies one question in four. A failing day answers nothing readable.
    private sealed class SimModel(Func<DateTimeOffset> now, World world, List<Call> thinks) : IAegisModelClient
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
                thinks.Add(new(now(), reason, InitiativeSource.ThinkBase + InitiativeSource.ThinkPerChar * (policy.Length + evidence.Length)));
                var ask = !world.Failing(now()) && reason != "revisit" && asked++ % 5 < 3;
                content = world.Failing(now()) ? "resposta sem objeto" : ask
                    ? JsonSerializer.Serialize(new { items = new[] { new { subject = $"Tema fictício {asked}", publicQuestion = $"Qual é a regra pública número {asked} sobre o tema fictício {asked}?",
                        why = "Pode haver prazo.", revisitDays = 30, supports = Array.Empty<int>(), followed = (int?)null } } })
                    : """{"items":[]}""";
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

    private sealed class SimResearcher(Func<DateTimeOffset> now, List<DateTimeOffset> questions) : ISentinelTaskResearcher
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
