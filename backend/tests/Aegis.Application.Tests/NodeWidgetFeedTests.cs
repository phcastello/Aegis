// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Reflection;
using System.Text.Json;
using Aegis.Api.Controllers;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Reminders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0 widget W1a: the one read the home-screen widget makes.
public sealed class NodeWidgetFeedTests
{
    private static AegisDbContext Db() => new(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task<JsonElement> Get(AegisDbContext db, ReminderTests.TestClock clock)
    {
        var controller = new NodeWidgetController(new NodeWidgetFeed(db, clock));
        return JsonSerializer.SerializeToElement(((OkObjectResult)await controller.Get(default)).Value);
    }

    [Fact]
    public async Task AnswersWithTheFinalShapeAndOnlyTheOpenRowsThatBelongOnTheWidget()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        Reminder Make(int hours) { var r = new Reminder("x" + hours, now.AddHours(hours), "UTC", null, now); db.Reminders.Add(r); return r; }
        var rang = Make(1); var soon = Make(4); var far = Make(42); var done = Make(3);
        clock.Advance(TimeSpan.FromHours(2)); now = clock.GetUtcNow(); // the first one is due now
        rang.BeginTrigger(now); done.Done(now);
        var untimed = Reminder.Untimed("s/h", "UTC", null, now); db.Reminders.Add(untimed);
        var waiting = Reminder.Untimed("w", "UTC", null, now); db.Reminders.Add(waiting); db.Entry(waiting).Property(r => r.WaitRuleId).CurrentValue = Guid.NewGuid();
        await db.SaveChangesAsync();
        var body = await Get(db, clock);
        Assert.Equal(["now", "reminders", "shopping", "trips", "events", "eventsAt", "notice"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal([rang.Id, soon.Id, untimed.Id], body.GetProperty("reminders").EnumerateArray().Select(x => x.GetProperty("reminderId").GetGuid()).ToArray());
        Assert.Equal("rang", body.GetProperty("reminders")[0].GetProperty("phase").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("shopping").ValueKind); Assert.Equal(0, body.GetProperty("trips").GetArrayLength()); Assert.Equal(0, body.GetProperty("events").GetArrayLength());
    }

    private static void Notified(AegisDbContext db, Conversation c, ChatMessage m, DateTimeOffset now) =>
        db.Set<ProactiveNotification>().Add(new() { MessageId = m.Id, ConversationId = c.Id, CreatedAt = now, NextAttemptAt = now, State = "accepted" });

    [Fact]
    public async Task AProactiveMessageThatWasNeverSentAsANotificationIsNotANotice()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        var conversation = new Conversation("c"); db.Conversations.Add(conversation);
        var spoken = conversation.AddProactiveMessage("Lembrete: tirar o lixo", now.AddMinutes(-2)); // what a spoken reminder leaves behind
        await db.SaveChangesAsync();
        Assert.Equal(JsonValueKind.Null, (await Get(db, clock)).GetProperty("notice").ValueKind);
        Notified(db, conversation, spoken, now); await db.SaveChangesAsync();
        Assert.Equal(spoken.Id, (await Get(db, clock)).GetProperty("notice").GetProperty("messageId").GetGuid());
    }

    [Fact]
    public async Task TheNoticeIsTheNewestUnreadProactiveMessageOfTheLastSixHours()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        var conversation = new Conversation("c"); db.Conversations.Add(conversation);
        var old = conversation.AddProactiveMessage("velho", now.AddHours(-7));
        var fresh = conversation.AddProactiveMessage("novo", now.AddMinutes(-30));
        Notified(db, conversation, old, now); Notified(db, conversation, fresh, now);
        await db.SaveChangesAsync();
        var notice = (await Get(db, clock)).GetProperty("notice");
        Assert.Equal(fresh.Id, notice.GetProperty("messageId").GetGuid()); Assert.Equal(conversation.Id, notice.GetProperty("conversationId").GetGuid());
        Assert.Equal("Aegis", notice.GetProperty("title").GetString()); Assert.NotEqual(old.Id, notice.GetProperty("messageId").GetGuid());
        clock.Advance(TimeSpan.FromHours(6));
        Assert.Equal(JsonValueKind.Null, (await Get(db, clock)).GetProperty("notice").ValueKind);
    }

    [Fact]
    public async Task ReadingTheConversationTakesTheNoticeAwayAndAMessageOfTheOwnerIsNeverOne()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        var conversation = new Conversation("c"); db.Conversations.Add(conversation);
        conversation.AddMessage("user", "oi", now.AddMinutes(-5));
        var message = conversation.AddProactiveMessage("aviso", now.AddMinutes(-10)); Notified(db, conversation, message, now);
        await db.SaveChangesAsync();
        Assert.Equal(message.Id, (await Get(db, clock)).GetProperty("notice").GetProperty("messageId").GetGuid());
        conversation.MarkProactiveRead(message.ProactiveSequence!.Value); await db.SaveChangesAsync();
        Assert.Equal(JsonValueKind.Null, (await Get(db, clock)).GetProperty("notice").ValueKind);
    }

    [Fact]
    public void TheRouteIsForTheNodeManagementPolicyOnly()
    {
        var policy = typeof(NodeWidgetController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal("NodeManagement", policy?.Policy);
        Assert.Equal("api/nodes/widget", typeof(NodeWidgetController).GetCustomAttribute<RouteAttribute>()?.Template);
    }
}
