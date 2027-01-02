// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Api.Controllers;
using Aegis.Application.Nodes;
using Aegis.Application.Observability;
using Aegis.Application.Reminders;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Nodes;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Reminders;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0 delivery 1: "Feito" (done) and "Vi" (seen) are different, and a task may have no time.
public sealed partial class ReminderTaskTests
{
    private static ReminderActionRequest Ask(Reminder r, string action, int? revision = null, int? generation = null, int minutes = 10) =>
        new(Guid.NewGuid(), revision ?? r.Revision, generation ?? r.Generation, action, minutes);

    [Fact]
    public async Task PhaseFollowsTheTableInOrderAndOpenMeansTheSameInCodeAndQuery()
    {
        using var f = new Fixture(); f.Clock.Advance(TimeSpan.FromDays(120)); /* after 2027-01-02, so these rows are not backlog */ var now = f.Clock.GetUtcNow();
        Reminder Make() { var r = new Reminder("x", now.AddHours(1), "UTC", null, now); f.Db.Reminders.Add(r); return r; }
        var scheduled = Make();
        var rang = Make(); rang.BeginTrigger(now);
        var untimed = Reminder.Untimed("y", "UTC", null, now); f.Db.Reminders.Add(untimed);
        var waiting = Reminder.Untimed("z", "UTC", null, now); f.Db.Reminders.Add(waiting);
        f.Db.Entry(waiting).Property(r => r.WaitRuleId).CurrentValue = Guid.NewGuid();
        var done = Make(); done.Done(now);
        var expired = Make(); f.Db.Entry(expired).Property(r => r.ExpiredAt).CurrentValue = now;
        var cancelled = Make(); cancelled.Cancel(now);
        var seen = Make(); seen.BeginTrigger(now); seen.Acknowledge(now);
        var acknowledged = Make(); acknowledged.BeginTrigger(now); f.Db.Entry(acknowledged).Property(r => r.AcknowledgedAt).CurrentValue = now;
        var paused = Make(); paused.PauseFutureForSeries(now);
        var failed = Make(); failed.BeginTrigger(now); failed.Finish(null, false, now);
        await f.Db.SaveChangesAsync();
        var expected = new (Reminder Row, string Phase, bool Open)[]
        {
            (done, "done", false), (expired, "expired", false), (cancelled, "cancelled", false), (seen, "seen", true), (acknowledged, "acknowledged", false),
            (paused, "paused", true), (failed, "failed", true), (waiting, "waiting", true), (untimed, "untimed", true), (rang, "rang", true), (scheduled, "scheduled", true)
        };
        foreach (var (row, phase, open) in expected) { Assert.Equal(phase, row.Phase); Assert.Equal(open, row.IsOpen); }
        var openInQuery = (await f.Db.Reminders.Where(Reminder.OpenExpression).Select(r => r.Id).ToListAsync()).ToHashSet();
        Assert.Equal(expected.Where(e => e.Open).Select(e => e.Row.Id).ToHashSet(), openInQuery);
    }

