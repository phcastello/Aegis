// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Places;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Aegis.Infrastructure.Sentinels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

// Invented places with neutral coordinates only: no owner location appears here.
public sealed class WeatherAlertSentinelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private const double HouseLat = -15.79;
    private const double HouseLon = -47.88;
    private const double MetersPerLatitudeDegree = 110574;

    [Fact]
    public async Task RedAlertWithOwnerInsideAreaOutsideHouseNotifiesOnceAndCitesINMET()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon);
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));

        await f.PollAsync();
        var notified = Assert.Single(await Decisions(f, id), d => d.Outcome == "notified");
        Assert.Equal("official_alert", notified.Reason);
        Assert.Equal(WeatherAlertSource.SourceKind, notified.Source);
        Assert.Equal("https://avisos.inmet.gov.br/", notified.ReferenceUrl);
        var message = await f.Db.ChatMessages.SingleAsync(m => m.Id == notified.MessageId);
        Assert.Contains("Chuvas intensas", message.Content);
        Assert.Contains("INMET", message.Content);
        Assert.Contains("Risco: Alagamentos e deslizamentos", message.Content);

        f.Clock.Advance(TimeSpan.FromMinutes(60));
        await f.PollAsync();
        Assert.Single(await Decisions(f, id), d => d.Outcome == "notified");
    }

    [Fact]
    public async Task OrangeIsRecordedAsBelowSeverityAndYellowLeavesNoRecord()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon);
        var box = Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01));
        f.Feed.Body = Feed(Alert(1, 7, box), Alert(2, 6, box));

        await f.PollAsync();
        var history = await Decisions(f, id);
        Assert.Empty(history.Where(d => d.Outcome == "notified"));
        Assert.Equal("below_severity", Assert.Single(history, d => d.Outcome == "silent" && d.Reason == "below_severity").Reason);
        // Yellow leaves no record: the only decision is the orange one.
        Assert.Single(history);
    }

    [Fact]
    public async Task OrangeSeenOnlyByAFreshFixOrByNoHouseIsNeverANotice()
    {
        var box = Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01));
        // Stale stored fix: the refreshed fix inside the orange area and outside the house must not notify.
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + 1.5, HouseLon, age: 2000); // stale and far from the orange area
        f.Feed.Body = Feed(Alert(1, 7, box), Alert(2, 8, Polygon(Box(HouseLat + 1, HouseLon + 1, HouseLat + 1.02, HouseLon + 1.02))));
        f.Places.NextFixes.Enqueue(Fix(HouseLat + Lat(1000), HouseLon));
        await f.PollAsync();
        Assert.Empty((await Decisions(f, id)).Where(d => d.Outcome == "notified"));

        // No houses: the last stored fix inside the orange area still records below_severity.
        await using var g = new Fixture();
        var gid = await g.CreateAsync();
        g.Places.Latest = Fix(HouseLat, HouseLon);
        g.Feed.Body = Feed(Alert(1, 7, box));
        await g.PollAsync();
        Assert.Single(await Decisions(g, gid), d => d.Outcome == "silent" && d.Reason == "below_severity");
    }

    [Fact]
    public async Task OwnerOutsideAreaIsFinalEvenIfHeArrivesInsideLater()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));
        f.Places.Latest = Fix(HouseLat + Lat(5000), HouseLon);
        await f.PollAsync();
        Assert.Single(await Decisions(f, id), d => d.Reason == "outside_area");
        Assert.Empty((await Decisions(f, id)).Where(d => d.Outcome == "notified"));

        f.Clock.Advance(TimeSpan.FromMinutes(60));
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon);
        await f.PollAsync();
        Assert.Empty((await Decisions(f, id)).Where(d => d.Outcome == "notified"));
    }

    [Fact]
    public async Task StaleFixWithThreeFailedRefreshesIsRetriedNextRoundUntilKnown()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon, age: 2000);
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));

        await f.PollAsync();
        Assert.Equal(3, f.Places.RefreshCalls);
        Assert.Empty((await Decisions(f, id)).Where(d => d.Outcome == "notified"));
        Assert.Equal("location_unavailable", (await f.Service.ListAsync(default)).Single().LastRound?.Reason);

        f.Clock.Advance(TimeSpan.FromMinutes(60));
        f.Places.NextFixes.Enqueue(Fix(HouseLat + Lat(1000), HouseLon));
        await f.PollAsync();
        Assert.Single(await Decisions(f, id), d => d.Outcome == "notified");
    }

    [Fact]
    public async Task FixWithAccuracyOver200MetresCountsAsUnknown()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon, accuracy: 500);
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));

        await f.PollAsync();
        Assert.Equal(3, f.Places.RefreshCalls);
        Assert.Empty((await Decisions(f, id)).Where(d => d.Outcome == "notified"));
    }

    [Fact]
    public async Task SameAlertInTodayAndFutureSectionsMakesOneDecision()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon);
        var alert = Alert(7, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01)));
        f.Feed.Body = JsonSerializer.Serialize(new { hoje = new[] { alert }, futuro = new[] { alert } });

        await f.PollAsync();
        Assert.Single(await Decisions(f, id), d => d.Outcome == "notified");
    }

    [Fact]
    public async Task TwoWeatherSentinelsForTheSameAlertNotifyOnce()
    {
        await using var f = new Fixture();
        var first = await f.CreateAsync();
        var second = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon);
        f.Feed.Body = Feed(Alert(9, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));

        await f.PollAsync();
        await f.PollAsync();

        var notices = (await Decisions(f, first)).Concat(await Decisions(f, second)).Where(d => d.Outcome == "notified").ToList();
        Assert.Single(notices);
        var silent = Assert.Single((await Decisions(f, first)).Concat(await Decisions(f, second)), d => d.Outcome == "silent");
        Assert.Equal("duplicate_alert", silent.Reason);
    }

    [Fact]
    public async Task TwoWeatherSentinelsNotifyDifferentAlertsSeparately()
    {
        await using var f = new Fixture();
        var first = await f.CreateAsync();
        var second = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon);
        var box = Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01);
        f.Feed.Body = Feed(Alert(10, 8, Polygon(box)), Alert(11, 8, Polygon(box)));

        await f.PollAsync();
        await f.PollAsync();

        var notices = (await Decisions(f, first)).Concat(await Decisions(f, second)).Where(d => d.Outcome == "notified").ToList();
        Assert.Equal(2, notices.Count);

    }

    [Fact]
    public async Task OwnerInsideOneOfTwoHousesInsideTheAreaStaysSilent()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon), House("Casa B", HouseLat + Lat(3000), HouseLon)];
        f.Places.Latest = Fix(HouseLat, HouseLon);
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.05, HouseLon + 0.01))));

        await f.PollAsync();
        Assert.Empty((await Decisions(f, id)).Where(d => d.Outcome == "notified"));
        Assert.Equal("inside_house", (await f.Service.ListAsync(default)).Single().LastRound?.Reason);
    }

    [Fact]
    public async Task ZeroHousesNotifiesWhenOwnerIsInsideTheAreaAndFeedErrorsAreRecorded()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Latest = Fix(HouseLat, HouseLon);
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));
        await f.PollAsync();
        Assert.Single(await Decisions(f, id), d => d.Outcome == "notified");

        f.Feed.Error = new HttpRequestException("indisponível");
        f.Clock.Advance(TimeSpan.FromMinutes(60));
        await f.PollAsync();
        Assert.Equal("source_unavailable", (await f.Service.ListAsync(default)).Single().LastRound?.Reason);
    }

    [Fact]
    public async Task ExpiredAlertsAreIgnoredAndMultiPolygonsAreParsed()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon);
        var expired = Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01)), fim: "2026-12-02 09:00");
        var multi = new
        {
            type = "MultiPolygon",
            // The first polygon is far away: only parsing every polygon of the MultiPolygon finds the owner inside.
            coordinates = new[]
            {
                new[] { Box(HouseLat + 1, HouseLon + 1, HouseLat + 1.02, HouseLon + 1.02) },
                new[] { Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01) },
            },
        };
        // INMET times are Sao Paulo local: 10:00 is still ahead of now (09:00 local), but would be past if read as UTC.
        f.Feed.Body = Feed(expired, Alert(2, 8, multi, fim: "2026-12-02 10:00"));

        await f.PollAsync();
        var decisions = await Decisions(f, id);
        Assert.Single(decisions, d => d.Outcome == "notified");
        Assert.DoesNotContain(decisions, d => d.Reason == "below_severity");
    }

    [Fact]
    public async Task OrangeOverHouseRechecksIn30MinutesAndIsNotLaterThanTheInterval()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon);
        f.Feed.Body = Feed(Alert(1, 7, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));
        await f.PollAsync();
        Assert.Equal(Now.AddMinutes(30), (await f.Db.Sentinels.SingleAsync(s => s.Id == id)).NextRunAt);
        // A 10-minute interval is sooner than the 30-minute hint, so the interval stays.
        var sooner = await f.CreateAsync(10);
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        await f.PollAsync();
        Assert.Equal(Now.AddMinutes(11), (await f.Db.Sentinels.SingleAsync(s => s.Id == sooner)).NextRunAt);
    }

    [Fact]
    public async Task RedNearHouseWithoutLocationRechecksIn15Minutes()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon, age: 2000);
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));
        await f.PollAsync();
        Assert.Equal(Now.AddMinutes(15), (await f.Db.Sentinels.SingleAsync(s => s.Id == id)).NextRunAt);
    }

    [Fact]
    public async Task NoAlertsKeepTheIntervalAndDefaultWeatherIntervalIs180()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon);
        await f.PollAsync();
        Assert.Equal(Now.AddMinutes(60), (await f.Db.Sentinels.SingleAsync(s => s.Id == id)).NextRunAt);
        var defaulted = await f.CreateAsync(null);
        Assert.Equal(180, (await f.Db.Sentinels.SingleAsync(s => s.Id == defaulted)).IntervalMinutes);
    }

    [Fact]
    public async Task FixInsideTheHouseStaysSilentRechecksIn30MinutesAndNotifiesOnceOutside()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat, HouseLon);
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));

        await f.PollAsync();
        Assert.Empty(await Decisions(f, id));
        Assert.Equal("inside_house", (await f.Service.ListAsync(default)).Single().LastRound?.Reason);
        Assert.Equal(Now.AddMinutes(30), (await f.Db.Sentinels.SingleAsync(s => s.Id == id)).NextRunAt);

        f.Clock.Advance(TimeSpan.FromMinutes(30));
        // Still inside the alert area (about 0.8 km north), but outside the house circle now.
        f.Places.Latest = Fix(HouseLat + Lat(800), HouseLon, age: 30, at: Now.AddMinutes(30));
        await f.PollAsync();
        Assert.Single(await Decisions(f, id), d => d.Outcome == "notified");
    }

    [Fact]
    public async Task FixOnTheEdgeOfTheHouseIsUncertainAndCountsAsUnknown()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        f.Places.Latest = Fix(HouseLat + Lat(50), HouseLon);
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));

        await f.PollAsync();
        Assert.Empty(await Decisions(f, id));
        Assert.Equal("location_unavailable", (await f.Service.ListAsync(default)).Single().LastRound?.Reason);
        Assert.Equal(Now.AddMinutes(15), (await f.Db.Sentinels.SingleAsync(s => s.Id == id)).NextRunAt);
    }

    [Fact]
    public async Task DecidedRedAlertDoesNotRequestLocationAgain()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Latest = Fix(HouseLat + Lat(5000), HouseLon);
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));
        await f.PollAsync();
        Assert.Single(await Decisions(f, id), d => d.Reason == "outside_area");

        // The alert is final: a stale stored fix must not start a refresh, and no early recheck is set.
        f.Clock.Advance(TimeSpan.FromMinutes(60));
        f.Places.Latest = Fix(HouseLat, HouseLon, age: 2000);
        await f.PollAsync();
        Assert.Equal(0, f.Places.RefreshCalls);
        Assert.Equal(Now.AddMinutes(120), (await f.Db.Sentinels.SingleAsync(s => s.Id == id)).NextRunAt);
    }

    [Fact]
    public async Task RedAlertThatStartsLaterWaitsForItsStartBeforeOutsideAreaIsFinal()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        // Starts at 10:00 Sao Paulo, which is 13:00 UTC: an hour after Now, and before the 3-hour interval.
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01)), inicio: "2026-12-02 10:00"));
        f.Places.Latest = Fix(HouseLat + Lat(5000), HouseLon);
        await f.PollAsync();
        Assert.Empty(await Decisions(f, id));
        Assert.Equal(Now.AddHours(1), (await f.Db.Sentinels.SingleAsync(s => s.Id == id)).NextRunAt);

        f.Clock.Advance(TimeSpan.FromHours(1));
        await f.PollAsync();
        Assert.Single(await Decisions(f, id), d => d.Reason == "outside_area");
    }

    [Fact]
    public async Task RedAlertWithUnreadableAreaIsLoggedByIdOnly()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Latest = Fix(HouseLat, HouseLon);
        f.Feed.Body = Feed(Alert(77, 8, new { type = "Polygon" }));
        await f.PollAsync();
        Assert.Empty(await Decisions(f, id));
        var warning = Assert.Single(f.Log.Warnings);
        Assert.Contains("77", warning);
        Assert.DoesNotContain("-15", warning);
    }

    [Fact]
    public async Task StoredFixWithoutSourceIsTreatedAsNoFix()
    {
        await using var f = new Fixture();
        var id = await f.CreateAsync();
        f.Places.Houses = [House("Casa A", HouseLat, HouseLon)];
        // A profile with missing coordinates has an empty Source; its 0 coordinates must not be used as a fix.
        f.Places.Latest = Fix(HouseLat + Lat(1000), HouseLon, source: "");
        f.Feed.Body = Feed(Alert(1, 8, Polygon(Box(HouseLat - 0.01, HouseLon - 0.01, HouseLat + 0.01, HouseLon + 0.01))));
        await f.PollAsync();
        Assert.Equal(3, f.Places.RefreshCalls);
        Assert.Empty((await Decisions(f, id)).Where(d => d.Outcome == "notified"));
    }

    private static PlaceView House(string name, double latitude, double longitude) =>
        new(Guid.NewGuid(), name, "property", null, 1, [new PlaceCircle(Guid.NewGuid(), latitude, longitude, 50)], []);

    private static LocationObservationView Fix(double latitude, double longitude, double accuracy = 20, double age = 30, DateTimeOffset? at = null,
        string source = "fused") =>
        new(Guid.NewGuid(), latitude, longitude, accuracy, (at ?? Now).AddSeconds(-age), at ?? Now, source, null, age);

    private static double Lat(double meters) => meters / MetersPerLatitudeDegree;

    private static double[][] Box(double south, double west, double north, double east) =>
        [[west, south], [east, south], [east, north], [west, north]];

    private static object Polygon(double[][] ring) => new { type = "Polygon", coordinates = new[] { ring } };

    private static object Alert(int id, int level, object polygon, string fim = "2026-12-02 20:00", string inicio = "2026-12-02 08:00") => new
    {
        id, id_severidade = level, inicio, fim, descricao = "Chuvas intensas",
        riscos = new[] { "", "Alagamentos e deslizamentos. Evite áreas de risco." }, poligono = JsonSerializer.Serialize(polygon),
    };

    private static string Feed(params object[] hoje) => JsonSerializer.Serialize(new { hoje, futuro = Array.Empty<object>() });

    private static async Task<List<SentinelHistoryItem>> Decisions(Fixture f, Guid id) =>
        (await f.Service.HistoryAsync(id, 50, default)).Where(item => item.Outcome is not ("round_selected" or "round_silent")).ToList();

    private sealed class Fixture : IAsyncDisposable
    {
        public AegisDbContext Db { get; } = new(new DbContextOptionsBuilder<AegisDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public TestClock Clock { get; } = new();
        public FakeFeed Feed { get; } = new();
        public FakePlaces Places { get; } = new();
        public WarningLog Log { get; } = new();
        public SentinelService Service { get; }
        public SentinelProcessor Processor { get; }

        public Fixture()
        {
            var transactions = new ReminderInterventionStore(Db, Clock);
            ISentinelSource[] sources = [new WeatherAlertSource(Feed, Places, Options.Create(new LocationContextOptions()), Clock, Log)];
            Service = new(Db, transactions, sources, Clock);
            Processor = new(Db, transactions, sources, new NoModelEvaluator(), Clock);
        }

        public async Task<Guid> CreateAsync(int? intervalMinutes = 60)
        {
            var conversation = new Conversation("Alertas");
            Db.Conversations.Add(conversation);
            await Db.SaveChangesAsync();
            return (await Service.CreateAsync(conversation.Id, "Alertas do INMET nas casas", ["weather_alert"], intervalMinutes, default)).Id;
        }

        public async Task PollAsync()
        {
            await Processor.ProcessNextAsync(default);
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private sealed class WarningLog : ILogger<WeatherAlertSource>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = Now;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class FakeFeed : IWeatherAlertFeed
    {
        public string Body { get; set; } = "{\"hoje\":[],\"futuro\":[]}";
        public Exception? Error { get; set; }

        public Task<string> ReadAsync(CancellationToken ct)
        {
            if (Error is not null) throw Error;
            return Task.FromResult(Body);
        }
    }

    private sealed class FakePlaces : IPlaceService
    {
        public List<PlaceView> Houses { get; set; } = [];
        public LocationObservationView? Latest { get; set; }
        public Queue<LocationObservationView> NextFixes { get; } = new();
        public int RefreshCalls { get; private set; }

        public Task<IReadOnlyList<PlaceView>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlaceView>>(Houses);
        public Task<LocationSettingsView> SettingsAsync(CancellationToken ct = default) =>
            Task.FromResult(new LocationSettingsView(null, [], Latest));
        public Task<object> RefreshAsync(CancellationToken ct = default)
        {
            RefreshCalls++;
            if (NextFixes.TryDequeue(out var fix)) Latest = fix;
            return Task.FromResult<object>(new LocationRefreshView("pending", Latest));
        }

        public Task<PlaceView> SaveAsync(Guid? id, PlaceWrite request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, int expectedRevision, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocationSettingsView> ConfigureAsync(LocationSettingsWrite request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ObserveAsync(Guid actor, LocationObservationWrite request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PlaceResolution> ResolveAsync(string reference, bool allCandidates, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<object> RequestGeofenceSyncAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GeographicRuleView>> RulesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeographicRuleView> SaveRuleAsync(Guid? id, GeographicRuleWrite request, Guid? conversationId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeographicRuleView> ActOnRuleAsync(Guid id, int revision, string action, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<object> ManifestAsync(Guid actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<object> ConfirmAsync(Guid actor, GeographicSyncWrite request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<object> EventAsync(Guid actor, GeographicEventWrite request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RememberAsync(Guid conversationId, string scope, IEnumerable<Guid> ids, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RequireObservedAsync(Guid conversationId, string scope, IEnumerable<Guid> ids, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoModelEvaluator : ISentinelEvaluator
    {
        public Task<SentinelAssessment> AssessAsync(string objective, SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct, string? sourceKind = null) => throw new NotSupportedException();

        public Task<SentinelAssessment> AssessGeneralAsync(SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct, int? waitedMinutes = null, string? sourceKind = null) =>
            throw new NotSupportedException();

        public Task<SentinelAssessment> AssessCalendarAsync(SentinelObservation observation,
            IReadOnlyList<SentinelPrior> history, DateTimeOffset now, CancellationToken ct, string? sourceKind = null) => throw new NotSupportedException();
    }
}
