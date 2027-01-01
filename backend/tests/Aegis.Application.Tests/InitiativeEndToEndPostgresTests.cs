// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Application.Models;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Reminders;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Aegis.Infrastructure;
using Xunit;

namespace Aegis.Application.Tests;

// The initiative from the chat tool to a notice in the conversation, on a disposable PostgreSQL. The real service, worker,
// context reader and memory store run; only the model and the page researcher are fakes.
public sealed class InitiativeEndToEndPostgresTests
{
    private static readonly DateTimeOffset Start = new(2027, 2, 10, 12, 0, 0, TimeSpan.Zero);
    private const string Url = "https://escola.example.test/matricula";
    private const string Notice = "A escola publicou que a matrícula abre em 12 de março, segundo o próprio site oficial.";
    private const string InvalidAnswer = "resposta sem objeto";

    [NodePostgresTests.PostgresFact]
    public Task TheFirstRoundNoticesWithItsSourceAndTheNextDaysReadAnotherSliceAndSilenceIsStored() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new MovingClock(Start);
            var model = new ScriptedModel(
                Think("Prazo da matrícula", "Qual é o prazo oficial da matrícula do curso técnico de enfermagem?"),
                Judge(notify: true, "deadline_near", Notice),
                Think("Bolsas de estudo", "Quais bolsas de estudo técnico abriram inscrições neste semestre?"),
                Judge(notify: false, "not_relevant"),
                """{"items":[]}""",
                InvalidAnswer);
            var researcher = new PageResearcher();
            var conversationId = await SeedAsync(create);

