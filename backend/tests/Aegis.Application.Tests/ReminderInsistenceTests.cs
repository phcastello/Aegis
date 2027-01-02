// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Nodes;
using Aegis.Application.Observability;
using Aegis.Application.Reminders;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Nodes;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Reminders;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0 delivery 2: a task nobody answered comes back. Urgent ones insist until answered; the rest once.
public sealed class ReminderInsistenceTests
{
    private static DateTimeOffset At(string value) => DateTimeOffset.Parse(value).ToUniversalTime();

    // Rings the task at its time, then lets the server return it until it stops. Returns the time of each ring.
    private static async Task<List<DateTimeOffset>> RingUntilItStops(Fixture f, Guid id)
    {
        var rings = new List<DateTimeOffset>();
        var row = await f.Row(id); f.Clock.Advance(row.DueAtUtc - f.Clock.GetUtcNow());
        for (var i = 0; i < 40; i++)
        {
            await f.Processor.ProcessNextAsync(); row = await f.Row(id); rings.Add(row.DueAtUtc);
            if (row.ReturnAt is null) break;
            f.Clock.Advance(row.ReturnAt.Value - f.Clock.GetUtcNow()); await f.Store.ReturnDueAsync(f.Clock.GetUtcNow(), default);
        }
        return rings;
    }

    [Fact]
    public async Task UrgentComesBackTwelveTimesFiveMinutesSixTimesThenFifteenAndStopsOpen()
    {
        using var f = new Fixture(); var r = await f.Add(urgent: true);
        var rings = await RingUntilItStops(f, r.Id);
        Assert.Equal(13, rings.Count);
        var gaps = rings.Zip(rings.Skip(1), (a, b) => (int)(b - a).TotalMinutes).ToArray();
        Assert.Equal([5, 5, 5, 5, 5, 5, 15, 15, 15, 15, 15, 15], gaps);
        var row = await f.Row(r.Id);
        Assert.Equal(12, row.Returns); Assert.Equal(13, row.Generation); Assert.Null(row.ReturnAt); Assert.True(row.IsOpen);
        f.Clock.Advance(TimeSpan.FromHours(5)); await f.Store.ReturnDueAsync(f.Clock.GetUtcNow(), default);
        Assert.Equal(13, (await f.Row(r.Id)).Generation);
    }

    [Fact]
    public async Task PlainComesBackOnceThirtyMinutesLaterAndStopsOpen()
    {
        using var f = new Fixture(); f.Clock.Advance(TimeSpan.FromDays(120)); /* after 2027-01-02, so these rows are not backlog */ var r = await f.Add();
        var rings = await RingUntilItStops(f, r.Id);
        Assert.Equal(2, rings.Count); Assert.Equal(30, (int)(rings[1] - rings[0]).TotalMinutes);
        var row = await f.Row(r.Id);
        Assert.Equal(1, row.Returns); Assert.Null(row.ReturnAt); Assert.True(row.IsOpen); Assert.Equal("rang", row.Phase);
    }

    [Fact]
    public async Task PlainReturnInTheQuietHoursWaitsForSevenButUrgentComesBackAtOnce()
    {
        using var f = new Fixture();
        // 21:50 in Sao Paulo (UTC-3): the first ring is never delayed, its return would fall at 22:20.
        var due = At("2026-09-28T00:50:00Z");
        var plain = await f.Add(due: due, zone: "America/Sao_Paulo"); var urgent = await f.Add(due: due, zone: "America/Sao_Paulo", urgent: true);
        f.Clock.Advance(due - f.Clock.GetUtcNow());
        await f.Processor.ProcessNextAsync(); await f.Processor.ProcessNextAsync();
        Assert.Equal(due, (await f.Row(plain.Id)).TriggeredAt);
        Assert.Equal(At("2026-09-28T10:00:00Z"), (await f.Row(plain.Id)).ReturnAt);
        Assert.Equal(due.AddMinutes(5), (await f.Row(urgent.Id)).ReturnAt);
    }