    [Fact]
    public async Task DoneClosesEvenBeforeTheTimeAndNeverRingsAfterwards()
    {
        using var f = new Fixture(); var r = await f.Create(); var actions = f.Actions;
        var result = await actions.ApplyAsync(r.Id, Ask(r, "done"), default);
        Assert.True(result.Applied);
        var row = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.Equal("done", row.Phase); Assert.NotNull(row.DoneAt); Assert.NotNull(row.AcknowledgedAt); Assert.NotNull(row.TriggeredAt);
        f.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Null(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
        Assert.False((await actions.ApplyAsync(r.Id, Ask(row, "done"), default)).Applied);
    }

    [Fact]
    public async Task SeenSilencesButTheTaskStaysOpenAndOnlyDoneOrSnoozeClosesIt()
    {
        using var f = new Fixture(); f.Clock.Advance(TimeSpan.FromDays(120)); /* after 2027-01-02, so these rows are not backlog */ var r = await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        var ringing = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.Equal("rang", ringing.Phase);
        Assert.True((await f.Actions.ApplyAsync(r.Id, Ask(ringing, "acknowledge"), default)).Applied);
        var seen = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.Equal("seen", seen.Phase); Assert.True(seen.IsOpen); Assert.Null(seen.DoneAt);
        Assert.Single(await f.Store.ListAsync(null, null, 20, "open", f.Clock.GetUtcNow(), default));
        Assert.Empty(await f.Store.ListAsync(null, null, 20, "scheduled", f.Clock.GetUtcNow(), default));
        Assert.Null(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
        Assert.True((await f.Actions.ApplyAsync(r.Id, Ask(seen, "done"), default)).Applied);
        Assert.Empty(await f.Store.ListAsync(null, null, 20, "open", f.Clock.GetUtcNow(), default));
    }

    [Fact]
    public async Task AnOkFromBeforeTheMigrationStaysClosedAndIsNotListedAsOpen()
    {
        using var f = new Fixture(); var r = await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        var row = (await f.Db.Reminders.FindAsync(r.Id))!;
        f.Db.Entry(row).Property(x => x.AcknowledgedAt).CurrentValue = f.Clock.GetUtcNow(); await f.Db.SaveChangesAsync();
        Assert.Equal("acknowledged", row.Phase);
        Assert.Empty(await f.Store.ListAsync(null, null, 20, "open", f.Clock.GetUtcNow(), default));
    }

    [Fact]
    public async Task ReopenBringsADoneTaskBackSeenAndSilent()
    {
        using var f = new Fixture(); var r = await f.Create();
        f.Clock.Advance(TimeSpan.FromMinutes(90)); // the time has passed: nothing left to ring
        await f.Actions.ApplyAsync(r.Id, Ask(r, "done"), default);
        var done = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.False((await f.Actions.ApplyAsync(r.Id, Ask(done, "reopen", revision: done.Revision - 1), default)).Applied);
        Assert.True((await f.Actions.ApplyAsync(r.Id, Ask(done, "reopen"), default)).Applied);
        var back = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.Equal("seen", back.Phase); Assert.Null(back.DoneAt);
        f.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Null(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
    }

    [Fact]
    public async Task ReopenBeforeTheTimeSchedulesItAgainAtTheSameTimeAndItRings()
    {
        using var f = new Fixture(); var r = await f.Create(); var due = r.DueAtUtc;
        await f.Actions.ApplyAsync(r.Id, Ask(r, "done"), default);
        var done = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.True((await f.Actions.ApplyAsync(r.Id, Ask(done, "reopen"), default)).Applied);
        var back = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.Equal("scheduled", back.Phase); Assert.Null(back.DoneAt); Assert.Equal(due, back.DueAtUtc); Assert.Equal(done.Generation + 1, back.Generation);
        Assert.Null(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
        f.Clock.Advance(TimeSpan.FromHours(1));
        Assert.NotNull(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
    }

    [Fact]
    public async Task RowsThatRangBeforeTasksBeganAreHistoryNotOpenButCanStillBeDone()
    {
        using var f = new Fixture(); var old = DateTimeOffset.Parse("2026-12-20T12:00:00Z"); var recent = DateTimeOffset.Parse("2027-01-05T12:00:00Z");
        Reminder Rang(DateTimeOffset at, bool fail = false) { var r = new Reminder("x", at, "UTC", null, at.AddHours(-1)); r.BeginTrigger(at); r.Finish(null, !fail, at); f.Db.Reminders.Add(r); return r; }
        var oldRang = Rang(old); var oldFailed = Rang(old.AddDays(-1), fail: true); var newRang = Rang(recent);
        var oldScheduled = new Reminder("x", old, "UTC", null, old.AddHours(-1)); f.Db.Reminders.Add(oldScheduled);
        await f.Db.SaveChangesAsync();
        Assert.Equal(["acknowledged", "acknowledged", "rang", "scheduled"], new[] { oldRang, oldFailed, newRang, oldScheduled }.Select(r => r.Phase));
        Assert.Equal([oldScheduled.Id, newRang.Id], (await f.Store.ListAsync(null, null, 20, "open", recent, default)).Select(r => r.Id));
        var controller = new RemindersController(f.Db, f.Store, f.Actions, f.Clock, new ReminderSeriesStore(f.Db, f.Clock));
        // the v2 list puts the backlog last, behind open and scheduled rows
        var ids = JsonSerializer.SerializeToElement(((OkObjectResult)await controller.List(default, v: 2)).Value).GetProperty("reminders").EnumerateArray().Select(x => x.GetProperty("reminderId").GetGuid()).ToArray();
        Assert.Equal([newRang.Id, oldScheduled.Id, oldRang.Id, oldFailed.Id], ids);
        Assert.True((await f.Actions.ApplyAsync(oldRang.Id, Ask(oldRang, "done"), default)).Applied);
        Assert.Equal("done", (await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == oldRang.Id)).Phase);
    }

    [Fact]
    public void ReopenOfASeriesOccurrenceBeforeItsTimeSchedulesItAgain()
    {
        var now = DateTimeOffset.Parse("2027-01-02T10:00:00Z");
        var series = new ReminderSeries("x", "UTC", new ReminderRecurrenceRule { StartDate = "2027-01-03" }, null, now);
        var occurrence = Reminder.ForSeries(series, series.Next(now)!, now); var due = occurrence.DueAtUtc;
        occurrence.Done(now); occurrence.Reopen(now);
        Assert.Equal("scheduled", occurrence.Phase); Assert.Equal(due, occurrence.DueAtUtc); Assert.Equal(2, occurrence.Generation);
    }

    [Fact]
    public void TheCycleIsTheFirstRingAndItsReturnsAndOnlyThoseAnswersCount()
    {
        var now = DateTimeOffset.Parse("2026-09-27T13:00:00Z");
        var r = new Reminder("x", now.AddHours(1), "UTC", null, now); r.BeginTrigger(now);
        for (var i = 0; i < 2; i++) r.Snooze(now, 10); // generation 3, no returns: cycle is only generation 3
        Assert.Equal(3, r.Generation);
        Assert.Throws<ArgumentException>(() => r.Acknowledge(now)); // snoozed, not rung again
        r.BeginTrigger(now);
        Assert.False(ReminderActionStore.Accepts(r, new(Guid.NewGuid(), r.Revision, 2, "done")));
        Assert.True(ReminderActionStore.Accepts(r, new(Guid.NewGuid(), r.Revision, 3, "done")));
        typeof(Reminder).GetProperty(nameof(Reminder.Returns))!.SetValue(r, 2); // generations 1..3 are one cycle
        Assert.True(ReminderActionStore.Accepts(r, new(Guid.NewGuid(), 1, 1, "done")));
        Assert.True(ReminderActionStore.Accepts(r, new(Guid.NewGuid(), 1, 1, "acknowledge")));
        Assert.False(ReminderActionStore.Accepts(r, new(Guid.NewGuid(), r.Revision, 4, "done")));
        // Between a return and its new delivery TriggeredAt is empty, and the answer still counts.
        typeof(Reminder).GetProperty(nameof(Reminder.TriggeredAt))!.SetValue(r, null);
        Assert.True(ReminderActionStore.Accepts(r, new(Guid.NewGuid(), 1, 3, "acknowledge")));
        r.Acknowledge(now);
        // A snooze on an already seen row needs the exact revision the person was looking at.
        Assert.False(ReminderActionStore.Accepts(r, new(Guid.NewGuid(), r.Revision - 1, 3, "snooze")));
        Assert.True(ReminderActionStore.Accepts(r, new(Guid.NewGuid(), r.Revision, 3, "snooze")));
    }

    [Fact]
    public async Task EditingTheTextAfterTheRingKeepsTheButtonsOfThePostedNotificationWorking()
    {
        using var f = new Fixture(); var r = await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        var posted = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        await f.Store.LockedAsync(r.Id, x => { x.Update("texto novo", null, f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        var edited = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.NotEqual(posted.Revision, edited.Revision); Assert.Equal("texto novo", edited.Text);
        Assert.True((await f.Actions.ApplyAsync(r.Id, Ask(posted, "snooze"), default)).Applied);
    }

    [Fact]
    public async Task ASecondViOrAStaleOneIsNotAppliedAndChangesNothing()
    {
        using var f = new Fixture(); var r = await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        var rang = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.True((await f.Actions.ApplyAsync(r.Id, Ask(rang, "acknowledge"), default)).Applied);
        var seen = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.False((await f.Actions.ApplyAsync(r.Id, Ask(rang, "acknowledge"), default)).Applied);
        Assert.Equal(seen.Revision, (await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id)).Revision);
    }

    [Fact]
    public async Task ChangingTheTimeOfARungTaskIsASnoozeThatWithdrawsTheOldCopy()
    {
        using var f = new Fixture(); var r = await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        var posted = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id); var later = f.Clock.GetUtcNow().AddHours(2);
        await f.Store.LockedAsync(r.Id, x => { x.Update(null, later, f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        var moved = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
        Assert.Equal(posted.Generation + 1, moved.Generation); Assert.Equal("scheduled", moved.Phase); Assert.Null(moved.TriggeredAt); Assert.Equal(later, moved.DueAtUtc);
    }

    [Fact]
    public async Task ARungTaskCanBeCancelledAndADoneOneCannot()
    {
        using var f = new Fixture(); var r = await f.Create(); f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        await f.Store.LockedAsync(r.Id, x => { x.Cancel(f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        Assert.Equal("cancelled", (await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id)).Phase);
        var other = await f.Create(); await f.Actions.ApplyAsync(other.Id, Ask(other, "done"), default);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Store.LockedAsync(other.Id, x => { x.Cancel(f.Clock.GetUtcNow()); return Task.FromResult(true); }, default));
    }

    [Fact]
    public async Task ATaskWithoutTimeNeverRingsNeedsNoDeviceAndCanBeMovedToATime()
    {
        using var f = new Fixture(withNode: false); var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "anota");
        var created = await new ReminderCreateTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { text = "Paga o boleto" }), context);
        Assert.True(created.Success, created.Content);
        var id = JsonDocument.Parse(created.Content).RootElement.GetProperty("reminderId").GetGuid();
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(created.Content).RootElement.GetProperty("dueAt").ValueKind);
        Assert.Equal("untimed", JsonDocument.Parse(created.Content).RootElement.GetProperty("phase").GetString());
        f.Clock.Advance(TimeSpan.FromDays(400));
        Assert.Null(await f.Store.ClaimAsync(f.Clock.GetUtcNow(), default));
        // With a time it still needs a device.
        var timed = await new ReminderCreateTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { text = "X", dueAt = f.Due }), context);
        Assert.False(timed.Success); Assert.Equal("notifications_unavailable", timed.ErrorCode);
        // Listing for a time window leaves untimed tasks out; the open list keeps them, last.
        Assert.Empty(await f.Store.ListAsync(f.Clock.GetUtcNow().AddDays(-1), f.Clock.GetUtcNow().AddYears(1), 20, "open", f.Clock.GetUtcNow(), default));
        Assert.Single(await f.Store.ListAsync(null, null, 20, "open", f.Clock.GetUtcNow(), default));
        var due = f.Clock.GetUtcNow().AddHours(2);
        await f.Store.LockedAsync(id, x => { x.Update(null, due, f.Clock.GetUtcNow()); return Task.FromResult(true); }, default);
        var moved = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal("scheduled", moved.Phase); Assert.Equal(due, moved.DueAtUtc);
    }

    [Fact]
    public async Task DoneOnAnUntimedTaskClosesItAndStampsTheMoment()
    {
        using var f = new Fixture(); var now = f.Clock.GetUtcNow();
        var task = Reminder.Untimed("Paga o boleto", "UTC", null, now); f.Db.Reminders.Add(task); await f.Db.SaveChangesAsync();
        Assert.True((await f.Actions.ApplyAsync(task.Id, Ask(task, "done"), default)).Applied);
        var row = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == task.Id);
        Assert.Equal("done", row.Phase); Assert.Equal(now, row.DueAtUtc);
    }

    [Fact]
    public async Task ReminderActionToolAnswersManyAtOnceAndOneFailureDoesNotUndoTheOthers()
    {
        using var f = new Fixture(); var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "pronto");
        await f.Create(); await f.Create(); await f.Create();
        Assert.True((await new ReminderListTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { }), context)).Success);
        var ids = await f.Db.Reminders.Select(r => r.Id).ToListAsync();
        var tool = new ReminderActionTool(f.Service, f.Actions);
        var unknown = Guid.NewGuid();
        var result = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { ids[0], unknown, ids[1] }, action = "done" }), context);
        Assert.True(result.Success, result.Content);
        var results = JsonDocument.Parse(result.Content).RootElement.GetProperty("results");
        Assert.Equal([true, false, true], results.EnumerateArray().Select(x => x.GetProperty("applied").GetBoolean()).ToArray());
        Assert.Equal("done", results[0].GetProperty("reminder").GetProperty("phase").GetString());
        Assert.NotEqual(JsonValueKind.Null, results[1].GetProperty("error").ValueKind);
        Assert.Equal("scheduled", (await f.Db.Reminders.AsNoTracking().SingleAsync(r => r.Id == ids[2])).Phase);
        // The other actions, with no revision or generation in the arguments.
        Assert.True((await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { ids[2] }, action = "snooze", minutes = 30 }), context)).Success);
        var snoozed = await f.Db.Reminders.AsNoTracking().SingleAsync(r => r.Id == ids[2]);
        Assert.Equal(2, snoozed.Generation); Assert.Equal(f.Clock.GetUtcNow().AddMinutes(30), snoozed.DueAtUtc);
        Assert.True((await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { ids[0] }, action = "reopen" }), context)).Success);
        Assert.Equal("scheduled", (await f.Db.Reminders.AsNoTracking().SingleAsync(r => r.Id == ids[0])).Phase); // its time has not come: it rings again
        Assert.True((await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { ids[0] }, action = "cancel" }), context)).Success);
        Assert.Equal("cancelled", (await f.Db.Reminders.AsNoTracking().SingleAsync(r => r.Id == ids[0])).Phase);
        // Invalid requests are refused as a whole.
        Assert.False((await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { ids[1] }, action = "done", minutes = 5 }), context)).Success);
        Assert.False((await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { ids[1], ids[1] }, action = "seen" }), context)).Success);
        Assert.False((await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = Array.Empty<Guid>(), action = "seen" }), context)).Success);
    }

    [Fact]
    public async Task ReminderListDefaultsToOpenAndCanAskForOnlyTheScheduled()
    {
        using var f = new Fixture(); var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "lista");
        var now = f.Clock.GetUtcNow();
        var task = Reminder.Untimed("Sem hora", "UTC", null, now); f.Db.Reminders.Add(task);
        var done = await f.Create(); var future = await f.Create(); await f.Db.SaveChangesAsync();
        await f.Actions.ApplyAsync(done.Id, Ask(done, "done"), default);
        async Task<string[]> Texts(object args) => JsonDocument.Parse((await new ReminderListTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(args), context)).Content)
            .RootElement.GetProperty("reminders").EnumerateArray().Select(x => x.GetProperty("phase").GetString()!).ToArray();
        Assert.Equal(["scheduled", "untimed"], await Texts(new { }));
        Assert.Equal(["scheduled"], await Texts(new { state = "scheduled" }));
        Assert.False((await new ReminderListTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { state = "all" }), context)).Success);
    }

    [Fact]
    public async Task TheListRouteShowsEverythingWithV2InTheAgreedOrderAndHidesUntimedRowsWithoutIt()
    {
        using var f = new Fixture(); var now = f.Clock.GetUtcNow();
        Reminder Make() { var r = new Reminder("x", now.AddHours(1), "UTC", null, now); f.Db.Reminders.Add(r); return r; }
        var scheduled = Make(); var history = Make(); history.Done(now);
        var untimed = Reminder.Untimed("s/h", "UTC", null, now); f.Db.Reminders.Add(untimed);
        var seen = Make(); seen.BeginTrigger(now); seen.Acknowledge(now);
        var rang = Make(); rang.BeginTrigger(now);
        await f.Db.SaveChangesAsync();
        var controller = new RemindersController(f.Db, f.Store, f.Actions, f.Clock, new ReminderSeriesStore(f.Db, f.Clock));
        async Task<JsonElement> Get(int v) => JsonSerializer.SerializeToElement(((OkObjectResult)await controller.List(default, v: v)).Value);
        var v2 = (await Get(2)).GetProperty("reminders").EnumerateArray().ToArray();
        Assert.Equal([rang.Id, seen.Id, untimed.Id, scheduled.Id, history.Id], v2.Select(x => x.GetProperty("reminderId").GetGuid()).ToArray());
        Assert.Equal(JsonValueKind.Null, v2[2].GetProperty("dueAt").ValueKind);
        var v1 = (await Get(1)).GetProperty("reminders").EnumerateArray().Select(x => x.GetProperty("reminderId").GetGuid()).ToArray();
        Assert.DoesNotContain(untimed.Id, v1); Assert.Equal(4, v1.Length);
    }

    [Fact]
    public async Task TheRouteCreatesATaskWithoutATimeAndRefusesReopenFromANotificationToken()
    {
        using var f = new Fixture(withNode: false);
        var controller = new RemindersController(f.Db, f.Store, f.Actions, f.Clock, new ReminderSeriesStore(f.Db, f.Clock));
        var ok = Assert.IsType<OkObjectResult>(await controller.Create(new("Paga o boleto", null), default));
        Assert.Equal("untimed", JsonSerializer.SerializeToElement(ok.Value).GetProperty("phase").GetString());
        Assert.IsType<ConflictObjectResult>(await controller.Create(new("X", f.Due), default));
        var scoped = new ScopedReminderActionsController(new AcceptAllTokens(), f.Actions, f.Db);
        Assert.IsType<BadRequestObjectResult>(await scoped.Action(Guid.NewGuid(), new("t", Guid.NewGuid(), 1, 1, "reopen"), default));
    }

    private sealed class AcceptAllTokens : IReminderActionTokens
    {
        public string Create(Reminder reminder, DateTimeOffset expiresAt, Guid recipientNodeId) => "t";
        public bool Validate(string token, Guid reminderId, int revision, int generation) => true;
        public bool TryValidateRecipient(string token, Guid reminderId, int revision, int generation, out Guid recipientNodeId) { recipientNodeId = Guid.NewGuid(); return true; }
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
        public ReminderTests.NativeDelivery Native { get; } = new();
        public Fixture(bool withNode = true)
        {
            var live = new ReminderTests.LiveConnections(); var background = new ReminderTests.BackgroundRoutes(); var native = Native;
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
        public async Task<Reminder> Create() { var r = new Reminder("teste", Clock.GetUtcNow().AddHours(1), "UTC", Conversation, Clock.GetUtcNow()); Db.Reminders.Add(r); await Db.SaveChangesAsync(); return r; }
        public void Dispose() { Db.Dispose(); Metrics.Dispose(); }
    }
}

