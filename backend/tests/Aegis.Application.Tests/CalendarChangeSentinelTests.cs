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

    private static CalendarSyncEvent Event(DateTimeOffset now, string id, double hours, string title = "Reunião", bool self = false) =>
        new(id, false, self, now.AddHours(hours), now.AddHours(hours + 1), false, title, null, now.AddMinutes(-30));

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

        public int Reads { get; private set; }

        public Task<IReadOnlyList<string>> ListMonitoredCalendarIdsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(["work"]);

        public Task<CalendarSyncPage> SyncEventsAsync(string calendarId, string? syncToken, DateTimeOffset? timeMin, CancellationToken ct)
        {
            Reads++;
            if (syncToken is not null && expired.Remove(calendarId))
                throw new CalendarException("calendar_sync_token_expired", "Token expirado.");
            var items = syncToken is null
                ? (Live(calendarId).Values.ToList())
                : Pending(calendarId).ToList();
            Pending(calendarId).Clear();
            return Task.FromResult(new CalendarSyncPage(items, $"token-{++tokens}"));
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
            DateTimeOffset now, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new SentinelAssessment("notify", "material_change", observation.ThreadKey, observation.Id,
                Summary: observation.Text));
        }

        public Task<SentinelAssessment> AssessAsync(string objective, SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();

        public Task<SentinelAssessment> AssessGeneralAsync(SentinelObservation observation, IReadOnlyList<SentinelPrior> history,
            DateTimeOffset now, CancellationToken ct, int? waitedMinutes = null) => throw new NotSupportedException();
    }
}