    [Fact]
    public async Task PlainReturnThatFellDueWhileTheServerWasStoppedInTheNightWaitsForSeven()
    {
        using var f = new Fixture();
        var due = At("2026-09-27T23:00:00Z"); // 20:00 local; the return is set for 20:30 local
        var r = await f.Add(due: due, zone: "America/Sao_Paulo");
        f.Clock.Advance(due - f.Clock.GetUtcNow()); await f.Processor.ProcessNextAsync();
        Assert.Equal(due.AddMinutes(30), (await f.Row(r.Id)).ReturnAt);
        f.Clock.Advance(TimeSpan.FromMinutes(130)); // 22:10 local, server comes back
        await f.Store.ReturnDueAsync(f.Clock.GetUtcNow(), default);
        var row = await f.Row(r.Id);
        Assert.Equal(1, row.Generation); Assert.Equal(At("2026-09-28T10:00:00Z"), row.ReturnAt);
        f.Clock.Advance(row.ReturnAt!.Value - f.Clock.GetUtcNow()); await f.Store.ReturnDueAsync(f.Clock.GetUtcNow(), default);
        Assert.Equal(2, (await f.Row(r.Id)).Generation);
    }

    [Theory]
    [InlineData("acknowledge")]
    [InlineData("done")]
    [InlineData("snooze")]
    [InlineData("cancel")]
    public async Task AnyAnswerEndsTheReturns(string action)
    {
        using var f = new Fixture(); var r = await f.Add(urgent: true);
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        var row = await f.Row(r.Id); Assert.NotNull(row.ReturnAt);
        if (action == "cancel") await f.Store.LockedAsync(r.Id, x => { x.Cancel(f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        else Assert.True((await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), row.Revision, row.Generation, action, 10), default)).Applied);
        row = await f.Row(r.Id); Assert.Null(row.ReturnAt); Assert.Equal(0, row.Returns);
        var generation = row.Generation;
        // No return for the old cycle, whatever the time (a snooze rings again, but as a new cycle).
        f.Clock.Advance(TimeSpan.FromMinutes(7)); await f.Store.ReturnDueAsync(f.Clock.GetUtcNow(), default);
        Assert.Equal(generation, (await f.Row(r.Id)).Generation);
    }

