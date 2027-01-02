// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Reminders;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Reminders;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0 delivery 3: snooze to a chosen moment ("hoje à noite", "amanhã", a picked time) and changing many at once.
public sealed partial class ReminderTaskTests
{
    private static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);
    private static JsonElement[] Results(AegisToolResult result) => JsonDocument.Parse(result.Content).RootElement.GetProperty("results").EnumerateArray().ToArray();

    [Fact]
    public async Task SnoozeUntilMovesARungAndASeenTaskToThatMomentAndStartsANewCycle()
    {
        using var f = new Fixture(); var now = f.Clock.GetUtcNow();
        var rang = await f.Create(); rang.BeginTrigger(now);
        var seen = await f.Create(); seen.BeginTrigger(now); seen.Acknowledge(now);
        await f.Db.SaveChangesAsync();
        var until = now.AddHours(5);
        foreach (var r in new[] { rang, seen })
        {
            var result = await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), r.Revision, r.Generation, "snooze", 10, until), default);
            Assert.True(result.Applied);
            var row = await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
            Assert.Equal(until, row.DueAtUtc); Assert.Equal(2, row.Generation); Assert.Equal("scheduled", row.Phase); Assert.Null(row.SeenAt);
        }
    }

    [Fact]
    public async Task UntilIsAnAbsoluteMomentThatIgnoresSnoozeMinutesAndCannotBeUsedWithOtherActions()
    {
        using var f = new Fixture(); var now = f.Clock.GetUtcNow(); var r = await f.Create(); r.BeginTrigger(now); await f.Db.SaveChangesAsync();
        await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), r.Revision, r.Generation, "snooze", 1440, now.AddHours(2)), default);
        Assert.Equal(now.AddHours(2), (await f.Db.Reminders.AsNoTracking().SingleAsync()).DueAtUtc);
        var row = await f.Db.Reminders.AsNoTracking().SingleAsync();
        Assert.Throws<ArgumentException>(() => f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), row.Revision, row.Generation, "done", 10, now.AddHours(2)), default).GetAwaiter().GetResult());
        Assert.Throws<ArgumentException>(() => f.Actions.ApplyCurrentAsync(r.Id, "done", 10, default, now.AddHours(2)).GetAwaiter().GetResult());
    }

    [Fact]
    public async Task UntilMustBeInTheFutureAndAtMost366DaysAway()
    {
        using var f = new Fixture(); var now = f.Clock.GetUtcNow(); var r = await f.Create(); r.BeginTrigger(now); await f.Db.SaveChangesAsync();
        async Task<bool> Try(DateTimeOffset until)
        {
            try { return (await f.Actions.ApplyCurrentAsync(r.Id, "snooze", 10, default, until)).Applied; }
            catch (ArgumentException) { return false; }
        }
        Assert.False(await Try(now)); Assert.False(await Try(now.AddMinutes(-5))); Assert.False(await Try(now.AddDays(366).AddSeconds(1)));
        Assert.Equal(1, (await f.Db.Reminders.AsNoTracking().SingleAsync()).Generation);
        Assert.True(await Try(now.AddSeconds(1)));
        Assert.True(await Try(now.AddDays(366)));
    }

    [Fact]
    public async Task RetryingAnAppliedSnoozeAfterItsMomentPassedReplaysTheReceipt()
    {
        using var f = new Fixture(); var now = f.Clock.GetUtcNow(); var r = await f.Create(); r.BeginTrigger(now); await f.Db.SaveChangesAsync();
        var ask = new ReminderActionRequest(Guid.NewGuid(), r.Revision, r.Generation, "snooze", 10, now.AddMinutes(5));
        Assert.True((await f.Actions.ApplyAsync(r.Id, ask, default)).Applied);
        f.Clock.Advance(TimeSpan.FromMinutes(6));
        var again = await f.Actions.ApplyAsync(r.Id, ask, default);
        Assert.True(again.Replayed); Assert.True(again.Applied);
    }

    [Fact]
    public async Task TheToolTakesExactlyOneOfMinutesAndUntilAndManyIdsAtOnce()
    {
        using var f = new Fixture(); var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "adia");
        for (var i = 0; i < 20; i++) await f.Create();
        Assert.True((await new ReminderListTool(f.Service).ExecuteAsync(Args(new { }), context)).Success);
        var ids = await f.Db.Reminders.Select(r => r.Id).ToListAsync();
        var tool = new ReminderActionTool(f.Service, f.Actions); var until = f.Clock.GetUtcNow().AddHours(8).ToString("yyyy-MM-ddTHH:mm:ssK");
        Assert.False((await tool.ExecuteAsync(Args(new { reminderIds = ids.Take(1), action = "snooze" }), context)).Success);
        Assert.False((await tool.ExecuteAsync(Args(new { reminderIds = ids.Take(1), action = "snooze", minutes = 10, until }), context)).Success);
        Assert.False((await tool.ExecuteAsync(Args(new { reminderIds = ids.Take(1), action = "seen", until }), context)).Success);
        Assert.False((await tool.ExecuteAsync(Args(new { reminderIds = ids.Take(1), action = "snooze", until = "amanhã" }), context)).Success);
        Assert.Equal(1, (await f.Db.Reminders.AsNoTracking().SingleAsync(r => r.Id == ids[0])).Generation);
        // 20 selected, one of them unknown: 19 change and the failure is said.
        var batch = ids.Take(19).Append(Guid.NewGuid()).ToArray();
        var result = await tool.ExecuteAsync(Args(new { reminderIds = batch, action = "snooze", until }), context);
        Assert.True(result.Success, result.Content);
        var results = Results(result);
        Assert.Equal(19, results.Count(x => x.GetProperty("applied").GetBoolean()));
        Assert.NotEqual(JsonValueKind.Null, results[19].GetProperty("error").ValueKind);
        Assert.All(await f.Db.Reminders.AsNoTracking().Where(r => ids.Take(19).Contains(r.Id)).ToListAsync(), r => Assert.Equal(f.Clock.GetUtcNow().AddHours(8), r.DueAtUtc));
    }

    [Fact]
    public async Task TheRouteBodyCarriesUntilAndTheNotificationRouteDoesNot()
    {
        var body = JsonSerializer.Deserialize<ReminderActionRequest>("""{"actionId":"00000000-0000-0000-0000-000000000001","expectedRevision":1,"generation":1,"action":"snooze","until":"2027-01-02T20:00:00-03:00"}""", new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(DateTimeOffset.Parse("2027-01-02T23:00:00Z"), body.Until);
        Assert.Null(typeof(Aegis.Api.Controllers.ScopedReminderActionsController.InteractionRequest).GetProperty("Until"));
    }

    [Fact]
    public async Task SeriesToolChangesManySeriesWithoutARevisionAndOneBadIdDoesNotUndoTheOthers()
    {
        using var f = new Fixture(); var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "pausa");
        var service = new ReminderSeriesService(new ReminderSeriesStore(f.Db, f.Clock), f.Store, f.Clock);
        var rule = new ReminderRecurrenceRule { Frequency = "daily", Interval = 1, LocalTime = "16:00", StartDate = "2026-09-27" };
        var one = await service.CreateAsync(f.Conversation, "Um", "UTC", rule, "allEligible", default); var two = await service.CreateAsync(f.Conversation, "Dois", "UTC", rule, "allEligible", default);
        var tool = new ReminderSeriesChangeTool(service); var stranger = Guid.NewGuid();
        var result = await tool.ExecuteAsync(Args(new { seriesIds = new[] { one.Id, stranger, two.Id }, operation = "pause" }), context);
        Assert.True(result.Success, result.Content);
        Assert.Equal([true, false, true], Results(result).Select(x => x.GetProperty("applied").GetBoolean()).ToArray());
        Assert.All(await f.Db.Set<ReminderSeries>().AsNoTracking().ToListAsync(), s => Assert.Equal("paused", s.Status));
        Assert.False((await tool.ExecuteAsync(Args(new { seriesIds = new[] { one.Id, two.Id }, operation = "update", text = "X" }), context)).Success);
        Assert.False((await tool.ExecuteAsync(Args(new { seriesIds = new[] { one.Id }, expectedRevision = 1, operation = "resume" }), context)).Success);
        Assert.False((await tool.ExecuteAsync(Args(new { seriesIds = new[] { one.Id, one.Id }, operation = "resume" }), context)).Success);
        Assert.True((await tool.ExecuteAsync(Args(new { seriesIds = new[] { one.Id }, operation = "update", text = "Um mudado" }), context)).Success);
        Assert.Equal("Um mudado", (await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync(s => s.Id == one.Id)).Text);
        // The wire still needs the revision it saw: zero is not a way around the conflict check.
        await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAsync(null, two.Id, 0, "resume", null, null, null, default));
    }
}
