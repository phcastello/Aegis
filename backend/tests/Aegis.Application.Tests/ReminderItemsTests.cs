// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Reminders;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Reminders;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0 delivery 4: one task with several items, ticked one by one.
public sealed partial class ReminderTaskTests
{
    private static readonly string[] Chores = ["Dar sachê pras gatas", "estender as roupas", "dar uma geral"];
    private async Task<Reminder> WithChores(Fixture f)
    {
        var r = await f.Service.CreateAsync(f.Conversation, "Tarefas de casa", f.Clock.GetUtcNow().AddHours(1).ToString("yyyy-MM-ddTHH:mm:ssK"), default, items: Chores);
        return await f.Db.Reminders.AsNoTracking().SingleAsync(x => x.Id == r.Id);
    }

    [Fact]
    public async Task ItemsAreLimitedTo20OfUpTo80CharactersAndTheWholeAnnouncementTo600()
    {
        using var f = new Fixture();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.CreateAsync(f.Conversation, "Lista", f.Due, default, items: Enumerable.Range(1, 21).Select(i => "item " + i).ToArray()));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.CreateAsync(f.Conversation, "Lista", f.Due, default, items: [new string('a', 81)]));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.CreateAsync(f.Conversation, "Lista", f.Due, default, items: [" "]));
        // 20 items of 80 characters plus the title would be far past 600 characters.
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.CreateAsync(f.Conversation, "Lista", f.Due, default, items: Enumerable.Range(1, 20).Select(_ => new string('a', 80)).ToArray()));
        Assert.Empty(f.Db.Reminders);
        var ok = await f.Service.CreateAsync(f.Conversation, "Lista", f.Due, default, items: Enumerable.Range(1, 20).Select(i => "item " + i).ToArray());
        Assert.Equal(20, ok.Items.Count);
    }

    [Fact]
    public void TheAnnouncementCitesOnlyWhatIsMissing()
    {
        var now = new DateTimeOffset(2026, 9, 27, 12, 0, 0, TimeSpan.Zero);
        var r = new Reminder("Tarefas de casa", now.AddHours(1), "UTC", null, now);
        Assert.Equal("Tarefas de casa", r.Announcement());
        r.SetItems(["dar sachê"]);
        Assert.Equal("Tarefas de casa: dar sachê", r.Announcement());
        r.SetItems(["dar sachê", "estender as roupas"]);
        Assert.Equal("Tarefas de casa: dar sachê e estender as roupas", r.Announcement());
        r.SetItems(Chores);
        Assert.Equal("Tarefas de casa: Dar sachê pras gatas, estender as roupas e dar uma geral", r.Announcement());
        r.Tick([1], true, now);
        Assert.Equal("Tarefas de casa: estender as roupas e dar uma geral", r.Announcement());
        r.Tick([3], true, now);
        Assert.Equal("Tarefas de casa: estender as roupas", r.Announcement());
    }

    [Fact]
    public async Task TheNotificationAndThePackageCarryTheAnnouncementAndNothingElseChanges()
    {
        using var f = new Fixture(); var r = await WithChores(f);
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        Assert.Equal("Tarefas de casa: Dar sachê pras gatas, estender as roupas e dar uma geral", f.Native.Commands.Single().Command.Input.Body);
        Assert.Equal("Aegis", f.Native.Commands.Single().Command.Input.Title);
    }

    [Fact]
    public async Task TickingTheLastItemClosesTheTaskAndUndoBringsTheMarksBack()
    {
        using var f = new Fixture(); var r = await WithChores(f);
        async Task<bool> Act(string action, params int[] items)
        {
            var row = await f.Db.Reminders.AsNoTracking().SingleAsync();
            return (await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), row.Revision, row.Generation, action, 10, null, items.Length == 0 ? null : items), default)).Applied;
        }
        Assert.True(await Act("tick", 1, 2)); Assert.Null((await f.Db.Reminders.AsNoTracking().SingleAsync()).DoneAt);
        Assert.True(await Act("untick", 2)); Assert.True(await Act("tick", 2)); Assert.True(await Act("tick", 3));
        var done = await f.Db.Reminders.AsNoTracking().SingleAsync();
        Assert.NotNull(done.DoneAt); Assert.Equal("done", done.Phase);
        Assert.All(done.ItemsShown, i => Assert.True(i.Done));
        Assert.False(await Act("tick", 1)); // a closed task has nothing to tick
        Assert.True(await Act("reopen"));
        var back = await f.Db.Reminders.AsNoTracking().SingleAsync();
        Assert.Equal("scheduled", back.Phase); Assert.All(back.Items, i => Assert.True(i.Done)); // its time has not come: it rings again. The marks were all set when it closed
    }

    [Fact]
    public async Task DoneFromTheNotificationClosesTheWholeListWithoutRewritingItAndUndoKeepsTheOldMarks()
    {
        using var f = new Fixture(); var r = await WithChores(f); var row = await f.Db.Reminders.SingleAsync(); row.Tick([1], true, f.Clock.GetUtcNow()); await f.Db.SaveChangesAsync();
        row = await f.Db.Reminders.AsNoTracking().SingleAsync();
        Assert.True((await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), row.Revision, row.Generation, "done"), default)).Applied);
        var done = await f.Db.Reminders.AsNoTracking().SingleAsync();
        Assert.All(done.ItemsShown, i => Assert.True(i.Done)); Assert.Equal([true, false, false], done.Items.Select(i => i.Done));
        Assert.True((await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), done.Revision, done.Generation, "reopen"), default)).Applied);
        Assert.Equal([true, false, false], (await f.Db.Reminders.AsNoTracking().SingleAsync()).ItemsShown.Select(i => i.Done));
    }

    [Fact]
    public async Task TickNeedsTheCurrentRevisionAndValidItemNumbers()
    {
        using var f = new Fixture(); var r = await WithChores(f);
        var stale = await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), r.Revision + 1, r.Generation, "tick", 10, null, [1]), default);
        Assert.False(stale.Applied); Assert.True(stale.Conflict);
        Assert.All((await f.Db.Reminders.AsNoTracking().SingleAsync()).Items, i => Assert.False(i.Done));
        Assert.Throws<ArgumentException>(() => f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), r.Revision, r.Generation, "tick"), default).GetAwaiter().GetResult());
        Assert.Throws<ArgumentException>(() => f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), r.Revision, r.Generation, "done", 10, null, [1]), default).GetAwaiter().GetResult());
        Assert.Throws<ArgumentException>(() => f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), r.Revision, r.Generation, "tick", 10, null, [4]), default).GetAwaiter().GetResult());
        Assert.Throws<ArgumentException>(() => f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), r.Revision, r.Generation, "tick", 10, null, [0]), default).GetAwaiter().GetResult());
    }

    [Fact]
    public void AnEditCannotLeaveAListThatOnlyFitsWhileItemsAreTicked()
    {
        var now = new DateTimeOffset(2026, 9, 27, 12, 0, 0, TimeSpan.Zero); var r = new Reminder("Lista", now.AddHours(1), "UTC", null, now);
        var texts = Enumerable.Range(1, 8).Select(i => new string((char)('a' + i), 70)).ToList(); // 8 x 70 + separators + title is under 600
        r.SetItems(texts); r.Tick([1, 2, 3], true, now);
        Assert.Throws<ArgumentException>(() => r.Update(null, null, now, items: [.. texts.Take(7), new string('z', 80), new string('y', 80)])); // fits only while the 3 ticked ones are left out
        r.Tick([1], false, now); // unticking always fits
    }

    [Fact]
    public async Task EditingTheListKeepsTheMarksOfItemsWhoseTextDidNotChange()
    {
        using var f = new Fixture(); var r = await WithChores(f); var now = f.Clock.GetUtcNow();
        var row = await f.Db.Reminders.SingleAsync(); row.Tick([2], true, now);
        row.Update(null, null, now, items: ["dar uma geral", "estender as roupas", "regar as plantas"]);
        Assert.Equal([("dar uma geral", false), ("estender as roupas", true), ("regar as plantas", false)], row.Items.Select(i => (i.Text, i.Done)));
        row.Update("Casa", null, now); // a new title alone keeps the list and its marks
        Assert.Equal([false, true, false], row.Items.Select(i => i.Done));
        row.Update(null, null, now, items: []);
        Assert.Empty(row.Items); Assert.Null(row.ItemsJson); Assert.Equal("Casa", row.Announcement());
        Assert.Throws<ArgumentException>(() => row.Update(null, null, now, items: [new string('x', 81)]));
    }

    [Fact]
    public async Task EditingTextAfterTheRingDoesNotBreakTheButtonsAlreadyPosted()
    {
        using var f = new Fixture(); var r = await WithChores(f);
        f.Clock.Advance(TimeSpan.FromHours(1)); await f.Processor.ProcessNextAsync();
        var row = await f.Db.Reminders.SingleAsync(); row.Update(null, null, f.Clock.GetUtcNow(), items: ["só uma coisa"]); await f.Db.SaveChangesAsync();
        Assert.True((await f.Actions.ApplyAsync(r.Id, new(Guid.NewGuid(), r.Revision, r.Generation, "acknowledge"), default)).Applied);
    }

    [Fact]
    public async Task ASeriesBornItsOccurrencesUncheckedAndEditingItsItemsReplacesTheFutureOnes()
    {
        using var f = new Fixture(); var service = new ReminderSeriesService(new ReminderSeriesStore(f.Db, f.Clock), f.Store, f.Clock);
        var rule = new ReminderRecurrenceRule { Frequency = "daily", Interval = 1, LocalTime = "16:00", StartDate = "2026-09-27" };
        var series = await service.CreateAsync(null, "Tarefas de casa", "UTC", rule, "allEligible", default, items: Chores);
        var first = await f.Db.Reminders.Where(x => x.SeriesId == series.Id).OrderBy(x => x.DueAtUtc).FirstAsync();
        Assert.Equal(3, first.Items.Count); Assert.All(first.Items, i => Assert.False(i.Done));
        first.Tick([1, 2], true, f.Clock.GetUtcNow()); await f.Db.SaveChangesAsync();
        series = await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync();
        Assert.All(series.Items, i => Assert.False(i.Done)); // ticking an occurrence never marks the series
        await service.ChangeAsync(null, series.Id, series.Revision, "update", null, null, null, default, items: ["lavar a louca"]);
        var next = await f.Db.Reminders.Where(x => x.SeriesId == series.Id && x.Status == ReminderStatus.Scheduled).OrderBy(x => x.DueAtUtc).FirstAsync();
        Assert.Equal(["lavar a louca"], next.Items.Select(i => i.Text));
        Assert.Contains("lavar a louca", JsonSerializer.Serialize(ReminderSeriesService.View(await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync())));
        series = await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync();
        await service.ChangeAsync(null, series.Id, series.Revision, "update", "Casa", null, null, default); // a new title alone keeps the items
        Assert.Single((await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync()).Items);
        series = await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync();
        await service.ChangeAsync(null, series.Id, series.Revision, "update", null, null, null, default, items: []);
        Assert.Empty((await f.Db.Set<ReminderSeries>().AsNoTracking().SingleAsync()).Items);
    }

    [Fact]
    public async Task TheToolsCreateEditAndTickItemsAndOldShapesStillWork()
    {
        using var f = new Fixture(); var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "gatas");
        var created = await new ReminderCreateTool(f.Service).ExecuteAsync(Args(new { text = "Tarefas de casa", dueAt = f.Due, items = Chores }), context);
        Assert.True(created.Success, created.Content);
        var id = JsonDocument.Parse(created.Content).RootElement.GetProperty("reminderId").GetGuid();
        Assert.Contains("\"number\":3,\"text\":\"dar uma geral\",\"done\":false", created.Content);
        var action = new ReminderActionTool(f.Service, f.Actions);
        var ticked = await action.ExecuteAsync(Args(new { reminderIds = new[] { id }, action = "tick", items = new[] { 1 } }), context);
        Assert.True(Results(ticked).Single().GetProperty("applied").GetBoolean(), ticked.Content);
        Assert.True(Results(ticked).Single().GetProperty("reminder").GetProperty("items")[0].GetProperty("done").GetBoolean());
        Assert.False((await action.ExecuteAsync(Args(new { reminderIds = new[] { id }, action = "tick" }), context)).Success);
        Assert.False((await action.ExecuteAsync(Args(new { reminderIds = new[] { id }, action = "done", items = new[] { 1 } }), context)).Success);
        var updated = await new ReminderUpdateTool(f.Service).ExecuteAsync(Args(new { reminderId = id, items = new[] { "Dar sachê pras gatas", "outra" } }), context);
        Assert.True(updated.Success, updated.Content);
        Assert.True(JsonDocument.Parse(updated.Content).RootElement.GetProperty("items")[0].GetProperty("done").GetBoolean());
        var last = await action.ExecuteAsync(Args(new { reminderIds = new[] { id }, action = "tick", items = new[] { 2 } }), context);
        Assert.Contains("\"phase\":\"done\"", last.Content);
        var plain = await new ReminderCreateTool(f.Service).ExecuteAsync(Args(new { text = "Sem itens", dueAt = f.Due }), context);
        Assert.Contains("\"items\":[]", plain.Content);
    }

    [Fact]
    public async Task TheRouteAcceptsItemsOnCreateAndEditAndAnOldClientThatSendsNoneKeepsThem()
    {
        using var f = new Fixture();
        var controller = new Aegis.Api.Controllers.RemindersController(f.Db, f.Store, f.Actions, f.Clock, new ReminderSeriesStore(f.Db, f.Clock));
        var created = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.Create(new("Tarefas de casa", f.Due, Items: Chores), default));
        Assert.Contains("dar uma geral", JsonSerializer.Serialize(created.Value));
        var row = await f.Db.Reminders.AsNoTracking().SingleAsync();
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.Update(row.Id, new(row.Revision, Text: "Casa"), default));
        Assert.Equal(3, (await f.Db.Reminders.AsNoTracking().SingleAsync()).Items.Count);
        var bad = await controller.Create(new("Lista", f.Due, Items: Enumerable.Range(1, 21).Select(i => "i" + i).ToArray()), default);
        Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(bad);
    }
}
