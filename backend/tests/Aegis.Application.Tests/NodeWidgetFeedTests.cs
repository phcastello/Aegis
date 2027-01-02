// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Reflection;
using System.Text.Json;
using Aegis.Api.Controllers;
using Aegis.Application.Calendar;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Reminders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace Aegis.Application.Tests;

// v0.11.0 widget W1a: the one read the home-screen widget makes.
public sealed class NodeWidgetFeedTests
{
    private static AegisDbContext Db() => new(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    // The calendar behind the widget: a fake Google that counts its reads. By default it is not connected, so most tests see no events.
    private sealed class FakeCalendar(Func<int, Task<CalendarEventList>>? read = null) : ICalendarService
    {
        public int Reads; public CalendarEventList Empty = new([], [], false, false, false);
        public Task<CalendarEventList> ListEventsAsync(string? timeMin, string? timeMax, string? query, int limit = 20, CancellationToken cancellationToken = default) =>
            read is null ? throw new CalendarException("calendar_not_connected", "x") : read(Interlocked.Increment(ref Reads));
        public Task<CalendarConnectionStatus> GetStatusAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CalendarListData> ListCalendarsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CalendarEventData> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CalendarActionPayload> PrepareAsync(string actionType, string calendarId, string eventId, CalendarEventChanges changes, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ExecuteAsync(string actionType, string calendarId, string eventId, CalendarActionPayload payload, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> VerifyAsync(string actionType, string calendarId, string eventId, CalendarActionPayload payload, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static NodeWidgetCalendar Cache(ICalendarService calendar, TimeProvider clock) =>
        new(new ServiceCollection().AddSingleton(calendar).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), clock);

    private static async Task<JsonElement> Get(AegisDbContext db, ReminderTests.TestClock clock, NodeWidgetCalendar? cache = null)
    {
        var controller = new NodeWidgetController(new NodeWidgetFeed(db, clock, cache ?? Cache(new FakeCalendar(), clock)));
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
    public async Task TheShoppingListHasAFieldOfItsOwnWithItsItemsByFullTextAndIsNotAlsoAReminderLine()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        Assert.Equal(JsonValueKind.Null, (await Get(db, clock)).GetProperty("shopping").ValueKind);
        var list = Reminder.Untimed(Reminder.ShoppingTitle, "UTC", null, now); list.ApplyShopping("add", ["2 leites", "Sachê das gatas", "café"], now); list.ApplyShopping("tick", ["café"], now);
        db.Reminders.Add(list); var other = Reminder.Untimed("estender a roupa", "UTC", null, now); db.Reminders.Add(other);
        await db.SaveChangesAsync();
        var body = await Get(db, clock); var shopping = body.GetProperty("shopping");
        Assert.Equal(list.Id, shopping.GetProperty("id").GetGuid());
        Assert.Equal([("2 leites", false), ("Sachê das gatas", false), ("café", true)], shopping.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("text").GetString()!, i.GetProperty("done").GetBoolean())).ToArray());
        Assert.Equal([other.Id], body.GetProperty("reminders").EnumerateArray().Select(x => x.GetProperty("reminderId").GetGuid()).ToArray());
    }

    [Fact]
    public async Task AListThatIsDoneIsNotTheShoppingListAndItsNextOneStartsEmpty()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        var old = Reminder.Untimed(Reminder.ShoppingTitle, "UTC", null, now); old.Done(now); db.Reminders.Add(old);
        var fresh = Reminder.Untimed(Reminder.ShoppingTitle, "UTC", null, now.AddMinutes(1)); db.Reminders.Add(fresh);
        await db.SaveChangesAsync();
        var shopping = (await Get(db, clock)).GetProperty("shopping");
        Assert.Equal(fresh.Id, shopping.GetProperty("id").GetGuid()); Assert.Equal(0, shopping.GetProperty("items").GetArrayLength());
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

    private static readonly TimeZoneInfo Sp = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    private static string LocalAt(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Sp).ToString("yyyy-MM-dd'T'HH:mm");
    private static TripItem Item(DateTimeOffset now, DateTimeOffset? start, string title = "São Paulo → Campinas", string kind = "ground", bool cancelled = false) =>
        new(now) { Trip = "Campinas", Kind = kind, Title = title, Place = "Rodoviária", Details = "plataforma 7, poltrona 12", Code = "SEGREDO1", MailSender = "x@example.org", Check = "a hora",
            StartsLocal = start is { } s ? LocalAt(s) : null, StartZone = "America/Sao_Paulo", LeadMinutes = 120, Cancelled = cancelled };

    [Fact]
    public async Task TripsAreTheLiveItemsWithAnHourFromAnHourAgoToThirtySixAheadAndCarryNeitherCodeNorMail()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        var soon = Item(now, now.AddHours(2), "Ônibus B"); var recent = Item(now, now.AddMinutes(-30), "Ônibus A");
        var dateOnly = Item(now, null, "Sem hora"); dateOnly.StartsLocal = "2027-01-07";
        db.TripItems.AddRange(soon, recent, dateOnly, Item(now, now.AddHours(1), "Cancelado", cancelled: true), Item(now, now.AddMinutes(-90), "Já foi"), Item(now, now.AddHours(37), "Longe"));
        await db.SaveChangesAsync();
        var trips = (await Get(db, clock)).GetProperty("trips");
        Assert.Equal([recent.Id, soon.Id], trips.EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).ToArray());
        var bus = trips[1];
        Assert.Equal(now.AddHours(2), bus.GetProperty("startsAt").GetDateTimeOffset()); Assert.Equal("America/Sao_Paulo", bus.GetProperty("startZone").GetString());
        Assert.Equal(120, bus.GetProperty("leadMinutes").GetInt32()); Assert.Equal("plataforma 7, poltrona 12", bus.GetProperty("details").GetString()); Assert.Equal("a hora", bus.GetProperty("check").GetString());
        var text = bus.GetRawText(); Assert.DoesNotContain("SEGREDO1", text); Assert.DoesNotContain("example.org", text);
    }