// The new columns and the list ordering must also translate to real SQL; the in-memory provider would accept almost anything.
public sealed class ReminderTaskPostgresTests
{
    private static AegisDbContext CreateDb(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("AEGIS_REMINDER_TEST_DATABASE") + ";Search Path=" + schema,
            options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    [ReminderPostgresTests.PostgresFact]
    public async Task MigratedSchemaClaimsNothingForUntimedAndDoneRowsAndOrdersTheV2List()
    {
        var schema = "tasks_" + Guid.NewGuid().ToString("N"); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        await using var db = CreateDb(schema);
        try
        {
            await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\""); await db.Database.MigrateAsync();
            Reminder Make() { var r = new Reminder("x", now.AddHours(1), "UTC", null, now); db.Reminders.Add(r); return r; }
            var scheduled = Make(); var history = Make(); history.Done(now);
            var untimed = Reminder.Untimed("s/h", "UTC", null, now); db.Reminders.Add(untimed);
            var seen = Make(); seen.BeginTrigger(now); seen.Acknowledge(now);
            var rang = Make(); rang.BeginTrigger(now);
            await db.SaveChangesAsync();
            var store = new ReminderStore(db);
            var controller = new RemindersController(db, store, new(new ReminderActionStore(db, store, clock)), clock, new ReminderSeriesStore(db, clock));
            var list = JsonSerializer.SerializeToElement(((OkObjectResult)await controller.List(default, v: 2)).Value).GetProperty("reminders").EnumerateArray();
            Assert.Equal([rang.Id, seen.Id, untimed.Id, scheduled.Id, history.Id], list.Select(x => x.GetProperty("reminderId").GetGuid()).ToArray());
            Assert.Equal(4, JsonSerializer.SerializeToElement(((OkObjectResult)await controller.List(default, v: 1)).Value).GetProperty("reminders").GetArrayLength());
            Assert.Equal(4, (await store.ListAsync(null, null, 20, "open", now, default)).Count);
            clock.Advance(TimeSpan.FromDays(400)); // far later: only rows that are still waiting for their turn may be claimed
            var claimed = new List<Guid>();
            while (await store.ClaimAsync(clock.GetUtcNow(), default) is { } next) claimed.Add(next.Id);
            Assert.DoesNotContain(untimed.Id, claimed); Assert.DoesNotContain(history.Id, claimed); Assert.DoesNotContain(seen.Id, claimed);
            Assert.Equal(new[] { scheduled.Id, rang.Id }.Order(), claimed.Order());
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS \"" + schema + "\" CASCADE"); }
    }
}
