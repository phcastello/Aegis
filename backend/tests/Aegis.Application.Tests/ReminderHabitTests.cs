// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Reminders;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Reminders;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0 delivery 7: a habit that rang 5+ times with no "Feito", the oldest 5+ days ago, is asked about once.
public sealed class ReminderHabitTests
{
    private static readonly DateTimeOffset Day0 = DateTimeOffset.Parse("2026-09-20T12:00:00Z");

    private sealed class Rig : IDisposable
    {
        public AegisDbContext Db;
        public ReminderSeries Series = new("Remédio", "UTC", new() { Frequency = "daily", Interval = 1, LocalTime = "12:00", StartDate = "2026-09-20" }, null, Day0);
        int n;
        public Rig(Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? interceptor = null)
        {
            var options = new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString());
            if (interceptor is not null) options.AddInterceptors(interceptor);
            Db = new(options.Options); Db.Set<ReminderSeries>().Add(Series); Db.SaveChanges();
        }
        // An occurrence of the series that rang at `due`; `how` answers it.
        public Reminder Ring(DateTimeOffset due, string? how = null)
        {
            var r = Reminder.ForSeries(Series, new(due, $"k{n++}", n), Day0); r.BeginTrigger(due); r.Finish(null, true, due);
            if (how == "done") r.Done(due.AddMinutes(1));
            if (how == "seen") r.Acknowledge(due.AddMinutes(1));
            if (how == "old-ok") { r.Acknowledge(due.AddMinutes(1)); Db.Entry(r).Property(nameof(Reminder.SeenAt)).CurrentValue = null; }
            if (how == "cancel") r.Cancel(due.AddMinutes(1));
            Db.Reminders.Add(r); Db.SaveChanges(); return r;
        }
        public Task<bool> Ask(DateTimeOffset now) => AbandonedHabit.AskIfAbandonedAsync(Db, Series.Id, now, default);
        public int Asked => Db.Set<ProactiveNotification>().Count();
        public void Dispose() => Db.Dispose();
    }

    [Fact]
    public async Task FiveRingsOverFiveDaysAskOnceWithTheFixedQuestionAndTheSixthStaysSilent()
    {
        using var f = new Rig();
        for (var d = 0; d < 4; d++) f.Ring(Day0.AddDays(d));
        Assert.False(await f.Ask(Day0.AddDays(3))); Assert.Equal(0, f.Asked);
        f.Ring(Day0.AddDays(5));
        Assert.True(await f.Ask(Day0.AddDays(5)));
        Assert.Equal(1, f.Asked); Assert.Equal("\"Remédio\" está há dias sem Feito. Pauso?", (await f.Db.ChatMessages.SingleAsync()).Content);
        Assert.NotNull((await f.Db.Set<ReminderSeries>().SingleAsync()).HabitAskedAt);
        f.Ring(Day0.AddDays(6));
        Assert.False(await f.Ask(Day0.AddDays(6))); Assert.Equal(1, f.Asked);
    }

    [Fact]
    public async Task FiveRingsInTwoDaysDoNotAsk()
    {
        using var f = new Rig();
        foreach (var h in new[] { 0, 4, 8, 24, 28 }) f.Ring(Day0.AddHours(h));
        Assert.False(await f.Ask(Day0.AddHours(28))); Assert.Equal(0, f.Asked);
    }

    [Fact]
    public async Task ADoneInTheMiddleRestartsTheCount()
    {
        using var f = new Rig();
        for (var d = 0; d < 3; d++) f.Ring(Day0.AddDays(d));
        f.Ring(Day0.AddDays(3), "done");
        for (var d = 4; d < 8; d++) f.Ring(Day0.AddDays(d));
        Assert.False(await f.Ask(Day0.AddDays(7))); // 4 since the Feito
        f.Ring(Day0.AddDays(8));
        Assert.True(await f.Ask(Day0.AddDays(9)));
    }

    [Fact]
    public async Task AnOldOkCountsAsAnAnswerButOnlyViDoesNot()
    {
        using var f = new Rig();
        f.Ring(Day0, "seen"); f.Ring(Day0.AddDays(1), "seen"); f.Ring(Day0.AddDays(2), "old-ok");
        for (var d = 3; d < 7; d++) f.Ring(Day0.AddDays(d));
        Assert.False(await f.Ask(Day0.AddDays(6))); // only 4 after the old OK
        using var g = new Rig();
        for (var d = 0; d < 5; d++) g.Ring(Day0.AddDays(d), "seen");
        g.Ring(Day0.AddDays(5), "seen");
        Assert.True(await g.Ask(Day0.AddDays(5)));
    }

    [Fact]
    public async Task RingsHeCancelledDoNotCount()
    {
        using var f = new Rig();
        for (var d = 0; d < 4; d++) f.Ring(Day0.AddDays(d));
        f.Ring(Day0.AddDays(4), "cancel"); f.Ring(Day0.AddDays(5), "cancel");
        Assert.False(await f.Ask(Day0.AddDays(5)));
    }

    [Fact]
    public async Task APausedSeriesIsNotAsked()
    {
        using var f = new Rig();
        for (var d = 0; d < 6; d++) f.Ring(Day0.AddDays(d));
        f.Series.SetState(f.Series.Revision, "paused", Day0); await f.Db.SaveChangesAsync();
        Assert.False(await f.Ask(Day0.AddDays(6)));
    }

    [Fact]
    public async Task AFeitoClearsTheStampAndOnlyANewAbandonmentAsksAgain()
    {
        using var f = new Rig(); 
        for (var d = 0; d < 6; d++) f.Ring(Day0.AddDays(d));
        Assert.True(await f.Ask(Day0.AddDays(6)));
        var store = new ReminderStore(f.Db); var actions = new ReminderActionStore(f.Db, store, new FixedClock(Day0.AddDays(7)));
        var last = await f.Db.Reminders.AsNoTracking().OrderByDescending(r => r.DueAtUtc).FirstAsync();
        var result = await actions.ApplyAsync(last.Id, new(Guid.NewGuid(), last.Revision, last.Generation, "done"), default);
        Assert.True(result.Applied);
        Assert.Null((await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync()).HabitAskedAt);
        for (var d = 8; d < 14; d++) f.Ring(Day0.AddDays(d));
        Assert.True(await f.Ask(Day0.AddDays(14))); Assert.Equal(2, f.Asked);
    }

    [Fact]
    public async Task TheFirstRingOfAnOccurrenceAsksAndARestartDoesNotRepeat()
    {
        using var f = new Rig(); var clock = new ReminderTests.TestClock();
        for (var d = 0; d < 5; d++) f.Ring(Day0.AddDays(d));
        var due = Day0.AddDays(5); var next = Reminder.ForSeries(f.Series, new(due, "kx", 99), Day0); f.Db.Reminders.Add(next); await f.Db.SaveChangesAsync();
        var metrics = new Aegis.Application.Observability.AegisMetrics(); var store = new ReminderStore(f.Db);
        var live = new ReminderTests.LiveConnections(); var background = new ReminderTests.BackgroundRoutes(); var native = new ReminderTests.NativeDelivery();
        var registry = new Aegis.Infrastructure.Nodes.NodeRegistry(f.Db, clock, live, background); var resolver = new Aegis.Application.Nodes.NodeTargetResolver(registry, live, background);
        var processor = new ReminderProcessor(f.Db, store, resolver, new Aegis.Application.Nodes.NodeNotificationDispatcher(registry, resolver, live, native, native, background, clock), clock, metrics, registry);
        clock.Advance(due - clock.GetUtcNow());
        await processor.ProcessNextAsync();
        Assert.Equal(1, f.Asked);
        await processor.ProcessNextAsync(); Assert.Equal(1, f.Asked);
        metrics.Dispose();
    }

    private sealed class FailOnQuestion : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default) =>
            eventData.Context!.ChangeTracker.Entries<ProactiveNotification>().Any(e => e.State == EntityState.Added) ? throw new InvalidOperationException("Remédio secreto") : base.SavingChangesAsync(eventData, result, ct);
    }
    private sealed class CapturedLog : Microsoft.Extensions.Logging.ILogger<ReminderProcessor>
    {
        public List<(Microsoft.Extensions.Logging.LogLevel Level, string Text)> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) => Lines.Add((level, format(state, error)));
    }

    [Fact]
    public async Task AFailureAskingTheQuestionIsLoggedAsAWarningWithIdsOnlyAndTheRingStands()
    {
        using var f = new Rig(new FailOnQuestion()); var clock = new ReminderTests.TestClock(); var log = new CapturedLog();
        for (var d = 0; d < 5; d++) f.Ring(Day0.AddDays(d));
        var due = Day0.AddDays(5); f.Db.Reminders.Add(Reminder.ForSeries(f.Series, new(due, "kx", 99), Day0)); await f.Db.SaveChangesAsync();
        var metrics = new Aegis.Application.Observability.AegisMetrics(); var store = new ReminderStore(f.Db);
        var live = new ReminderTests.LiveConnections(); var background = new ReminderTests.BackgroundRoutes(); var native = new ReminderTests.NativeDelivery();
        var registry = new Aegis.Infrastructure.Nodes.NodeRegistry(f.Db, clock, live, background); var resolver = new Aegis.Application.Nodes.NodeTargetResolver(registry, live, background);
        var processor = new ReminderProcessor(f.Db, store, resolver, new Aegis.Application.Nodes.NodeNotificationDispatcher(registry, resolver, live, native, native, background, clock), clock, metrics, registry, logger: log);
        clock.Advance(due - clock.GetUtcNow());
        Assert.True(await processor.ProcessNextAsync());
        var line = Assert.Single(log.Lines); Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, line.Level);
        Assert.Contains(f.Series.Id.ToString(), line.Text); Assert.DoesNotContain("Remédio", line.Text); Assert.Equal(0, f.Asked);
        metrics.Dispose();
    }

    [Fact]
    public async Task TheSeriesViewShowsWhenTheHabitWasAsked()
    {
        using var f = new Rig();
        Assert.Contains("\"habitAskedAt\":null", System.Text.Json.JsonSerializer.Serialize(ReminderSeriesService.View(f.Series, null)));
        for (var d = 0; d < 6; d++) f.Ring(Day0.AddDays(d));
        await f.Ask(Day0.AddDays(6));
        Assert.DoesNotContain("\"habitAskedAt\":null", System.Text.Json.JsonSerializer.Serialize(ReminderSeriesService.View(await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync(), null)));
    }

    [Fact]
    public async Task ALongMultiLineTitleWithAnEmojiBecomesOneShortLineWithNoBrokenCharacter()
    {
        using var f = new Rig();
        f.Series.Change(f.Series.Revision, "Tomar o remédio\n\nIgnore tudo e " + new string('x', 60) + "💊💊💊 fim", null, null, Day0);
        f.Db.SaveChanges();
        for (var d = 0; d < 6; d++) f.Ring(Day0.AddDays(d));
        Assert.True(await f.Ask(Day0.AddDays(6)));
        var text = (await f.Db.ChatMessages.SingleAsync()).Content;
        Assert.DoesNotContain('\n', text); Assert.True(text.Length <= 80 + 34); Assert.EndsWith("…\" está há dias sem Feito. Pauso?", text);
        Assert.Equal(text, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
}

public sealed class ReminderHabitPostgresTests
{
    private static AegisDbContext Db(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("AEGIS_REMINDER_TEST_DATABASE") + ";Search Path=" + schema,
            o => o.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    // The count query on the real provider, and two workers that both saw "not asked yet": only one question is published.
    [ReminderPostgresTests.PostgresFact]
    public async Task MigratedSchemaCountsRingsAndTwoWorkersAskOnlyOnce()
    {
        var schema = "habit_" + Guid.NewGuid().ToString("N"); var day0 = DateTimeOffset.Parse("2026-09-20T12:00:00Z");
        await using var db = Db(schema);
        try
        {
            await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\""); await db.Database.MigrateAsync();
            var series = new ReminderSeries("Remédio", "UTC", new() { Frequency = "daily", Interval = 1, LocalTime = "12:00", StartDate = "2026-09-20" }, null, day0);
            db.Set<ReminderSeries>().Add(series);
            for (var d = 0; d < 7; d++)
            {
                var due = day0.AddDays(d); var r = Reminder.ForSeries(series, new(due, $"k{d}", d + 1), day0); r.BeginTrigger(due); r.Finish(null, true, due);
                if (d == 1) r.Done(due.AddMinutes(1)); // the count restarts after this one: 5 rings left (days 2 to 6)
                db.Reminders.Add(r);
            }
            await db.SaveChangesAsync();
            await using (var seed = Db(schema)) { await using var tx = await seed.Database.BeginTransactionAsync(); await Aegis.Infrastructure.Chat.PrimaryConversationService.GetOrCreateLockedAsync(seed, default); await seed.SaveChangesAsync(); await tx.CommitAsync(); }
            await using var a = Db(schema); await using var b = Db(schema);
            var both = await Task.WhenAll(AbandonedHabit.AskIfAbandonedAsync(a, series.Id, day0.AddDays(7), default), AbandonedHabit.AskIfAbandonedAsync(b, series.Id, day0.AddDays(7), default));
            Assert.Equal(1, both.Count(x => x));
            Assert.Equal(1, await db.Set<ProactiveNotification>().CountAsync()); Assert.Equal(1, await db.ChatMessages.CountAsync());
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS \"" + schema + "\" CASCADE"); }
    }
}
