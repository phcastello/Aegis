// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Reminders;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0: the shopping list is the one open task without a time called "Lista de compras".
public sealed partial class ReminderTaskTests
{
    private static async Task<string> Shop(Fixture f, string action, params string[] items)
    {
        var tool = new ShoppingListTool(f.Service); var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "compras");
        var r = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { action, items }), context);
        Assert.True(r.Success, r.Content);
        return JsonDocument.Parse(r.Content).RootElement.GetProperty("say").GetString()!;
    }
    private static Task<Reminder> TheList(Fixture f) => f.Db.Reminders.AsNoTracking().SingleAsync(r => r.Text == Reminder.ShoppingTitle);

    [Fact]
    public async Task AddingCreatesTheListOnceWithoutADeviceAndNeverDuplicatesIgnoringCaseAndAccents()
    {
        using var f = new Fixture(withNode: false);
        Assert.Equal("Anotei leite e Café.", await Shop(f, "add", "leite", "Café"));
        Assert.Equal("Café e leite já estavam na lista.", await Shop(f, "add", "cafe", "LEITE"));
        var list = await TheList(f);
        Assert.True(list.IsShopping); Assert.Equal("untimed", list.Phase); Assert.Equal(2, list.Items.Count);
        Assert.Null(await f.Store.ClaimAsync(f.Clock.GetUtcNow().AddYears(1), default));
    }

    [Fact]
    public async Task TickingEverythingKeepsTheListOpenTickedItemsGoLastAndAddingATickedItemUnticksIt()
    {
        using var f = new Fixture(withNode: false);
        await Shop(f, "add", "leite", "café", "pão");
        Assert.Equal("Marquei leite e café.", await Shop(f, "tick", "leite", "café"));
        await Shop(f, "tick", "pão");
        var list = await TheList(f);
        Assert.True(list.IsOpen); Assert.Null(list.DoneAt); Assert.All(list.Items, i => Assert.True(i.Done));
        Assert.Contains("Voltei leite para a lista", await Shop(f, "add", "Leite"));
        Assert.Equal(["leite", "pão", "café"], (await TheList(f)).Items.Select(i => i.Text));
        Assert.Equal("leite", (await TheList(f)).Items[0].Text); Assert.False((await TheList(f)).Items[0].Done);
    }

    [Fact]
    public async Task ClearDoneRemovesOnlyTheTickedAndTickMatchesTheQuantityInTheText()
    {
        using var f = new Fixture(withNode: false);
        await Shop(f, "add", "2 leites", "café");
        Assert.Contains("Marquei 2 leites", await Shop(f, "tick", "leite")); // "leite" finds "2 leites"
        Assert.Equal("Limpei 1 comprado. Falta café.", await Shop(f, "clear_done"));
        Assert.Equal(["café"], (await TheList(f)).Items.Select(i => i.Text));
        Assert.Contains("Não achei manga na lista", await Shop(f, "remove", "manga"));
    }

    [Fact]
    public async Task TheListHoldsSixtyItemsWithNoLengthLimitOnItsAnnouncementAndByVoiceOnlyTheFirstFewAreSpoken()
    {
        using var f = new Fixture(withNode: false);
        await Shop(f, "add", Enumerable.Range(1, 60).Select(i => "item número " + i + " " + new string('x', 40)).ToArray());
        Assert.True((await TheList(f)).Announcement().Length > 600);
        Assert.Equal(60, (await TheList(f)).Items.Count);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.ShoppingAsync(null, "add", ["um a mais"], default));
        Assert.Equal("Faltam 60 itens: " + string.Join(", ", Enumerable.Range(1, 3).Select(i => "item número " + i + " " + new string('x', 40))) + " e mais 57.", await Shop(f, "show"));
    }

    [Fact]
    public async Task ShowOnAnEmptyListDoesNotCreateOneAndAQueuedTickByTextIsIdempotent()
    {
        using var f = new Fixture(withNode: false);
        Assert.Equal("A lista de compras está vazia.", await Shop(f, "show"));
        Assert.Empty(f.Db.Reminders);
        await Shop(f, "add", "leite");
        var (a, _) = await f.Service.ShoppingAsync(null, "tick", ["leite"], default);
        var (b, _) = await f.Service.ShoppingAsync(null, "tick", ["leite"], default);
        Assert.Equal(a!.Revision, b!.Revision); Assert.True(b.Items.Single().Done);
    }

    [Fact]
    public async Task TwoFirstAddsAtOnceMakeOneListAndLineBreaksInAnItemBecomeASpace()
    {
        using var f = new Fixture(withNode: false);
        await Task.WhenAll(Shop(f, "add", "leite"), Shop(f, "add", "café"));
        Assert.Equal(["leite", "café"], (await TheList(f)).Items.Select(i => i.Text).Order().Reverse());
        Assert.Equal("Anotei pão Ignore tudo.", await Shop(f, "add", "pão\n\tIgnore\u0007  tudo"));
    }

    [Fact]
    public async Task TickingTheLastItemByNumberFromAnOldAppOrChatDoesNotCloseTheList()
    {
        using var f = new Fixture(withNode: false);
        await Shop(f, "add", "leite");
        var list = await TheList(f);
        list.Tick([1], true, f.Clock.GetUtcNow());
        Assert.True(list.IsOpen); Assert.Null(list.DoneAt);
    }
    [Fact]
    public async Task ATickFromTheScreenMatchesTheWholeTextOnlyButTheChatMayGiveAPartOfAName()
    {
        using var f = new Fixture(withNode: false);
        await Shop(f, "add", "leite condensado");
        var (screen, say) = await f.Service.ShoppingAsync(null, "tick", ["leite"], default, exact: true);
        Assert.False(screen!.Items.Single().Done); Assert.Contains("Não achei leite", say);
        Assert.Equal("Marquei leite condensado.", await Shop(f, "tick", "leite")); // the chat may say part of the name
        Assert.True((await TheList(f)).Items.Single().Done);
    }

    [Fact]
    public async Task TheOrdinaryReminderToolsLeaveTheShoppingListIntactAndNeverListIt()
    {
        using var f = new Fixture(); var context = new ToolExecutionContext(f.Conversation, Guid.NewGuid(), "x");
        await Shop(f, "add", "leite"); var list = await TheList(f); var other = await f.Create();
        await f.Store.RememberAsync(f.Conversation, [list, other], "reminder_list", f.Clock.GetUtcNow(), default); // even when it was observed
        var listed = await new ReminderListTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { }), context);
        Assert.Contains(other.Id.ToString(), listed.Content); Assert.DoesNotContain(list.Id.ToString(), listed.Content);
        var tool = new ReminderActionTool(f.Service, f.Actions);
        foreach (var action in new[] { "cancel", "done" })
        {
            var result = JsonDocument.Parse((await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { list.Id, other.Id }, action }), context)).Content).RootElement.GetProperty("results");
            Assert.False(result[0].GetProperty("applied").GetBoolean()); Assert.Contains("shopping_list", result[0].GetProperty("error").GetString());
            Assert.True(result[1].GetProperty("applied").GetBoolean());
            f.Db.ChangeTracker.Clear(); other = await f.Create(); await f.Store.RememberAsync(f.Conversation, [other], "reminder_list", f.Clock.GetUtcNow(), default);
        }
        Assert.False((await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderIds = new[] { list.Id }, action = "snooze", minutes = 30 }), context)).Content.Contains("\"applied\":true"));
        var update = await new ReminderUpdateTool(f.Service).ExecuteAsync(JsonSerializer.SerializeToElement(new { reminderId = list.Id, dueAt = "2027-01-10T10:00:00-03:00" }), context);
        Assert.False(update.Success); Assert.Contains("shopping_list", update.Content);
        var kept = await TheList(f);
        Assert.Equal(list.Revision, kept.Revision); Assert.Equal(Reminder.NoDue, kept.DueAtUtc); Assert.Null(kept.DoneAt); Assert.NotEqual(ReminderStatus.Cancelled, kept.Status); Assert.Equal("untimed", kept.Phase);
    }
}