    [Fact]
    public async Task AnswerSentFromAnOlderRingOfTheCycleStillClosesButAfterASnoozeItIsAConflict()
    {
        using var f = new Fixture(); var r = await f.Add(urgent: true);
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        for (var i = 0; i < 3; i++) { f.Clock.Advance(TimeSpan.FromMinutes(5)); await f.Store.ReturnDueAsync(f.Clock.GetUtcNow(), default); await f.Processor.ProcessNextAsync(); }
        var row = await f.Row(r.Id); Assert.Equal(4, row.Generation);
        // "Feito" tapped offline on the first ring, synced after the third return, with the revision of the first ring.
        var done = await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), 3, 1, "done", 10), default);
        Assert.True(done.Applied); Assert.Equal("done", (await f.Row(r.Id)).Phase);
        // A new cycle starts with a snooze: the answer of the previous one is stale.
        var other = await f.Add(urgent: true); f.Clock.Advance(TimeSpan.FromHours(2)); await f.Processor.ProcessNextAsync();
        var first = await f.Row(other.Id);
        Assert.True((await f.Actions.ApplyAsync(other.Id, new(Guid.NewGuid(), first.Revision, first.Generation, "snooze", 10), default)).Applied);
        var stale = await f.Actions.ApplyAsync(other.Id, new(Guid.NewGuid(), first.Revision, first.Generation, "done", 10), default);
        Assert.False(stale.Applied); Assert.True(stale.Conflict);
    }

    [Fact]
    public async Task FailedDeliveryStillReturnsSoAPhoneThatWasOffDoesNotMakeUrgentGiveUp()
    {
        using var f = new Fixture(withNode: false); var r = await f.Add(urgent: true);
        f.Clock.Advance(TimeSpan.FromHours(1));
        Reminder row = await f.Row(r.Id);
        for (var i = 0; i < 40 && row.Status != ReminderStatus.Failed; i++) { await f.Processor.ProcessNextAsync(); row = await f.Row(r.Id); f.Clock.Advance(TimeSpan.FromMinutes(1)); }
        Assert.Equal(ReminderStatus.Failed, row.Status); Assert.NotNull(row.ReturnAt);
        f.Clock.Advance(TimeSpan.FromMinutes(6)); await f.Store.ReturnDueAsync(f.Clock.GetUtcNow(), default);
        row = await f.Row(r.Id); Assert.Equal(2, row.Generation); Assert.Equal(ReminderStatus.Scheduled, row.Status);
    }

    [Fact]
    public async Task SwitchingUrgencyAfterTheRingRecalculatesWhenItComesBack()
    {
        using var f = new Fixture(); var r = await f.Add(); var due = r.DueAtUtc;
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        Assert.Equal(due.AddMinutes(30), (await f.Row(r.Id)).ReturnAt);
        await f.Store.LockedAsync(r.Id, x => { x.Update(null, null, f.Clock.GetUtcNow(), null, true); return Task.FromResult(true); }, default);
        var on = await f.Row(r.Id); Assert.True(on.Urgent); Assert.Equal(due.AddMinutes(5), on.ReturnAt); Assert.Equal(2, on.Revision);
        await f.Store.LockedAsync(r.Id, x => { x.Update(null, null, f.Clock.GetUtcNow(), null, false); return Task.FromResult(true); }, default);
        var off = await f.Row(r.Id); Assert.False(off.Urgent); Assert.Equal(due.AddMinutes(30), off.ReturnAt);
        // Before the ring nothing is scheduled, and the answer in the view tells the screen.
        var ahead = await f.Add(); await f.Store.LockedAsync(ahead.Id, x => { x.Update(null, null, f.Clock.GetUtcNow(), null, true); return Task.FromResult(true); }, default);
        Assert.Null((await f.Row(ahead.Id)).ReturnAt); Assert.Contains("\"urgent\":true", JsonSerializer.Serialize(ReminderService.View(await f.Row(ahead.Id))));
    }

    [Fact]
    public async Task TheNextOccurrenceOfASeriesExpiresTheUnansweredOneOnlyWhenItRings()
    {
        using var f = new Fixture(); f.Clock.Advance(TimeSpan.FromDays(120)); /* after 2027-01-02, so these rows are not backlog */ var now = f.Clock.GetUtcNow();
        var series = new ReminderSeries("Remédio", "UTC", new() { Frequency = "daily", Interval = 1, LocalTime = "09:00", StartDate = "2026-09-27" }, null, now);
        Reminder Occurrence(string day, DateTimeOffset due) { var o = Reminder.ForSeries(series, new(due, day + "T09:00", 1), now); f.Db.Reminders.Add(o); return o; }
        var yesterday = Occurrence("2026-09-27", now.AddHours(1)); var today = Occurrence("2026-09-28", now.AddHours(25)); var later = Occurrence("2026-09-29", now.AddHours(49));
        await f.Db.SaveChangesAsync();
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        Assert.Equal("rang", (await f.Row(yesterday.Id)).Phase);
        // A snoozed one that has not rung yet is not touched either.
        await f.Store.LockedAsync(later.Id, x => { x.SnoozeTo(f.Clock.GetUtcNow(), f.Clock.GetUtcNow().AddHours(33)); return Task.FromResult(true); }, default);
        f.Clock.Advance(TimeSpan.FromHours(24)); await f.Processor.ProcessNextAsync();
        var old = await f.Row(yesterday.Id);
        Assert.Equal("expired", old.Phase); Assert.NotNull(old.ExpiredAt); Assert.Equal(ReminderStatus.Cancelled, old.Status); Assert.False(old.IsOpen);
        Assert.Equal("rang", (await f.Row(today.Id)).Phase); Assert.True((await f.Row(later.Id)).IsOpen);
        // The expired one never returns, and a return of today's leaves the others alone.
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Store.ReturnDueAsync(f.Clock.GetUtcNow(), default);
        Assert.Equal(1, (await f.Row(yesterday.Id)).Generation); Assert.Null((await f.Row(yesterday.Id)).ReturnAt);
    }

    [Fact]
    public async Task SeriesOccurrencesInheritUrgencyAndChangingItReplacesTheFutureOnes()
    {
        using var f = new Fixture(); var seriesStore = new ReminderSeriesStore(f.Db, f.Clock); var service = new ReminderSeriesService(seriesStore, f.Store, f.Clock);
        var rule = new ReminderRecurrenceRule { Frequency = "daily", Interval = 1, LocalTime = "16:00", StartDate = "2026-09-27" };
        var series = await service.CreateAsync(null, "Tira a cerveja", "UTC", rule, "allEligible", default, urgent: true);
        Assert.True(series.Urgent); Assert.All(await f.Db.Reminders.Where(x => x.SeriesId == series.Id).ToListAsync(), x => Assert.True(x.Urgent));
        await service.ChangeAsync(null, series.Id, series.Revision, "update", null, null, null, default, urgent: false);
        var rows = await f.Db.Reminders.Where(x => x.SeriesId == series.Id && x.Status == ReminderStatus.Scheduled).ToListAsync();
        Assert.NotEmpty(rows); Assert.All(rows, x => Assert.False(x.Urgent));
        Assert.Contains("\"urgent\":false", JsonSerializer.Serialize(ReminderSeriesService.View(await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync())));
    }

    [Fact]
    public async Task ToolsCarryUrgentAndThePromptSaysWhenToUseIt()
    {
        using var f = new Fixture(); var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "cerveja");
        var created = await new ReminderCreateTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { text = "Tira a cerveja do freezer", dueAt = f.Due, urgent = true }), context);
        Assert.True(created.Success, created.Content); Assert.Contains("\"urgent\":true", created.Content); Assert.Contains("\"revision\":1", created.Content);
        var id = JsonDocument.Parse(created.Content).RootElement.GetProperty("reminderId").GetGuid();
        var changed = await new ReminderUpdateTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderId = id, urgent = false }), context);
        Assert.True(changed.Success, changed.Content); Assert.Contains("\"urgent\":false", changed.Content);
        var seriesService = new ReminderSeriesService(new ReminderSeriesStore(f.Db, f.Clock), f.Store, f.Clock);
        var rule = JsonSerializer.SerializeToElement(new { frequency = "daily", interval = 1, localTime = "16:00", startDate = "2026-09-27" });
        var series = await new ReminderSeriesCreateTool(seriesService).ExecuteAsync(JsonSerializer.SerializeToElement(new { text = "Remédio", timeZoneId = "UTC", urgent = true, rule }), context);
        Assert.True(series.Success, series.Content); Assert.Contains("\"urgent\":true", series.Content);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "backend/src/Aegis.Api/Prompts/aegis_identity.md"))) dir = dir.Parent;
        var prompt = File.ReadAllText(Path.Combine(dir!.FullName, "backend/src/Aegis.Api/Prompts/aegis_identity.md"));
        Assert.Contains("Use `urgent` só quando Pedro pedir insistência ou quando esquecer causar prejuízo em poucas horas", prompt);
    }

    [Fact]
    public async Task ASnoozedOccurrenceThatRingsAgainDoesNotExpireTheUnansweredOne()
    {
        using var f = new Fixture(); f.Clock.Advance(TimeSpan.FromDays(120)); /* after 2027-01-02, so these rows are not backlog */ var now = f.Clock.GetUtcNow();
        var series = new ReminderSeries("Remédio", "UTC", new() { Frequency = "daily", Interval = 1, LocalTime = "09:00", StartDate = "2026-09-27" }, null, now);
        Reminder Occurrence(string day, DateTimeOffset due) { var o = Reminder.ForSeries(series, new(due, day + "T09:00", 1), now); f.Db.Reminders.Add(o); return o; }
        var yesterday = Occurrence("2026-09-27", now.AddHours(1)); var today = Occurrence("2026-09-28", now.AddHours(25));
        await f.Db.SaveChangesAsync();
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        await f.Store.LockedAsync(today.Id, x => { x.SnoozeTo(f.Clock.GetUtcNow(), f.Clock.GetUtcNow().AddHours(3)); return Task.FromResult(true); }, default);
        f.Clock.Advance(TimeSpan.FromHours(3)); await f.Processor.ProcessNextAsync();
        Assert.Equal("rang", (await f.Row(today.Id)).Phase); Assert.Equal(2, (await f.Row(today.Id)).Generation);
        Assert.Equal("rang", (await f.Row(yesterday.Id)).Phase);
    }

    [Fact]
    public async Task EditingAfterTheRingKeepsTheButtonsOfTheRingWorking()
    {
        using var f = new Fixture(); var r = await f.Add(urgent: true);
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        var ring = await f.Row(r.Id);
        await f.Store.LockedAsync(r.Id, x => { x.Update("Outro texto", null, f.Clock.GetUtcNow(), null, false); return Task.FromResult(true); }, default);
        Assert.True((await f.Row(r.Id)).Revision > ring.Revision);
        // The notification posted before the edit still answers with its own revision and generation.
        Assert.True((await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), ring.Revision, ring.Generation, "done", 10), default)).Applied);
        Assert.Equal("done", (await f.Row(r.Id)).Phase); Assert.Null((await f.Row(r.Id)).ReturnAt);
    }

    private sealed class Fixture : IDisposable
    {
        public Guid Conversation { get; } = Guid.NewGuid();
        public string Due => "2026-09-27T16:00:00-03:00";
        public ReminderTests.TestClock Clock { get; } = new();
        public AegisDbContext Db { get; }
        public AegisMetrics Metrics { get; } = new();
        public ReminderStore Store { get; }
        public ReminderService Service { get; }
        public ReminderActionService Actions { get; }
        public ReminderProcessor Processor { get; }
        public Fixture(bool withNode = true)
        {
            var live = new ReminderTests.LiveConnections(); var background = new ReminderTests.BackgroundRoutes(); var native = new ReminderTests.NativeDelivery();
            Db = new(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            if (withNode)
            {
                var node = new AegisNode(Guid.NewGuid(), "fixture", NodePlatform.Windows, "0.7.0-unstable.11", 1, Clock.GetUtcNow());
                Db.Nodes.Add(node); Db.NodeCapabilities.Add(new(node.Id, "notification.show", 1)); live.Nodes[node.Id] = [new("notification.show", 1)]; Db.SaveChanges();
            }
            Store = new(Db); Service = new(Store, Clock, Metrics); Actions = new(new ReminderActionStore(Db, Store, Clock));
            var registry = new NodeRegistry(Db, Clock, live, background); var resolver = new NodeTargetResolver(registry, live, background);
            Processor = new(Db, Store, resolver, new NodeNotificationDispatcher(registry, resolver, live, native, native, background, Clock), Clock, Metrics, registry);
        }
        public async Task<Reminder> Add(DateTimeOffset? due = null, string zone = "UTC", bool urgent = false)
        {
            var now = Clock.GetUtcNow(); var r = new Reminder("teste", due ?? now.AddHours(1), zone, Conversation, now); r.SetUrgent(urgent, now);
            Db.Reminders.Add(r); await Db.SaveChangesAsync(); return r;
        }
        public Task<Reminder> Row(Guid id) => Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == id);
        public void Dispose() { Db.Dispose(); Metrics.Dispose(); }
    }
}

