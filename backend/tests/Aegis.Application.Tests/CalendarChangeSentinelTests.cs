// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json.Nodes;
using Aegis.Application.Calendar;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Calendar;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// Fake calendar data only: titles are generic and no owner data appears here.
public sealed class CalendarChangeSentinelTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task BaselineRoundStoresStateWithoutNotifyingOrCallingTheModel()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 10));
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
        Assert.Equal(0, f.Evaluator.Calls);
    }

    [Fact]
    public async Task ActivationDoesNotReadTheCalendar()
    {
        await using var f = new Fixture();
        await f.CreateAsync();
        Assert.Equal(0, f.Feed.Reads);
    }

    [Fact]
    public async Task InvitationInsideTheWindowNotifies()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10, "Reunião de equipe"));
        await f.PollAsync();
        var notified = Assert.Single(await f.Notified(id));
        var message = await f.Db.ChatMessages.SingleAsync(m => m.Id == notified.MessageId);
        Assert.Contains("Convite novo: Reunião de equipe", message.Content);
        Assert.Equal(1, f.Evaluator.Calls);
    }

    [Fact]
    public async Task TimeChangeInsideTheWindowNotifies()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 10));
        await f.PollAsync();
        var current = Event(Start, "E1", 10);
        f.Feed.Set("work", current with { StartAt = current.StartAt + TimeSpan.FromHours(2), EndAt = current.EndAt + TimeSpan.FromHours(2),
            Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
    }

    [Fact]
    public async Task CancellationOfAnEventInsideTheWindowNotifies()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 10));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10) with { Cancelled = true, Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
    }

    [Fact]
    public async Task ChangeOutsideTheFortyEightHoursIsIgnored()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        // 48.5 h is outside the window, yet the snapshot keeps it, so the change is judged against the window and stays silent.
        f.Feed.Set("work", Event(Start, "E1", 48.5));
        await f.PollAsync();
        var current = Event(Start, "E1", 48.5);
        f.Feed.Set("work", current with { StartAt = current.StartAt + TimeSpan.FromHours(5), EndAt = current.EndAt + TimeSpan.FromHours(5),
            Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
        Assert.Equal(0, f.Evaluator.Calls);
    }

    [Fact]
    public async Task EventMovedFromOutsideIntoTheWindowNotifies()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 100));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 8) with { Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        var notified = Assert.Single(await f.Notified(id));
        var message = await f.Db.ChatMessages.SingleAsync(m => m.Id == notified.MessageId);
        Assert.Contains("Horário alterado: Reunião", message.Content);
    }

    [Fact]
    public async Task AttendeeOnlyChangeToAnEventFarAheadStaysSilentAfterTimePasses()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 60));
        await f.PollAsync();
        // Twenty hours later the event is inside the window; the stored state from the baseline must still be known.
        f.Clock.Now = f.Clock.Now.AddHours(20);
        f.Feed.Set("work", Event(Start, "E1", 60) with { Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
        Assert.Equal(0, f.Evaluator.Calls);
    }

    [Fact]
    public async Task CancellationOfAnEventFarAheadNotifiesAfterTimePasses()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 60));
        await f.PollAsync();
        f.Clock.Now = f.Clock.Now.AddHours(20);
        f.Feed.Set("work", Event(Start, "E1", 60) with { Cancelled = true, Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
    }

    [Fact]
    public async Task CancellationOfAnEventTheOwnerOrganizedIsIgnoredWhenTheOrganizerIsMissing()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 10, self: true));
        await f.PollAsync();
        // A deleted item comes without its organizer, so the stored organizer decides.
        f.Feed.Set("work", Event(Start, "E1", 10) with { Cancelled = true, OrganizerSelf = false, Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
        Assert.Equal(0, f.Evaluator.Calls);
    }

    [Fact]
    public async Task AegisDeleteRecordedUnderPrimaryIsMatchedForTheEvent()
    {
        await using var f = new Fixture();
        f.Db.CalendarActionAudits.Add(new CalendarActionAudit(Guid.NewGuid(), Guid.NewGuid(), "delete", "E1", null, true, null, "primary"));
        f.Db.CalendarActionAudits.Add(new CalendarActionAudit(Guid.NewGuid(), Guid.NewGuid(), "delete", "E2", null, true, null, "other"));
        await f.Db.SaveChangesAsync();
        var origins = new CalendarActionOrigins(f.Db);
        var from = DateTimeOffset.UtcNow.AddMinutes(-5);
        var to = DateTimeOffset.UtcNow.AddMinutes(5);
        Assert.True(await origins.IsAegisChangeAsync("account-address", "E1", from, to, default));
        Assert.False(await origins.IsAegisChangeAsync("account-address", "E2", from, to, default));
    }

    [Fact]
    public async Task DescriptionOnlyChangeIsIgnored()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 10));
        await f.PollAsync();
        // Only Updated moves: the source does not carry descriptions, attendees, reminders or colors at all.
        f.Feed.Set("work", Event(Start, "E1", 10) with { Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
        Assert.Equal(0, f.Evaluator.Calls);
    }

    [Fact]
    public async Task EventChangedByAegisIsIgnored()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.PollAsync();
        f.Origins.Aegis.Add("E1");
        f.Feed.Set("work", Event(Start, "E1", 10));
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
        Assert.Equal(0, f.Evaluator.Calls);
    }

    [Fact]
    public async Task EventOrganizedByTheOwnerIsIgnored()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10, self: true));
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
    }

    [Fact]
    public async Task SameChangeSeenTwiceNotifiesOnce()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.PollAsync();
        var invite = Event(Start, "E1", 10);
        f.Feed.Set("work", invite);
        await f.PollAsync();
        // The same version delivered again (a repeated page) must not produce a second notice.
        f.Feed.Queue("work", invite);
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
    }

    [Fact]
    public async Task ReplayedReadOfTheSameChangeKeepsTheObservationId()
    {
        await using var f = new Fixture();
        var source = new CalendarChangeSource(f.Feed, f.Origins, f.Clock);
        var baseline = await source.ReadAsync(CalendarChangeSource.Marker, null, default);
        var cursor = (await source.ReadAsync(baseline.Cursor, null, default)).Cursor;
        var invite = Event(Start, "E1", 10);
        f.Feed.Set("work", invite);
        var first = await source.ReadAsync(cursor, null, default);
        // The cursor was not saved, so the same read happens again: the id must repeat for the Sentinel to drop it.
        f.Feed.Queue("work", invite);
        var second = await source.ReadAsync(cursor, null, default);
        Assert.Equal(first.Observations.Single().Id, second.Observations.Single().Id);
    }

    [Fact]
    public async Task ExpiredTokenRebaselinesWithoutNotice()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10));
        f.Feed.ExpireNext("work");
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
        Assert.Equal(0, f.Evaluator.Calls);
        Assert.Contains((await f.Service.HistoryAsync(id, 50, default)), item => item.Reason == CalendarChangeSource.Resynced);
        // After the resync a new change is seen normally.
        f.Feed.Set("work", Event(Start, "E2", 12));
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
    }

    [Fact]
    public async Task ModelIsNotCalledWhenNothingRelevantChanged()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 10));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10) with { Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        Assert.Equal(0, f.Evaluator.Calls);
        Assert.Contains(await f.Service.HistoryAsync(id, 50, default), item => item.Reason == CalendarChangeSource.NoChange);
    }

    [Fact]
    public async Task DefaultIntervalIsFifteenMinutesAndIsEditable()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync(intervalMinutes: null);
        Assert.Equal(15, (await f.Service.ListAsync(default)).Single(s => s.Id == id).IntervalMinutes);
        var updated = await f.Service.UpdateAsync(id, null, null, 30, null, default);
        Assert.Equal(30, updated.IntervalMinutes);
    }

    [Fact]
    public void ChatSchemaOffersTheCalendarSource()
    {
        var tool = new SentinelCreateTool(null!, new SentinelToolReferences(TimeProvider.System));
        Assert.Contains("google_calendar", tool.ParametersSchema.GetRawText());
    }

    [Fact]
    public async Task Case_A_OwnerOrganizedEventOnASharedCalendarNotifies()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.AddCalendar("shared", owned: false);
        await f.PollAsync();
        f.Feed.Set("shared", Event(Start, "E1", 10, "Reunião compartilhada", self: true));
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
    }

    [Fact]
    public async Task Case_B_EventOrganizedByAnotherPersonOnTheOwnCalendarNotifies()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10, "Convite de outra pessoa", self: false));
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
    }

    [Fact]
    public async Task Case_C_OwnCalendarWithOtherWritersNotifiesWithoutNamingWho()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.OthersCanWrite("work");
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10, "Reunião", self: true));
        await f.PollAsync();
        var notified = Assert.Single(await f.Notified(id));
        var message = await f.Db.ChatMessages.SingleAsync(m => m.Id == notified.MessageId);
        Assert.Contains("Convite novo: Reunião", message.Content);
        Assert.DoesNotContain("por ", message.Content);
    }

    [Fact]
    public async Task Case_D_OwnCalendarWithNoOtherWriterSkipsOwnerOrganizedEvents()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10, self: true));
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
        Assert.Equal(0, f.Evaluator.Calls);
    }

    [Fact]
    public async Task Case_E_UnknownAclNotifiesAndNamesTheMissingPermissionOnce()
    {
        await using var f = new Fixture();
        f.Feed.AclError("work", "calendar_acl_scope_missing");
        var id = await f.CreateAsync();
        await f.PollAsync();
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10, "Reunião", self: true));
        await f.PollAsync();
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
        Assert.Single((await f.Service.HistoryAsync(id, 50, default)).Where(item => item.Reason == CalendarChangeSource.AclUnknown));
    }

    [Fact]
    public async Task Case_F_AegisChangeIsSkippedEvenWhenOwnerOrganizedAndOthersCanWrite()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.OthersCanWrite("work");
        await f.PollAsync();
        f.Origins.Aegis.Add("E1");
        f.Feed.Set("work", Event(Start, "E1", 10, self: true));
        await f.PollAsync();
        Assert.Empty(await f.Notified(id));
    }

    [Fact]
    public async Task AclAnswerIsCachedForSixHours()
    {
        await using var f = new Fixture();
        await f.CreateAsync();
        await f.PollAsync();
        Assert.Equal(1, f.Feed.AclReads);
        for (var i = 0; i < 20; i++) await f.PollAsync();
        Assert.Equal(1, f.Feed.AclReads);
        for (var i = 0; i < 3; i++) await f.PollAsync();
        Assert.Equal(2, f.Feed.AclReads);
    }

    [Fact]
    public async Task HugeRecurringSeriesDoesNotFailEveryRound()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.CapAt = 5000;
        for (var i = 0; i < 6000; i++) f.Feed.Set("work", Event(Start, $"R{i}", 1 + i * 0.0001, "Série", recurring: "S"));
        await f.PollAsync();
        for (var i = 0; i < 3; i++) await f.PollAsync();
        Assert.DoesNotContain(await f.Service.HistoryAsync(id, 50, default), item => item.Reason == CalendarChangeSource.Unavailable);
        // A change among the nearest instances is still seen while the listing stays capped.
        // Moved earlier, so it stays among the nearest instances that the capped listing returns.
        f.Feed.Set("work", Event(Start, "R0", 1, "Série", recurring: "S") with { Updated = f.Now.AddMinutes(1), StartAt = Start.AddHours(0.5) });
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
        Assert.DoesNotContain(await f.Service.HistoryAsync(id, 50, default), item => item.Reason == CalendarChangeSource.Unavailable);
    }

    [Fact]
    public async Task RecurringInstancesChangedInOneRoundBecomeOneNotice()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.PollAsync();
        for (var i = 1; i <= 3; i++) f.Feed.Set("work", Event(Start, $"S{i}", 4 + i, "Stand-up", recurring: "S"));
        await f.PollAsync();
        var notified = Assert.Single(await f.Notified(id));
        var message = await f.Db.ChatMessages.SingleAsync(m => m.Id == notified.MessageId);
        Assert.Contains("3 ocorrências", message.Content);
        Assert.Equal(1, f.Evaluator.Calls);
    }

    [Fact]
    public async Task NotFoundAfterExpiredTokenSkipsOnlyThatCalendar()
    {
        await using var f = new Fixture();
        f.Feed.AddCalendar("other", owned: false);
        var id = await f.CreateAsync();
        await f.PollAsync();
        f.Feed.ExpireNext("work");
        f.Feed.NotFoundOnNextFullRead("work");
        f.Feed.Set("other", Event(Start, "O1", 12, "Outra agenda"));
        await f.PollAsync();
        Assert.Single(await f.Notified(id));
        Assert.DoesNotContain(await f.Service.HistoryAsync(id, 50, default), item => item.Reason == CalendarChangeSource.Unavailable);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public AegisDbContext Db { get; } = new(new DbContextOptionsBuilder<AegisDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public CalendarClock Clock { get; } = new();
        public FakeCalendarFeed Feed { get; } = new();
        public FakeOrigins Origins { get; } = new();
        public FakeEvaluator Evaluator { get; } = new();
        public SentinelService Service { get; }
        public SentinelProcessor Processor { get; }
        public DateTimeOffset Now => Clock.Now;

        public Fixture()
        {
            var transactions = new ReminderInterventionStore(Db, Clock);
            ISentinelSource[] sources = [new CalendarChangeSource(Feed, Origins, Clock)];
            Service = new(Db, transactions, sources, Clock);
            Processor = new(Db, transactions, sources, Evaluator, Clock);
        }

        public async Task<Guid> CreateAsync(int? intervalMinutes = 15)
        {
            var conversation = new Conversation("Agenda");
            Db.Conversations.Add(conversation);
            await Db.SaveChangesAsync();
            return (await Service.CreateAsync(conversation.Id, "Mudanças na agenda", ["google_calendar"], intervalMinutes, default)).Id;
        }

        // Each poll is followed by enough time for the next poll to be due.
        public async Task PollAsync()
        {
            await Processor.ProcessNextAsync(default);
            Clock.Now = Clock.Now.AddMinutes(16);
        }

        public async Task<List<SentinelHistoryItem>> Notified(Guid id) =>
            (await Service.HistoryAsync(id, 50, default)).Where(item => item.Outcome == "notified").ToList();

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    [Fact]
    public async Task InvitationOverlappingAnotherEventNamesTheFirstOne()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E0", 10, "Dentista"));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10.5, "Reunião de equipe"));
        await f.PollAsync();
        var text = await NoticeAsync(f, id);
        Assert.Contains("Convite novo: Reunião de equipe", text);
        Assert.Contains("Conflita com Dentista,", text);
        Assert.DoesNotContain("outros", text);
    }

    [Fact]
    public async Task TouchingEdgesAndNonOccupyingEventsDoNotConflict()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "Touch", 9.5));
        f.Feed.Set("work", Event(Start, "Allday", 10) with { AllDay = true });
        f.Feed.Set("work", Event(Start, "Free", 10) with { Transparent = true });
        f.Feed.Set("work", Event(Start, "Declined", 10) with { SelfDeclined = true });
        f.Feed.Set("work", Event(Start, "Birthday", 10) with { EventType = "birthday" });
        f.Feed.Set("work", Event(Start, "Gone", 10) with { Cancelled = true });
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10.5));
        await f.PollAsync();
        var text = await NoticeAsync(f, id);
        Assert.Contains("Convite novo: Reunião", text);
        Assert.DoesNotContain("Conflita", text);
    }

    [Fact]
    public async Task FreeOrDeclinedNewEventAndSeveralSeriesOccurrencesGetNoConflictNote()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E0", 10, "Dentista"));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "Free", 10.5, "Livre") with { Transparent = true });
        f.Feed.Set("work", Event(Start, "Declined", 10.5, "Recusado") with { SelfDeclined = true });
        f.Feed.Set("work", Event(Start, "S1", 10.2, "Série", recurring: "S"));
        f.Feed.Set("work", Event(Start, "S2", 10.4, "Série", recurring: "S"));
        await f.PollAsync();
        var notified = await f.Notified(id);
        Assert.Equal(3, notified.Count);
        foreach (var n in notified)
            Assert.DoesNotContain("Conflita", (await f.Db.ChatMessages.SingleAsync(m => m.Id == n.MessageId)).Content);
    }

    [Fact]
    public async Task SeveralOverlapsNameOneAndSayThereAreOthers()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E0", 10, "Dentista"));
        f.Feed.Set("work", Event(Start, "E2", 10.25, "Reunião"));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10.5, "Almoço"));
        await f.PollAsync();
        var text = await NoticeAsync(f, id);
        Assert.Contains("Conflita com Dentista,", text);
        Assert.Contains("há outros no mesmo horário", text);
        Assert.DoesNotContain("Reunião", text);
    }

    [Fact]
    public async Task ConflictAcrossTwoOwnedCalendarsIsFound()
    {
        await using var f = new Fixture();
        f.Feed.AddCalendar("other", owned: true);
        var id = await f.CreateAsync();
        f.Feed.Set("other", Event(Start, "O1", 10, "Clínica"));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10.5, "Reunião"));
        await f.PollAsync();
        Assert.Contains("Conflita com Clínica,", await NoticeAsync(f, id));
    }

    [Fact]
    public async Task CopyOfTheSameEventInAnotherOwnedCalendarIsNotNamedAsAConflict()
    {
        await using var f = new Fixture();
        f.Feed.AddCalendar("other", owned: true);
        var id = await f.CreateAsync();
        f.Feed.Set("other", Event(Start, "O1", 10, "Reunião") with { ICalUid = "uid-1" });
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10.5, "Reunião") with { ICalUid = "uid-1" });
        await f.PollAsync();
        var text = await NoticeAsync(f, id);
        Assert.Contains("Convite novo: Reunião", text);
        Assert.DoesNotContain("Conflita", text);
    }

    // A cursor saved by the version before the transparency, declined and type fields: its entries cannot tell a free event
    // from a busy one, so the round rebaselines (no notice) and the next full state is read with the new fields.
    [Fact]
    public async Task CursorWithoutTransparencyFieldsRebaselinesWithoutConflictNote()
    {
        await using var f = new Fixture();
        var source = new CalendarChangeSource(f.Feed, f.Origins, f.Clock);
        var baseline = await source.ReadAsync(CalendarChangeSource.Marker, null, default);
        f.Feed.Set("work", Event(Start, "Free", 10) with { Transparent = true });
        var current = (await source.ReadAsync(baseline.Cursor, null, default)).Cursor;
        var old = JsonNode.Parse(current)!.AsObject();
        old["v"] = 1;
        foreach (var entry in old["window"]!.AsArray())
            foreach (var field in new[] { "tr", "sd", "ty" }) entry!.AsObject().Remove(field);
        f.Feed.Set("work", Event(Start, "E1", 13));
        var rebased = await source.ReadAsync(old.ToJsonString(), null, default);
        Assert.Empty(rebased.Observations);
        Assert.Contains("\"v\":2", rebased.Cursor);
        f.Feed.Set("work", Event(Start, "E2", 10.6));
        var next = await source.ReadAsync(rebased.Cursor, null, default);
        Assert.DoesNotContain("Conflita", next.Observations.Single().Text);
    }

    [Fact]
    public async Task SharedCalendarsNeitherTakeNorGetConflictNotes()
    {
        await using var f = new Fixture();
        f.Feed.AddCalendar("shared", owned: false);
        var id = await f.CreateAsync();
        f.Feed.Set("shared", Event(Start, "S0", 10, "Jogo X"));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10.5, "Reunião de equipe"));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "W0", 14, "Consulta"));
        await f.PollAsync();
        f.Feed.Set("shared", Event(Start, "S2", 14.5, "Jantar da família"));
        await f.PollAsync();
        var notified = await f.Notified(id);
        Assert.Equal(3, notified.Count);
        foreach (var n in notified)
            Assert.DoesNotContain("Conflita", (await f.Db.ChatMessages.SingleAsync(m => m.Id == n.MessageId)).Content);
    }

    [Fact]
    public async Task MovedEventDoesNotConflictWithItsOwnPreviousVersion()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Feed.Set("work", Event(Start, "E1", 10));
        await f.PollAsync();
        f.Feed.Set("work", Event(Start, "E1", 10.5) with { Updated = f.Now.AddMinutes(1) });
        await f.PollAsync();
        var text = await NoticeAsync(f, id);
        Assert.Contains("Horário alterado: Reunião", text);
        Assert.DoesNotContain("Conflita", text);
    }

    private static async Task<string> NoticeAsync(Fixture f, Guid id)
    {
        var notified = Assert.Single(await f.Notified(id));
        return (await f.Db.ChatMessages.SingleAsync(m => m.Id == notified.MessageId)).Content;
    }

    private static CalendarSyncEvent Event(DateTimeOffset now, string id, double hours, string title = "Reunião", bool self = false,
        string? recurring = null) =>
        new(id, false, self, now.AddHours(hours), now.AddHours(hours + 1), false, title, null, now.AddMinutes(-30), recurring);

    private sealed class CalendarClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeCalendarFeed : ICalendarSyncFeed
    {
        private readonly Dictionary<string, Dictionary<string, CalendarSyncEvent>> live = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<CalendarSyncEvent>> pending = new(StringComparer.Ordinal);
        private readonly HashSet<string> expired = new(StringComparer.Ordinal);
        private int tokens;

        private readonly Dictionary<string, bool> calendars = new(StringComparer.Ordinal) { ["work"] = true };
        private readonly HashSet<string> othersWrite = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> aclErrors = new(StringComparer.Ordinal);
        private readonly HashSet<string> notFoundOnFullRead = new(StringComparer.Ordinal);

        public int Reads { get; private set; }
        public int AclReads { get; private set; }
        // Full listings stop at this many events, like a capped Google listing.
        public int CapAt { get; set; } = int.MaxValue;

        public void AddCalendar(string calendar, bool owned) => calendars[calendar] = owned;
        public void OthersCanWrite(string calendar) => othersWrite.Add(calendar);
        public void AclError(string calendar, string code) => aclErrors[calendar] = code;
        public void NotFoundOnNextFullRead(string calendar) => notFoundOnFullRead.Add(calendar);

        public Task<IReadOnlyList<MonitoredCalendar>> ListMonitoredCalendarsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MonitoredCalendar>>(calendars.Select(c => new MonitoredCalendar(c.Key, c.Value)).ToList());

        public Task<CalendarSyncPage> SyncEventsAsync(string calendarId, string? syncToken, DateTimeOffset? timeMin, DateTimeOffset? timeMax,
            CancellationToken ct)
        {
            Reads++;
            if (syncToken is not null && expired.Remove(calendarId))
                throw new CalendarException("calendar_sync_token_expired", "Token expirado.");
            if (syncToken is null && notFoundOnFullRead.Remove(calendarId))
                throw new CalendarException("calendar_not_found", "Calendário não encontrado.");
            if (syncToken is not null)
            {
                var changes = Pending(calendarId).ToList();
                Pending(calendarId).Clear();
                return Task.FromResult(new CalendarSyncPage(changes, $"token-{++tokens}"));
            }
            var items = Live(calendarId).Values.OrderBy(e => e.StartAt).ToList();
            Pending(calendarId).Clear();
            if (items.Count > CapAt) return Task.FromResult(new CalendarSyncPage(items.Take(CapAt).ToList(), null, Truncated: true));
            return Task.FromResult(new CalendarSyncPage(items, $"token-{++tokens}"));
        }

        public Task<bool> OthersCanWriteAsync(string calendarId, CancellationToken ct)
        {
            AclReads++;
            if (aclErrors.TryGetValue(calendarId, out var code)) throw new CalendarException(code, "Permissão indisponível.");
            return Task.FromResult(othersWrite.Contains(calendarId));
        }

        // Live state and pending changes move together, as they do in Google.
        public void Set(string calendar, CalendarSyncEvent item)
        {
            if (item.Cancelled) Live(calendar).Remove(item.EventId);
            else Live(calendar)[item.EventId] = item;
            Queue(calendar, item);
        }

        public void Queue(string calendar, CalendarSyncEvent item) => Pending(calendar).Add(item);

        public void ExpireNext(string calendar) => expired.Add(calendar);

        private Dictionary<string, CalendarSyncEvent> Live(string calendar)
        {
            if (!live.TryGetValue(calendar, out var items)) live[calendar] = items = new(StringComparer.Ordinal);
            return items;
        }

        private List<CalendarSyncEvent> Pending(string calendar)
        {
            if (!pending.TryGetValue(calendar, out var items)) pending[calendar] = items = [];
            return items;
        }
    }

    private sealed class FakeOrigins : ICalendarActionOrigins
    {
        public HashSet<string> Aegis { get; } = new(StringComparer.Ordinal);

        public Task<bool> IsAegisChangeAsync(string calendarId, string eventId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
            Task.FromResult(Aegis.Contains(eventId));
    }

    private sealed class FakeEvaluator : ISentinelEvaluator
    {
        public int Calls { get; private set; }

        public Task<SentinelAssessment> AssessCalendarAsync(SentinelObservation observation, IReadOnlyList<SentinelPrior> history,
            DateTimeOffset now, CancellationToken ct, string? sourceKind = null)
        {
            Calls++;
            return Task.FromResult(new SentinelAssessment("notify", "material_change", observation.ThreadKey, observation.Id,
                Summary: observation.Text));
        }

        public Task<SentinelAssessment> AssessAsync(string objective, SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct, string? sourceKind = null) => throw new NotSupportedException();

        public Task<SentinelAssessment> AssessGeneralAsync(SentinelObservation observation, IReadOnlyList<SentinelPrior> history,
            DateTimeOffset now, CancellationToken ct, int? waitedMinutes = null, string? sourceKind = null) => throw new NotSupportedException();
    }
}