            // The owner asks in the chat: the tool creates the initiative with its first round due now.
            await using (var db = create())
            {
                var created = await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);
                Assert.Equal(Start, created.NextRunAt);
            }

            // First round: within the minute, one notice in the conversation with its source, the ledger and the position stored.
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
            {
                var notice = await check.ChatMessages.SingleAsync(message => message.Content.Contains(Url));
                Assert.StartsWith(Notice, notice.Content);
                var sentinel = await check.Sentinels.SingleAsync();
                // The first check comes 20 minutes later; the routine look is drawn for later.
                Assert.Equal(Start.AddMinutes(20), sentinel.NextRunAt);
                using var cursor = JsonDocument.Parse((await check.SentinelSourceStates.SingleAsync(s => s.Kind == "initiative")).Cursor!);
                var entry = Assert.Single(cursor.RootElement.GetProperty("ledger").EnumerateArray());
                Assert.Equal("Prazo da matrícula", entry.GetProperty("subject").GetString());
                Assert.Equal("notified", entry.GetProperty("outcome").GetString());
                Assert.False(string.IsNullOrEmpty(cursor.RootElement.GetProperty("position").GetString()));
                Assert.Single(await check.SentinelDecisions.Where(d => d.Outcome == "round_selected").ToListAsync());
            }

            // Next day: the same subject waits for its review date, so the question is another one, and another memory slice is read.
            clock.Set(await DueAsync(create, Start.AddDays(1)));
            Assert.True(await RoundAsync(create, clock, model, researcher));
            var firstMemories = Memories(model.Inputs[0]);
            var secondMemories = Memories(model.Inputs[2]);
            Assert.Contains(secondMemories, line => !firstMemories.Contains(line));
            Assert.Single(researcher.Questions.Where(question => question.Contains("bolsas")));

            // A silent day stores its reason, and an empty answer is a normal silence, not a failure.
            clock.Set(await DueAsync(create, Start.AddDays(2)));
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
            {
                var reasons = await check.SentinelDecisions.Where(d => d.SourceKind == "initiative" && d.Outcome == "round_silent")
                    .Select(d => d.Reason).ToListAsync();
                Assert.Contains("not_relevant", reasons);
                Assert.Contains("nothing_to_ask", reasons);
            }

            // A technical failure is retried in an hour, not in a day.
            var failingDay = await DueAsync(create, Start.AddDays(3));
            clock.Set(failingDay);
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
            {
                var sentinel = await check.Sentinels.SingleAsync();
                Assert.Equal(failingDay.AddHours(1), sentinel.NextRunAt);
                Assert.Contains(await check.SentinelDecisions.Where(d => d.SourceKind == "initiative").Select(d => d.Reason).ToListAsync(),
                    reason => reason == "model_output_invalid");

                // The owner asks what the initiative has been looking into: subjects, outcome, next round and the current failure.
                var status = await new SentinelService(check, new ReminderInterventionStore(check, clock), [Source(check, clock, model, researcher)], clock)
                    .InitiativeStatusAsync(sentinel.Id, default);
                Assert.NotNull(status);
                Assert.Contains(status!.Recent, line => line.Contains("Prazo da matrícula") && line.Contains("avisou"));
                Assert.Contains(status.Recent, line => line.Contains("Bolsas de estudo") && line.Contains("não avisou, not relevant"));
                Assert.NotNull(status.Problem);
                Assert.Equal(failingDay.AddHours(1), status.NextRunAt);
                Assert.True(status.Pool > 200);

                // Paused by the owner: no next look is promised and nothing is called late, even a day later.
                var service = new SentinelService(check, new ReminderInterventionStore(check, clock), [Source(check, clock, model, researcher)], clock);
                await service.UpdateAsync(sentinel.Id, null, null, null, "paused", default);
                clock.Set(failingDay.AddDays(30));
                var paused = await service.InitiativeStatusAsync(sentinel.Id, default);
                Assert.Null(paused!.NextRunAt);
                Assert.False(paused.Late);
            }
        });

    [NodePostgresTests.PostgresFact]
    public Task ThreeFailingDaysTellTheOwnerOnceInTheConversation() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new MovingClock(Start);
            var model = new ScriptedModel(Enumerable.Repeat(InvalidAnswer, 6).ToArray());
            var researcher = new PageResearcher();
            var conversationId = await SeedAsync(create);
            await using (var db = create())
                await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);
            async Task<int> DayAsync(int day)
            {
                clock.Set(Start.AddDays(day));
                Assert.True(await RoundAsync(create, clock, model, researcher));
                await using var check = create();
                return await check.ChatMessages.CountAsync(message => message.Content.Contains("não conseguiu pesquisar"));
            }
            Assert.Equal(0, await DayAsync(0));
            Assert.Equal(0, await DayAsync(1));
            Assert.Equal(1, await DayAsync(2));
            Assert.Equal(1, await DayAsync(3));
        });

    // The real registrations: the worker finds the initiative among its sources, with every dependency resolvable.
    [Fact]
    public void TheRealRegistrationsProvideTheInitiativeSource()
    {
        var values = new Dictionary<string, string?> { ["ConnectionStrings:AegisDatabase"] = "Host=unused;Database=unused" };
        using var services = new ServiceCollection().AddLogging().AddApplication()
            .AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(values).Build()).BuildServiceProvider();
        using var scope = services.CreateScope();
        Assert.Contains(scope.ServiceProvider.GetServices<ISentinelSource>(), source => source is InitiativeSource);
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<SentinelProcessor>());
    }

    [NodePostgresTests.PostgresFact]
    public Task AQuestionThatTimesOutKeepsTheNoticeOfTheOtherQuestion() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new MovingClock(Start);
            var model = new ScriptedModel(TwoThinks("Prazo da matrícula", "Bolsas de estudo"), Judge(notify: true, "deadline_near", Notice));
            var researcher = new PageResearcher { HangAfterFirst = true };
            var conversationId = await SeedAsync(create);
            await using (var db = create())
                await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);

            // The second question never answers: the source ends the round itself, before the worker's own limit.
            Assert.True(await RoundAsync(create, clock, model, researcher, roundLimit: TimeSpan.FromSeconds(5)));
            await using var check = create();
            var notice = await check.ChatMessages.SingleAsync(message => message.Content.Contains(Url));
            Assert.StartsWith(Notice, notice.Content);
            using var cursor = JsonDocument.Parse((await check.SentinelSourceStates.SingleAsync(s => s.Kind == "initiative")).Cursor!);
            var entry = Assert.Single(cursor.RootElement.GetProperty("ledger").EnumerateArray());
            Assert.Equal("Prazo da matrícula", entry.GetProperty("subject").GetString());
            Assert.Equal("notified", entry.GetProperty("outcome").GetString());
        });

    [NodePostgresTests.PostgresFact]
    public Task ANoticeFoundBeforeTheRoundTimesOutIsHeldAndItsCostIsCounted() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            // The clock moves during the round, as it does in real use, so the check before the delivery reads the database.
            var clock = new MovingClock(Start);
            var model = new ScriptedModel(TwoThinks("Prazo da matrícula", "Bolsas de estudo"), Judge(notify: true, "deadline_near", Notice));
            var researcher = new PageResearcher { HangAfterFirst = true, OnHang = () => clock.Set(Start.AddMinutes(5)) };
            var conversationId = await SeedAsync(create);
            await using (var db = create())
                await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);

            Assert.True(await RoundAsync(create, clock, model, researcher, roundLimit: TimeSpan.FromSeconds(5)));
            await using var check = create();
            using var cursor = JsonDocument.Parse((await check.SentinelSourceStates.SingleAsync(s => s.Kind == "initiative")).Cursor!);
            Assert.Single(cursor.RootElement.GetProperty("held").EnumerateArray());
            Assert.Equal(1, cursor.RootElement.GetProperty("dayLooks").GetInt32());
            Assert.True(cursor.RootElement.GetProperty("daySpent").GetDouble() > 0);
        });

    [NodePostgresTests.PostgresFact]
    public Task TheNextDayRoundRunsAfterTwoNoticesAndTheSameDayStaysLimited() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new MovingClock(Start);
            var model = new ScriptedModel(TwoThinks("Prazo da matrícula", "Bolsas de estudo"), Judge(notify: true, "deadline_near", Notice),
                Judge(notify: true, "grant_open", Notice + " Segunda."), Think("Calendário escolar", "Quais datas do calendário escolar valem neste ano?"),
                Judge(notify: false, "not_relevant"));
            var researcher = new PageResearcher();
            var conversationId = await SeedAsync(create);
            await using (var db = create())
                await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);

            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
                Assert.Equal(2, await check.SentinelDecisions.CountAsync(d => d.SourceKind == "initiative" && d.Outcome == "notified"));

            // Later the same day the limit holds: no question is asked again.
            clock.Set(Start.AddHours(2));
            await SetNextRunAsync(create, Start.AddHours(2));
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using (var check = create())
                Assert.Contains("daily_limit_reached", await check.SentinelDecisions.Where(d => d.SourceKind == "initiative" && d.Outcome == "round_silent")
                    .Select(d => d.Reason).ToListAsync());

            // The next daily round runs although the two notices were saved minutes after the first claim.
            var nextDay = await DueAsync(create, Start.AddDays(1));
            clock.Set(nextDay);
            await SetNextRunAsync(create, nextDay);
            Assert.True(await RoundAsync(create, clock, model, researcher));
            await using var after = create();
            Assert.Contains("not_relevant", await after.SentinelDecisions.Where(d => d.SourceKind == "initiative" && d.Outcome == "round_silent")
                .Select(d => d.Reason).ToListAsync());
        });

    // A simulated week on PostgreSQL: an ordinary Monday, a busy Tuesday with four memories, a quiet Wednesday with a date that comes near,
    // and quiet days after. The clock jumps to the next moment the worker or an owner's event needs, never by a fixed hour.
    [NodePostgresTests.PostgresFact]
    public Task ASimulatedWeekCountsLooksModelCallsAndNotices() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var first = Local(0, 7, 0);
            var clock = new MovingClock(first);
            var model = new WeekModel();
            var researcher = new PageResearcher();
            // A seeded draw: the routine looks of the week are the same on every run.
            var random = new Random(7);
            var conversationId = await SeedAsync(create);
            await using (var db = create())
                await new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher, draw: random.NextDouble)], clock)
                    .CreateAsync(conversationId, "", ["initiative"], null, default);
            var local = TimeSpan.FromHours(-3);
            // The owner's day in local time: activity opens a conversation, a memory is told, and a date is recorded for Thursday noon.
            var events = new List<(DateTimeOffset At, string Kind)>
            {
                (Local(0, 9, 0), "talk"), (Local(0, 9, 5), "memory"),
                (Local(1, 8, 0), "talk"), (Local(1, 8, 30), "memory"), (Local(1, 10, 30), "memory"),
                (Local(1, 12, 30), "memory"), (Local(1, 14, 30), "memory"),
                (Local(4, 9, 0), "talk"), (Local(4, 9, 5), "memory"),
            };
            var dates = new List<DateTimeOffset> { Local(3, 12, 0) };
            var now = first;
            var end = first.AddDays(7);
            var looks = new List<DateTimeOffset>();
            var checks = 0;
            var notices = 0;
            while (now < end)
            {
                foreach (var (at, kind) in events.Where(item => item.At <= now).ToList())
                {
                    events.Remove((at, kind));
                    await ApplyAsync(create, conversationId, at, kind, dates.Count > 0 && kind == "memory" && at == Local(0, 9, 5) ? dates[0] : null);
                }
                clock.Set(now);
                var thinks = model.Thinks;
                if (await RoundAsync(create, clock, model, researcher, draw: random.NextDouble)) checks++;
                if (model.Thinks > thinks) looks.Add(now);
                await using (var check = create())
                {
                    var next = (await check.Sentinels.SingleAsync()).NextRunAt;
                    var upcoming = events.Count == 0 ? end : events.Min(item => item.At);
                    now = Max(Min(next, upcoming), now.AddMinutes(1));
                }
            }
            await using (var check = create())
                notices = await check.SentinelDecisions.CountAsync(d => d.SourceKind == "initiative" && d.Outcome == "notified");
            var perDay = looks.GroupBy(look => look.ToOffset(local).Date).OrderBy(group => group.Key).Select(group => group.Count()).ToArray();
            // Every day of the week has a look, none has more than five, and each is outside quiet hours; the other checks cost no model call.
            Assert.Equal(7, perDay.Length);
            Assert.All(perDay, count => Assert.InRange(count, 1, 5));
            Assert.True(checks > looks.Count);
            Assert.All(looks, look => Assert.InRange(look.ToOffset(local).Hour, 7, 21));
        });

    private static DateTimeOffset Local(int dayOffset, int hour, int minute) =>
        new DateTimeOffset(2027, 2, 8, hour, minute, 0, TimeSpan.FromHours(-3)).AddDays(dayOffset).ToUniversalTime();

    private static DateTimeOffset Max(DateTimeOffset first, DateTimeOffset second) => first > second ? first : second;

    private static DateTimeOffset Min(DateTimeOffset first, DateTimeOffset second) => first < second ? first : second;

    private static async Task ApplyAsync(Func<AegisDbContext> create, Guid conversationId, DateTimeOffset at, string kind, DateTimeOffset? validUntil)
    {
        await using var db = create();
        if (kind == "talk")
        {
            // The owner's own message is his activity; a notice or a title change of Aegis is not.
            db.ChatMessages.Add(new ChatMessage(conversationId, "user", "Oi.", at));
            await db.SaveChangesAsync();
            return;
        }
        var attributes = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null,
            MemoryTimePrecision.Unknown);
        var content = validUntil is null
            ? $"Memória da semana {at:yyyy-MM-dd HH:mm}: vou começar um curso técnico de enfermagem neste semestre."
            : "Memória da semana: a bolsa de estudo tem inscrição até quinta-feira, segundo o próprio edital.";
        await new MemoryClaimStore(db).CreateClaimAsync(new MemoryRecord(content, null, validUntil, at, attributes), [], at, default);
    }

    // Answers the thinking step with one new question per look, and the judge with a notice; counts both.
    private sealed class WeekModel : IAegisModelClient
    {
        private int questions;
        public int Thinks { get; private set; }
        public int Judges { get; private set; }

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            var content = request.Request.InputItems![1].GetProperty("content").GetString()!;
            string answer;
            if (content.Contains("lookReason"))
            {
                Thinks++;
                questions++;
                answer = JsonSerializer.Serialize(new
                {
                    items = new[] { new { subject = $"Assunto {questions}", publicQuestion = $"Quais datas do edital número {questions} valem para as bolsas de estudo?",
                        why = "Pode haver prazo que o proprietário não viu.", revisitDays = 30, supports = Array.Empty<int>() } }
                });
            }
            else
            {
                Judges++;
                answer = Judge(notify: true, "deadline_near", $"Aviso {questions}: o edital publicou novas datas, segundo a fonte oficial.");
            }
            return Task.FromResult(new ModelToolResponse(answer, "fixture", "fixture", ModelPurpose.Chat, [], [], null, null,
                new("fixture", "fixture", true, 1, "{}", 200, null, null, null)));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [NodePostgresTests.PostgresFact]
    public Task TheWatchCountsOnlyTheOwnersMessagesAndNoRepeatingReminder() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            await using var db = create();
            var conversation = new Conversation("Chat");
            db.Conversations.Add(conversation);
            await db.SaveChangesAsync();
            db.ChatMessages.Add(new ChatMessage(conversation.Id, "user", "Oi.", Start.AddHours(-3)));
            db.ChatMessages.Add(new ChatMessage(conversation.Id, "assistant", "Um aviso.", Start.AddMinutes(-5)));
            var single = new Reminder("Renovar a matrícula", Start.AddHours(23), "America/Sao_Paulo", null, Start);
            var daily = new Reminder("Tomar o remédio", Start.AddHours(23), "America/Sao_Paulo", null, Start);
            db.Reminders.AddRange(single, daily);
            var series = new ReminderSeries("Tomar o remédio", "UTC", new() { StartDate = "2027-02-10", LocalTime = "14:00" }, null, Start);
            await new ReminderSeriesStore(db, new MovingClock(Start)).AddAsync(series, default);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE reminders SET \"SeriesId\" = {series.Id} WHERE \"Id\" = {daily.Id}");
            var seen = await new InitiativeWatchStore(db).ReadAsync(Start.AddDays(-1), Start.AddHours(-2), Start, default);
            Assert.Equal(Start.AddHours(-3), seen.LastActivityAt);
            // Only the single reminder is a date that is new; the repeating one is not news.
            Assert.Equal(1, seen.DateMarks);
        });

    [NodePostgresTests.PostgresFact]
    public Task TheOwnerSetsTheGapBetweenLooksInHoursWithinFourToTwentyFour() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            var clock = new MovingClock(Start);
            var conversationId = await SeedAsync(create);
            await using var db = create();
            var service = new SentinelService(db, new ReminderInterventionStore(db, clock), [Source(db, clock, new ScriptedModel(), new PageResearcher())], clock);
            await Assert.ThrowsAsync<SentinelException>(() => service.CreateAsync(conversationId, "", ["initiative"], 100, default));
            var created = await service.CreateAsync(conversationId, "", ["initiative"], 720, default);
            Assert.Equal(720, created.IntervalMinutes);
            await Assert.ThrowsAsync<SentinelException>(() => service.UpdateAsync(created.Id, null, null, 2000, null, default));
            var updated = await service.UpdateAsync(created.Id, null, null, 240, null, default);
            Assert.Equal(240, updated.IntervalMinutes);
        });

    private static string TwoThinks(string first, string second) => JsonSerializer.Serialize(new
    {
        items = new[]
        {
            new { subject = first, publicQuestion = "Qual é o prazo oficial da matrícula do curso técnico de enfermagem?", why = "Pode haver prazo que o proprietário não viu.", revisitDays = 30, supports = Array.Empty<int>() },
            new { subject = second, publicQuestion = "Quais bolsas de estudo técnico abriram inscrições neste semestre?", why = "Pode haver prazo que o proprietário não viu.", revisitDays = 30, supports = Array.Empty<int>() },
        }
    });

    // The time the routine look of the cursor is due, or the floor when that is later: the day's look has a drawn time of its own.
    private static async Task<DateTimeOffset> DueAsync(Func<AegisDbContext> create, DateTimeOffset floor)
    {
        await using var db = create();
        using var state = JsonDocument.Parse((await db.SentinelSourceStates.SingleAsync(s => s.Kind == "initiative")).Cursor!);
        var due = state.RootElement.GetProperty("nextQuietAt").GetDateTimeOffset();
        return due > floor ? due : floor;
    }

    private static async Task SetNextRunAsync(Func<AegisDbContext> create, DateTimeOffset nextRun)
    {
        await using var db = create();
        (await db.Sentinels.SingleAsync()).NextRunAt = nextRun;
        await db.SaveChangesAsync();
    }

    private static InitiativeSource Source(AegisDbContext db, TimeProvider clock, IAegisModelClient model, ISentinelTaskResearcher researcher,
        TimeSpan? roundLimit = null, Func<double>? draw = null) =>
        new(researcher, model, (now, ct) => InitiativeSource.ReadContextAsync(new MemoryStore(db), db, now, ct),
            null, clock, null, null, roundLimit, new InitiativeWatchStore(db), draw);

    private static async Task<bool> RoundAsync(Func<AegisDbContext> create, TimeProvider clock, IAegisModelClient model, PageResearcher researcher,
        TimeSpan? roundLimit = null, Func<double>? draw = null)
    {
        await using var db = create();
        return await new SentinelProcessor(db, new ReminderInterventionStore(db, clock), [Source(db, clock, model, researcher, roundLimit, draw)],
            new SentinelEvaluator(model), clock).ProcessNextAsync(default);
    }

    // A conversation and enough old memories that one round cannot read them all: the rotation must move.
    private static async Task<Guid> SeedAsync(Func<AegisDbContext> create)
    {
        await using var db = create();
        var conversation = new Conversation("Chat");
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        var claims = new MemoryClaimStore(db);
        var old = Start.AddYears(-3);
        var attributes = new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null,
            MemoryTimePrecision.Unknown);
        for (var index = 0; index < 260; index++)
            await claims.CreateClaimAsync(new MemoryRecord($"Memória fictícia {index:D3}: " + new string('x', 180), null, null, old, attributes),
                [], old, default);
        return conversation.Id;
    }

    private static List<string> Memories(string evidence) =>
        JsonDocument.Parse(evidence).RootElement.GetProperty("memories").EnumerateArray()
            .Select(memory => memory.GetProperty("text").GetString() ?? "").ToList();

    private static string Think(string subject, string question) => JsonSerializer.Serialize(new
    {
        items = new[] { new { subject, publicQuestion = question, why = "Pode haver prazo que o proprietário não viu.", revisitDays = 30, supports = Array.Empty<int>() } }
    });

    private static string Judge(bool notify, string reason, string? text = null) => JsonSerializer.Serialize(new { notify, reason, text });

    private sealed class MovingClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Set(DateTimeOffset value) => now = value;
    }

    private sealed class PageResearcher : ISentinelTaskResearcher
    {
        public List<string> Questions { get; } = [];

        // Every question after the first never answers, until the caller cancels it.
        public bool HangAfterFirst { get; init; }
        public Action? OnHang { get; init; }

        public async Task<SentinelTaskRound> ResearchAsync(string objective, IReadOnlyList<SentinelKnownFact> recent, int maximum,
            CancellationToken ct, bool withLessons = true)
        {
            Questions.Add(objective);
            if (HangAfterFirst && Questions.Count > 1)
            {
                OnHang?.Invoke();
                await Task.Delay(Timeout.Infinite, ct);
            }
            var fact = new SentinelTaskFact("matricula-prazo", "inscricoes-abertas", "A escola publicou o calendário da matrícula.",
                [new SentinelEvidenceLink("Escola Oficial", "escola.example.test", Url)]);
            return new SentinelTaskRound(Start, [fact], null);
        }
    }

    // Answers in order, one scripted answer per model call: the thinking step, then the judge.
    private sealed class ScriptedModel(params string[] answers) : IAegisModelClient
    {
        private readonly Queue<string> queue = new(answers);

        // The evidence sent to each call, in order.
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
