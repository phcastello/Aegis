// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Nodes;
using Aegis.Application.Observability;
using Aegis.Application.Places;
using Aegis.Application.Reminders;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Places;
using Aegis.Infrastructure.Reminders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0 delivery 6: place plus time. Coordinates are synthetic: the place is a 500 m circle at (0, 0).
public sealed class ReminderPlaceWaitTests
{
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = DateTimeOffset.Parse("2027-01-04T12:00:00Z"); public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Signals : INodeDomainSignals
    {
        public List<(string Capability, object Input)> Sent { get; } = [];
        public Task<string> SendAsync(Guid nodeId, string capability, object input, CancellationToken ct = default) { Sent.Add((capability, input)); return Task.FromResult("accepted"); }
    }
    private readonly Clock clock = new();
    private readonly Signals signals = new();
    private readonly AegisDbContext db = new(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private PlaceService Service => new(db, clock, Options.Create(new LocationContextOptions()), signals);
    private ReminderPlaceWaits Waits => new(db, new ReminderStore(db), clock, signals);
    private ReminderActionService Actions => new(new ReminderActionStore(db, new ReminderStore(db), clock, Service));
    private AegisNode phone = null!; private PlaceView home = null!;
    private async Task Setup(int geofenceVersion = 2)
    {
        phone = new AegisNode(Guid.NewGuid(), "Telefone de teste", NodePlatform.Android, "0.11.0", 1, clock.Now);
        db.Nodes.Add(phone); db.NodeCapabilities.Add(new(phone.Id, "geofence.monitor", geofenceVersion)); await db.SaveChangesAsync();
        await Service.ConfigureAsync(new(phone.Id, phone.Id, "dynamic"));
        home = await Service.SaveAsync(null, new("Casa", "property", null, [new(Guid.NewGuid(), 0, 0, 500)], []));
    }
    private Task Position(bool inside, int ageMinutes = 0) => Service.ObserveAsync(phone.Id, new(0, inside ? 0 : 1, 15, clock.Now.AddMinutes(-ageMinutes), "fused"));
    private Task<GeographicRuleView> Save(string transition = "enter", bool repeat = false, int delay = 0, DateTimeOffset? notBefore = null, bool urgent = false, string[]? items = null) =>
        Service.SaveRuleAsync(null, new("Tirar a roupa da máquina", [home.Id], phone.Id, transition, repeat, DelayMinutes: delay, NotBefore: notBefore, Urgent: urgent, Items: items));
    private async Task Cross(GeographicRuleView rule, long sequence, DateTimeOffset at, string transition = "enter") =>
        await Service.EventAsync(phone.Id, new(Guid.NewGuid(), Guid.NewGuid(), rule.Id, rule.Revision, transition, at, sequence));
    private Task<Reminder> Line() => db.Reminders.AsNoTracking().SingleAsync();
    private Task<GeographicReminderRule> Rule() => db.Set<GeographicReminderRule>().AsNoTracking().SingleAsync();

    [Fact] public async Task StayingForTheDelayRingsAndLeavingBeforeDoesNot()
    {
        await Setup(); var rule = await Save(delay: 15); clock.Now += TimeSpan.FromSeconds(5);
        var arrived = clock.Now; await Cross(rule, 1, arrived);
        var line = await Line();
        Assert.Equal("waiting", line.Phase); Assert.Equal(arrived.AddMinutes(15), line.WakeAt); Assert.Equal(Reminder.NoDue, line.DueAtUtc); Assert.Equal("chegar em Casa", line.WaitLabel);
        clock.Now = arrived.AddMinutes(14); await Position(true); await Waits.StepAsync(default);
        Assert.Equal("waiting", (await Line()).Phase);
        // He left: at minute 15 the phone says outside, so nothing rings and the count is off until he is back.
        clock.Now = arrived.AddMinutes(15); await Position(false); await Waits.StepAsync(default);
        line = await Line(); Assert.Equal("waiting", line.Phase); Assert.Null(line.WakeAt);
        var back = clock.Now.AddMinutes(5); clock.Now = back; await Cross(rule, 2, back);
        Assert.Equal(back.AddMinutes(15), (await Line()).WakeAt);
        clock.Now = back.AddMinutes(15); await Position(true); await Waits.StepAsync(default);
        line = await Line(); Assert.Equal("scheduled", line.Phase); Assert.Equal(clock.Now, line.DueAtUtc); Assert.Null(line.WaitRuleId); Assert.True(line.CanClaim(clock.Now));
    }
    [Fact] public async Task ArrivingAgainBeforeTheBellRestartsTheCount()
    {
        await Setup(); var rule = await Save(repeat: true, delay: 15); clock.Now += TimeSpan.FromSeconds(5);
        var first = clock.Now; await Cross(rule, 1, first);
        clock.Now = first.AddMinutes(10); await Cross(rule, 2, clock.Now);
        var line = await Line(); Assert.Equal(clock.Now.AddMinutes(15), line.WakeAt); Assert.Single(db.Reminders);
    }
    [Fact] public async Task NotBeforeHoldsTheBellUntilTheHour()
    {
        await Setup(); var hour = clock.Now.AddMinutes(30); var rule = await Save(notBefore: hour); clock.Now += TimeSpan.FromMinutes(1);
        await Cross(rule, 1, clock.Now); Assert.Equal(hour, (await Line()).WakeAt);
        clock.Now = hour; await Position(true); await Waits.StepAsync(default);
        Assert.Equal("scheduled", (await Line()).Phase);
    }
    [Fact] public async Task LeftAnHourAgoRingsWhenThePhoneIsStillAway()
    {
        await Setup(); var rule = await Save("exit", delay: 60); clock.Now += TimeSpan.FromSeconds(5);
        var left = clock.Now; clock.Now = left.AddMinutes(61); await Position(false);
        await Cross(rule, 1, left, "exit"); // reported late: it still counts
        Assert.Equal(left.AddMinutes(60), (await Line()).WakeAt);
        await Waits.StepAsync(default);
        Assert.Equal("scheduled", (await Line()).Phase);
    }
    [Fact] public async Task BeingBackInsideWhenAnExitDelayEndsHoldsTheNotice()
    {
        await Setup(); var rule = await Save("exit", delay: 30); clock.Now += TimeSpan.FromSeconds(5);
        var left = clock.Now; await Cross(rule, 1, left, "exit");
        clock.Now = left.AddMinutes(30); await Position(true); await Waits.StepAsync(default);
        var line = await Line(); Assert.Equal("waiting", line.Phase); Assert.Null(line.WakeAt);
    }
    [Fact] public async Task WithoutAPositionItDoesNotRingAsksAgainAndGivesUpAfterThirtyTries()
    {
        await Setup(); var rule = await Save(delay: 1); clock.Now += TimeSpan.FromSeconds(5);
        await Cross(rule, 1, clock.Now); clock.Now += TimeSpan.FromMinutes(1); await Position(true, ageMinutes: 20);
        await Waits.StepAsync(default);
        var line = await Line(); Assert.Equal("waiting", line.Phase); Assert.Equal(1, line.WakeChecks); Assert.Equal(clock.Now.AddMinutes(1), line.WakeAt);
        Assert.Contains(signals.Sent, s => s.Capability == "location.current");
        for (var i = 0; i < 29; i++) { clock.Now += TimeSpan.FromMinutes(1); await Waits.StepAsync(default); }
        line = await Line(); Assert.Equal("waiting", line.Phase); Assert.Null(line.WakeAt);
        clock.Now += TimeSpan.FromMinutes(5); await Waits.StepAsync(default); Assert.Equal("waiting", (await Line()).Phase);
    }
    [Fact] public async Task UrgentAndItemsRulesRingAtOnceWithTheirItemsAndInsistence()
    {
        await Setup(); var rule = await Save(urgent: true, items: ["sachê", "roupas"]); clock.Now += TimeSpan.FromSeconds(5);
        await Cross(rule, 1, clock.Now);
        var line = await Line(); Assert.Equal("scheduled", line.Phase); Assert.True(line.Urgent); Assert.Equal(["sachê", "roupas"], line.Items.Select(i => i.Text)); Assert.True(line.CanClaim(clock.Now));
    }
    [Fact] public async Task AnOldQuietEventStillArmsButNeverRingsWithoutTheCheck()
    {
        await Setup(); var rule = await Save(urgent: true); clock.Now += TimeSpan.FromSeconds(5);
        var at = clock.Now; clock.Now = at.AddMinutes(20); await Cross(rule, 1, at);
        var line = await Line(); Assert.Equal("waiting", line.Phase); Assert.Equal(at, line.WakeAt);
    }
    [Fact] public async Task RepeatedAndOutOfOrderEventsChangeNothing()
    {
        await Setup(); var rule = await Save(repeat: true, delay: 15); clock.Now += TimeSpan.FromSeconds(5);
        var request = new GeographicEventWrite(Guid.NewGuid(), Guid.NewGuid(), rule.Id, rule.Revision, "enter", clock.Now, 2);
        await Service.EventAsync(phone.Id, request); await Service.EventAsync(phone.Id, request);
        var wake = (await Line()).WakeAt;
        await Service.EventAsync(phone.Id, request with { EventId = Guid.NewGuid(), OccurrenceId = Guid.NewGuid(), Sequence = 1, OccurredAt = clock.Now.AddMinutes(-1) });
        Assert.Single(db.Reminders); Assert.Equal(wake, (await Line()).WakeAt);
    }
    [Fact] public async Task DoneDuringTheWaitEndsTheOneTimeRuleButARepeatingRuleStays()
    {
        await Setup(); var once = await Save(delay: 15); var every = await Save(repeat: true, delay: 15); clock.Now += TimeSpan.FromSeconds(5);
        await Cross(once, 1, clock.Now); await Cross(every, 1, clock.Now);
        foreach (var id in await db.Reminders.Select(r => r.Id).ToListAsync()) await new ReminderStore(db).LockedAsync(id, r => { r.Done(clock.Now); return Task.FromResult(true); }, default);
        clock.Now += TimeSpan.FromMinutes(2); await Waits.StepAsync(default);
        var rules = await db.Set<GeographicReminderRule>().AsNoTracking().ToDictionaryAsync(r => r.Id);
        Assert.Equal("completed", rules[once.Id].Status); Assert.Equal("active", rules[every.Id].Status);
        Assert.Contains(signals.Sent, s => s.Capability == "geofence.monitor");
    }
    [Fact] public async Task AOneTimeRuleDoesNotMakeASecondTaskAfterTheFirstRang()
    {
        await Setup(); var rule = await Save(urgent: true); clock.Now += TimeSpan.FromSeconds(5);
        await Cross(rule, 1, clock.Now); clock.Now += TimeSpan.FromSeconds(10); await Cross(rule, 2, clock.Now);
        Assert.Single(db.Reminders);
    }
    [Fact] public async Task CancellingTheRuleTurnsTheWaitingTaskIntoAPlainOne()
    {
        await Setup(); var rule = await Save(repeat: true, delay: 15); clock.Now += TimeSpan.FromSeconds(5);
        await Cross(rule, 1, clock.Now); await Service.ActOnRuleAsync(rule.Id, (await Rule()).Revision, "cancel");
        await Waits.StepAsync(default);
        var line = await Line(); Assert.Equal("untimed", line.Phase); Assert.Null(line.WaitRuleId);
    }
    [Fact] public async Task AnOlderPhoneCannotTakeQuietRulesButKeepsThePlainOne()
    {
        await Setup(geofenceVersion: 1);
        var refused = await Assert.ThrowsAsync<NodeException>(() => Save(delay: 15));
        Assert.Equal("geofence_update_required", refused.Code); Assert.Empty(db.Set<GeographicReminderRule>());
        var plain = await Save(); Assert.False(plain.Quiet);
        clock.Now += TimeSpan.FromSeconds(5); await Cross(plain, 1, clock.Now);
        Assert.Equal("rang", (await Line()).Phase); Assert.Null((await Line()).WaitRuleId);
    }
    [Fact] public async Task TheManifestTellsThePhoneToKeepWatchingAQuietRule()
    {
        await Setup(); var quiet = await Save(delay: 15); var plain = await Save();
        var json = JsonSerializer.SerializeToElement(await Service.ManifestAsync(phone.Id), new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("rules");
        var byId = json.EnumerateArray().ToDictionary(r => r.GetProperty("id").GetGuid());
        Assert.True(byId[quiet.Id].GetProperty("quiet").GetBoolean()); Assert.True(byId[quiet.Id].GetProperty("repeat").GetBoolean());
        Assert.False(byId[plain.Id].GetProperty("quiet").GetBoolean()); Assert.False(byId[plain.Id].GetProperty("repeat").GetBoolean());
    }
    [Fact] public async Task TheRuleRefusesAFloorForARepeatingRuleAndADelayOverADay()
    {
        await Setup();
        await Assert.ThrowsAsync<NodeException>(() => Save(repeat: true, notBefore: clock.Now.AddHours(1)));
        await Assert.ThrowsAsync<NodeException>(() => Save(delay: 1441));
        await Assert.ThrowsAsync<NodeException>(() => Save(notBefore: clock.Now.AddHours(-1)));
    }
    private async Task<Reminder> Untimed()
    {
        var reminder = new Reminder("Regar as plantas", clock.Now.AddHours(1), "UTC", null, clock.Now); db.Reminders.Add(reminder); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); return reminder;
    }
    [Fact] public async Task SnoozingToAPlaceMakesAHiddenOneTimeRuleAndTheNextArrivalRings()
    {
        await Setup(); var reminder = await Untimed();
        var result = await Actions.ApplyAsync(reminder.Id, new(Guid.NewGuid(), 1, 1, "snooze", Place: "casa"), default);
        Assert.True(result.Applied);
        var line = await Line(); Assert.Equal("waiting", line.Phase); Assert.Equal("chegar em Casa", line.WaitLabel); Assert.Equal(2, line.Generation);
        var rule = await Rule(); Assert.Equal(reminder.Id, rule.ReminderId); Assert.False(rule.Repeat); Assert.Equal("enter", rule.Transition); Assert.Null(rule.EndsAt);
        Assert.Empty(await Service.RulesAsync());
        clock.Now += TimeSpan.FromSeconds(5);
        await Service.EventAsync(phone.Id, new(Guid.NewGuid(), Guid.NewGuid(), rule.Id, rule.Revision, "enter", clock.Now, 1));
        line = await Line(); Assert.Equal("scheduled", line.Phase); Assert.Equal(2, line.Generation);
        clock.Now += TimeSpan.FromMinutes(2); await Waits.StepAsync(default);
        Assert.Equal("completed", (await Rule()).Status);
    }
    [Fact] public async Task CancellingASeriesWhileAnOccurrenceWaitsForAPlaceReleasesTheRuleOnThePhone()
    {
        await Setup();
        var series = new ReminderSeries("Regar as plantas", "UTC", new ReminderRecurrenceRule { StartDate = "2027-01-05" }, null, clock.Now);
        var occurrence = Reminder.ForSeries(series, series.Next(clock.Now)!, clock.Now);
        db.Set<ReminderSeries>().Add(series); db.Reminders.Add(occurrence); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.True((await Actions.ApplyAsync(occurrence.Id, new(Guid.NewGuid(), occurrence.Revision, occurrence.Generation, "snooze", Place: "casa"), default)).Applied);
        await new ReminderStore(db).LockedAsync(occurrence.Id, r => { r.CancelFutureForSeries(clock.Now); return Task.FromResult(true); }, default);
        clock.Now += TimeSpan.FromMinutes(2); signals.Sent.Clear(); await Waits.StepAsync(default);
        Assert.Equal("completed", (await Rule()).Status); Assert.Contains(signals.Sent, s => s.Capability == "geofence.monitor");
    }
    [Fact] public async Task SnoozingToAPlaceOutsideTheCycleCreatesNoRuleAndChangesNothing()
    {
        await Setup(); var reminder = await Untimed();
        var result = await Actions.ApplyAsync(reminder.Id, new(Guid.NewGuid(), 1, 9, "snooze", Place: "Casa"), default);
        Assert.False(result.Applied);
        Assert.Equal("scheduled", (await Line()).Phase); Assert.Empty(db.Set<GeographicReminderRule>());
    }
    [Fact] public async Task SnoozingToAPlaceOnAnOlderPhoneFailsWithTheUpdateMessageAndCreatesNothing()
    {
        await Setup(geofenceVersion: 1); var reminder = await Untimed();
        var error = await Assert.ThrowsAsync<ArgumentException>(() => Actions.ApplyAsync(reminder.Id, new(Guid.NewGuid(), 1, 1, "snooze", Place: "Casa"), default));
        Assert.Contains("Atualize a Aegis no celular", error.Message); Assert.Empty(db.Set<GeographicReminderRule>()); Assert.Equal("scheduled", (await Line()).Phase);
    }
    [Fact] public async Task TheToolAcceptsExactlyOneOfMinutesUntilAndPlaceAndPlaceIsNotAnActionOfItsOwn()
    {
        await Setup(); var reminder = await Untimed();
        var store = new ReminderStore(db); var tool = new ReminderActionTool(new ReminderService(store, clock, new AegisMetrics()), Actions);
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "pronto");
        var both = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { reminder.Id }, action = "snooze", minutes = 10, place = "Casa" }), context);
        Assert.False(both.Success);
        var onDone = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { reminder.Id }, action = "done", place = "Casa" }), context);
        Assert.False(onDone.Success); Assert.Empty(db.Set<GeographicReminderRule>());
    }
    [Fact] public async Task EditingTheTextOfAWaitingTaskKeepsTheWait()
    {
        await Setup(); var rule = await Save(repeat: true, delay: 15); clock.Now += TimeSpan.FromSeconds(5); await Cross(rule, 1, clock.Now);
        var id = (await Line()).Id;
        await new ReminderStore(db).LockedAsync(id, r => { r.Update("Tirar a roupa e pendurar", null, clock.Now); return Task.FromResult(true); }, default);
        var line = await Line(); Assert.Equal("waiting", line.Phase); Assert.NotNull(line.WakeAt);
    }
    [Fact] public async Task AnOldScreenEditingTheTextKeepsTheWaitTheHourTheItemsAndTheInsistence()
    {
        await Setup(); var hour = clock.Now.AddHours(3); var rule = await Save(delay: 20, notBefore: hour, urgent: true, items: ["sachê"]);
        // v0.10.0 and .52 send none of the new fields.
        var saved = await Service.SaveRuleAsync(rule.Id, new("Tirar a roupa e pendurar", [home.Id], phone.Id, "enter", false, ExpectedRevision: rule.Revision));
        Assert.Equal(20, saved.DelayMinutes); Assert.Equal(hour, saved.NotBefore); Assert.True(saved.Urgent); Assert.Equal(["sachê"], saved.Items); Assert.True(saved.Quiet);
        // The new screen sends the delay (even zero), so it can clear the wait.
        var cleared = await Service.SaveRuleAsync(rule.Id, new("Tirar a roupa", [home.Id], phone.Id, "enter", false, ExpectedRevision: saved.Revision, DelayMinutes: 0));
        Assert.Equal(0, cleared.DelayMinutes); Assert.Null(cleared.NotBefore); Assert.False(cleared.Quiet);
    }
}