// The return step and the series expiry must also translate to real SQL on the migrated schema.
public sealed class ReminderInsistencePostgresTests
{
    private static AegisDbContext CreateDb(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("AEGIS_REMINDER_TEST_DATABASE") + ";Search Path=" + schema,
            options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    [ReminderPostgresTests.PostgresFact]
    public async Task MigratedSchemaReturnsOnlyDueUnansweredRowsAndExpiresTheOldSeriesOccurrence()
    {
        var schema = "insist_" + Guid.NewGuid().ToString("N"); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        await using var db = CreateDb(schema);
        try
        {
            await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\""); await db.Database.MigrateAsync();
            Reminder Rang(bool urgent) { var r = new Reminder("x", now.AddMinutes(1), "UTC", null, now); r.SetUrgent(urgent, now); db.Reminders.Add(r); return r; }
            var due = Rang(true); var answered = Rang(true); var later = Rang(true);
            foreach (var r in new[] { due, answered, later }) { r.BeginTrigger(now.AddMinutes(1)); r.Finish(null, true, now.AddMinutes(1)); }
            answered.Acknowledge(now.AddMinutes(2));
            await db.SaveChangesAsync();
            var store = new ReminderStore(db);
            clock.Advance(TimeSpan.FromMinutes(6)); // 5 minutes after the ring
            await store.ReturnDueAsync(clock.GetUtcNow(), default);
            var rows = await db.Reminders.AsNoTracking().ToDictionaryAsync(r => r.Id);
            Assert.Equal([2, 2, 1], [rows[due.Id].Generation, rows[later.Id].Generation, rows[answered.Id].Generation]);
            Assert.Equal(1, rows[due.Id].Returns); Assert.Null(rows[due.Id].TriggeredAt); Assert.Null(rows[due.Id].ReturnAt);
            Assert.Null(rows[answered.Id].ReturnAt);
            var series = new ReminderSeries("Remédio", "UTC", new() { Frequency = "daily", Interval = 1, LocalTime = "09:00", StartDate = "2026-09-27" }, null, now);
            var old = Reminder.ForSeries(series, new(now, "2026-09-27T09:00", 1), now); old.BeginTrigger(now);
            db.Set<ReminderSeries>().Add(series); db.Reminders.Add(old); await db.SaveChangesAsync();
            var ids = await db.Reminders.Where(Reminder.OpenExpression).Where(o => o.SeriesId == series.Id && o.DueAtUtc <= now.AddDays(1) && (o.TriggeredAt != null || o.Returns > 0)).Select(o => o.Id).ToListAsync();
            Assert.Equal([old.Id], ids);
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS \"" + schema + "\" CASCADE"); }
    }

    // The worker picks the row without a lock and rechecks it under the row lock: an answer that commits first wins.
    [ReminderPostgresTests.PostgresFact]
    public async Task AnAnswerCommittedWhileTheWorkerWaitsForTheRowLockStopsTheReturn()
    {
        var schema = "insist_" + Guid.NewGuid().ToString("N"); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        await using var db = CreateDb(schema); await using var other = CreateDb(schema);
        try
        {
            await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\""); await db.Database.MigrateAsync();
            var r = new Reminder("x", now.AddMinutes(1), "UTC", null, now); r.SetUrgent(true, now, touch: false); r.BeginTrigger(now.AddMinutes(1)); r.Finish(null, true, now.AddMinutes(1));
            db.Reminders.Add(r); await db.SaveChangesAsync(); Assert.NotNull(r.ReturnAt);
            clock.Advance(TimeSpan.FromMinutes(7));
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM reminders WHERE \"Id\" = {r.Id} FOR UPDATE");
            var worker = new ReminderStore(other).ReturnDueAsync(clock.GetUtcNow(), default);
            await Task.Delay(1000); Assert.False(worker.IsCompleted);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE reminders SET \"AcknowledgedAt\" = {now}, \"SeenAt\" = {now}, \"ReturnAt\" = NULL WHERE \"Id\" = {r.Id}");
            await tx.CommitAsync(); await worker;
            var row = await db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
            Assert.Equal(1, row.Generation); Assert.Equal(0, row.Returns); Assert.Equal("seen", row.Phase);
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS \"" + schema + "\" CASCADE"); }
    }
}