    [Fact]
    public async Task AReminderThatIsATripNoticeNamesItsItemAndAnOrdinaryOneDoesNot()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        var item = Item(now, now.AddHours(3)); var go = new Reminder("Hora de ir: trajeto São Paulo → Campinas às 13h.", now.AddHours(1), "UTC", null, now); var plain = new Reminder("Pagar o boleto", now.AddHours(2), "UTC", null, now);
        db.Reminders.AddRange(go, plain);
        item.NoticesJson = JsonSerializer.Serialize(new[] { new { Id = go.Id, Kind = "go", Until = now.AddHours(3), Due = now.AddHours(1) } }); db.TripItems.Add(item);
        await db.SaveChangesAsync();
        var list = (await Get(db, clock)).GetProperty("reminders").EnumerateArray().ToDictionary(r => r.GetProperty("reminderId").GetGuid());
        Assert.Equal(item.Id, list[go.Id].GetProperty("tripItemId").GetGuid()); Assert.Equal("go", list[go.Id].GetProperty("tripNotice").GetString());
        Assert.False(list[plain.Id].TryGetProperty("tripItemId", out _));
        // Same shape as the Reminders screen: the phone reads these fields by name.
        Assert.Equal(1, list[go.Id].GetProperty("revision").GetInt64()); Assert.Equal("scheduled", list[go.Id].GetProperty("phase").GetString());
    }

    private static CalendarEventData Event(string id, DateTimeOffset? start, string? summary = "Dentista", bool allDay = false, bool transparent = false, bool declined = false, string? type = null,
        string status = "confirmed", string kind = "event", string? uid = null, string? link = "https://www.google.com/calendar/event?eid=abc") =>
        new(id, "cal", "Agenda", summary, start?.ToString("O"), start?.AddHours(1).ToString("O"), allDay, "America/Sao_Paulo", "Rua das Flores, 120", "descrição privada", status, link, kind,
            Transparent: transparent, SelfDeclined: declined, EventType: type, ICalUid: uid);

    [Fact]
    public async Task OnlyTimedAcceptedBusyOrdinaryAppointmentsInTheWindowReachTheWidgetAndNeverTheirNotes()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        var google = new FakeCalendar(_ => Task.FromResult(new CalendarEventList([
            Event("ok", now.AddMinutes(40)), Event("mail", now.AddHours(3), "Voo", type: "fromGmail", link: "http://insecure"), Event("day", now.AddHours(2), allDay: true), Event("free", now.AddHours(2), transparent: true),
            Event("no", now.AddHours(2), declined: true), Event("bday", now.AddHours(2), type: "birthday"), Event("focus", now.AddHours(2), type: "focusTime"), Event("gone", now.AddHours(2), status: "cancelled"),
            Event("holiday", now.AddHours(2), kind: "holiday"), Event("far", now.AddHours(37)), Event("old", now.AddHours(-2)), Event("twin", now.AddHours(1), uid: "u1"), Event("twin2", now.AddHours(1), uid: "u1"),
        ], [], false, false, false)));
        var body = await Get(db, clock, Cache(google, clock));
        var events = body.GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal(["ok", "twin", "mail"], events.Select(e => e.GetProperty("id").GetString()).ToArray());
        Assert.Equal(now.AddMinutes(40), events[0].GetProperty("start").GetDateTimeOffset()); Assert.Equal("Rua das Flores, 120", events[0].GetProperty("location").GetString());
        Assert.StartsWith("https://", events[0].GetProperty("link").GetString()); Assert.False(events[0].GetProperty("fromGmail").GetBoolean());
        Assert.True(events[2].GetProperty("fromGmail").GetBoolean()); Assert.Equal(JsonValueKind.Null, events[2].GetProperty("link").ValueKind);
        Assert.DoesNotContain("privada", body.GetProperty("events").GetRawText()); Assert.Equal(now, body.GetProperty("eventsAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task TwoReadsWithinFifteenMinutesAskGoogleOnceAndALaterOneAsksAgainWithoutWaiting()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        var google = new FakeCalendar(n => Task.FromResult(new CalendarEventList([Event("e" + n, now.AddMinutes(40))], [], false, false, false)));
        var cache = Cache(google, clock);
        Assert.Equal("e1", (await Get(db, clock, cache)).GetProperty("events")[0].GetProperty("id").GetString());
        clock.Advance(TimeSpan.FromMinutes(14)); await Get(db, clock, cache); await Get(db, clock, cache);
        Assert.Equal(1, google.Reads);
        clock.Advance(TimeSpan.FromMinutes(2));
        // Past the limit the widget still gets the copy it has at once; the new read happens behind it.
        Assert.Equal("e1", (await Get(db, clock, cache)).GetProperty("events")[0].GetProperty("id").GetString());
        for (var wait = 0; wait < 100 && google.Reads < 2; wait++) await Task.Delay(50);
        Assert.Equal(2, google.Reads);
        Assert.Equal("e2", (await Get(db, clock, cache)).GetProperty("events")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task ACalendarThatIsNotConnectedGivesNoEventsWithoutAskingAgainAndNeverHurtsTheRest()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        db.Reminders.Add(new Reminder("x", now.AddHours(1), "UTC", null, now)); await db.SaveChangesAsync();
        var google = new FakeCalendar(); var cache = Cache(google, clock);
        var body = await Get(db, clock, cache);
        Assert.Equal(0, body.GetProperty("events").GetArrayLength()); Assert.NotEqual(JsonValueKind.Null, body.GetProperty("eventsAt").ValueKind); Assert.Equal(1, body.GetProperty("reminders").GetArrayLength());
    }

    [Fact]
    public async Task GoogleFailingGivesNullEventsRetriesOnlyAfterFiveMinutesAndKeepsTheOtherParts()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        db.Reminders.Add(new Reminder("x", now.AddHours(1), "UTC", null, now)); await db.SaveChangesAsync();
        var google = new FakeCalendar(n => n == 1 ? throw new HttpRequestException("down") : Task.FromResult(new CalendarEventList([Event("back", now.AddMinutes(90))], [], false, false, false)));
        var cache = Cache(google, clock);
        var body = await Get(db, clock, cache);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("events").ValueKind); Assert.Equal(JsonValueKind.Null, body.GetProperty("eventsAt").ValueKind); Assert.Equal(1, body.GetProperty("reminders").GetArrayLength());
        clock.Advance(TimeSpan.FromMinutes(4)); await Get(db, clock, cache);
        Assert.Equal(1, google.Reads);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("back", (await Get(db, clock, cache)).GetProperty("events")[0].GetProperty("id").GetString());
        Assert.Equal(2, google.Reads);
    }

    [Fact]
    public async Task ASlowGoogleHoldsTheWidgetForTwoSecondsAtMostAndTwoRequestsShareOneRead()
    {
        using var db = Db(); var clock = new ReminderTests.TestClock(); var now = clock.GetUtcNow();
        var release = new TaskCompletionSource<CalendarEventList>();
        var google = new FakeCalendar(_ => release.Task); var cache = Cache(google, clock);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // One database context is not shared between concurrent requests, so the two requests run one after the other; each waits its two seconds.
        var first = await Get(db, clock, cache); var second = await Get(db, clock, cache);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8)); Assert.Equal(1, google.Reads);
        Assert.All([first, second], body => Assert.Equal(JsonValueKind.Null, body.GetProperty("events").ValueKind));
        release.SetResult(new CalendarEventList([Event("late", now.AddMinutes(30))], [], false, false, false));
        Assert.Equal("late", (await Get(db, clock, cache)).GetProperty("events")[0].GetProperty("id").GetString());
        Assert.Equal(1, google.Reads);
    }
}
