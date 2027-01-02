// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Reminders;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Aegis.Application.Tests;

public sealed class ReminderYearlyAndTimesTests
{
    private static DateTimeOffset At(string value) => DateTimeOffset.Parse(value);
    private static ReminderRecurrenceRule Yearly(string start, int month, int day, int interval = 1) => new() { Frequency = "yearly", StartDate = start, LocalTime = "09:00", Month = month, MonthDay = day, Interval = interval };
    private static ReminderRecurrenceRule Times(int? count = null) => new() { Frequency = "daily", StartDate = "2027-01-01", LocalTime = "08:00", MoreTimes = ["20:00", "14:00"], Count = count };
    private static List<RecurrenceInstant> Walk(ReminderRecurrenceRule rule, string from, int take)
    {
        var all = new List<RecurrenceInstant>(); var after = At(from);
        while (all.Count < take && ReminderCalendar.Next(rule, "UTC", after) is { } next) { all.Add(next); after = next.DueAt; }
        return all;
    }
    [Theory]
    [InlineData("daily", null, null)]
    [InlineData("weekly", new[] { 1, 3 }, null)]
    [InlineData("monthly", null, 15)]
    public void PlainRulesSerializeWithoutTheNamesThe010ImageRejects(string frequency, int[]? weekdays, int? monthDay)
    {
        var rule = new ReminderRecurrenceRule { Frequency = frequency, StartDate = "2027-01-01", Weekdays = weekdays, MonthDay = monthDay, MoreTimes = [] };
        rule.Validate();
        var json = System.Text.Json.JsonSerializer.Serialize(rule, ReminderRecurrenceRule.JsonOptions);
        Assert.DoesNotContain("month\"", json); Assert.DoesNotContain("moreTimes", json);
        Assert.Equal(json, System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonSerializer.Deserialize<ReminderRecurrenceRule>(json, ReminderRecurrenceRule.JsonOptions), ReminderRecurrenceRule.JsonOptions));
        var series = new ReminderSeries("x", "UTC", rule, null, DateTimeOffset.UtcNow);
        Assert.DoesNotContain("moreTimes", series.RuleJson); Assert.Null(series.Rule().MoreTimes);
    }
    [Fact] public void YearlyAndMoreTimesStillRoundTripWhenUsed()
    {
        var rule = Yearly("2027-01-01", 3, 12) with { MoreTimes = ["20:00"] };
        var back = System.Text.Json.JsonSerializer.Deserialize<ReminderRecurrenceRule>(System.Text.Json.JsonSerializer.Serialize(rule, ReminderRecurrenceRule.JsonOptions), ReminderRecurrenceRule.JsonOptions)!;
        Assert.Equal(3, back.Month); Assert.Equal(["20:00"], back.MoreTimes);
    }
    [Fact] public void YearlyRingsOnTheSameDayEveryYearAndCountsTheYears()
    {
        var items = Walk(Yearly("2027-01-01", 3, 12), "2027-01-01T00:00Z", 3);
        Assert.Equal(new[] { "2027-03-12T09:00Z", "2028-03-12T09:00Z", "2029-03-12T09:00Z" }.Select(At), items.Select(i => i.DueAt));
        Assert.Equal(new[] { 1, 2, 3 }, items.Select(i => i.Ordinal));
        Assert.Equal("2028-03-12T09:00", items[1].LocalKey);
    }
    [Fact] public void YearlyStartedAfterTheDateWaitsForNextYearAndCountsFromOne()
    {
        var first = ReminderCalendar.Next(Yearly("2027-04-01", 3, 12), "UTC", At("2027-01-01T00:00Z"))!;
        Assert.Equal(At("2028-03-12T09:00Z"), first.DueAt); Assert.Equal(1, first.Ordinal);
    }
    [Fact] public void YearlyFeb29SkipsCommonYearsLikeDay31SkipsShortMonths()
    {
        var items = Walk(Yearly("2027-01-01", 2, 29), "2027-01-01T00:00Z", 2);
        Assert.Equal(new[] { "2028-02-29T09:00Z", "2032-02-29T09:00Z" }.Select(At), items.Select(i => i.DueAt));
        Assert.Equal(new[] { 1, 2 }, items.Select(i => i.Ordinal));
    }
    [Fact] public void YearlyEveryTwoYearsSkipsTheOddOnes()
    {
        var items = Walk(Yearly("2027-01-01", 3, 12, interval: 2), "2027-01-01T00:00Z", 3);
        Assert.Equal(new[] { "2027-03-12T09:00Z", "2029-03-12T09:00Z", "2031-03-12T09:00Z" }.Select(At), items.Select(i => i.DueAt));
        Assert.Equal(new[] { 1, 2, 3 }, items.Select(i => i.Ordinal));
    }
    [Fact] public void YearlyCountEndsTheSeries()
    {
        var rule = Yearly("2027-01-01", 3, 12) with { Count = 2 };
        Assert.Equal(2, Walk(rule, "2027-01-01T00:00Z", 5).Count);
    }
    [Fact] public void SeveralTimesRingOnceEachInClockOrderAndCountRings()
    {
        var items = Walk(Times(), "2027-01-01T00:00Z", 4);
        Assert.Equal(new[] { "2027-01-01T08:00Z", "2027-01-01T14:00Z", "2027-01-01T20:00Z", "2027-01-02T08:00Z" }.Select(At), items.Select(i => i.DueAt));
        Assert.Equal(new[] { 1, 2, 3, 4 }, items.Select(i => i.Ordinal));
        Assert.Equal("2027-01-01T14:00", items[1].LocalKey);
    }
    [Fact] public void CountCountsRingsNotDays() => Assert.Equal(new[] { 1, 2, 3, 4 }, Walk(Times(count: 4), "2027-01-01T00:00Z", 9).Select(i => i.Ordinal));
    [Fact] public void SeveralTimesWorkOnAWeeklyRuleToo()
    {
        var rule = new ReminderRecurrenceRule { Frequency = "weekly", StartDate = "2027-01-04", LocalTime = "08:00", Weekdays = [1], MoreTimes = ["09:00"] };
        var items = Walk(rule, "2027-01-01T00:00Z", 3);
        Assert.Equal(new[] { "2027-01-04T08:00Z", "2027-01-04T09:00Z", "2027-01-11T08:00Z" }.Select(At), items.Select(i => i.DueAt));
        Assert.Equal(new[] { 1, 2, 3 }, items.Select(i => i.Ordinal));
    }
    [Fact] public void SeveralTimesFollowTheSeriesZoneAndItsDaylightChange()
    {
        var rule = new ReminderRecurrenceRule { Frequency = "daily", StartDate = "2027-03-13", LocalTime = "08:00", MoreTimes = ["02:30"] };
        var items = new List<RecurrenceInstant>(); var after = At("2027-03-13T00:00Z");
        while (items.Count < 4 && ReminderCalendar.Next(rule, "America/New_York", after) is { } n) { items.Add(n); after = n.DueAt; }
        // 13 Mar is EST (UTC-5); 14 Mar 02:30 does not exist and moves to 03:00 EDT (UTC-4), 08:00 is then UTC-4.
        Assert.Equal(new[] { "2027-03-13T07:30Z", "2027-03-13T13:00Z", "2027-03-14T07:00Z", "2027-03-14T12:00Z" }.Select(At), items.Select(i => i.DueAt));
        Assert.Equal(new[] { 1, 2, 3, 4 }, items.Select(i => i.Ordinal));
    }
    [Fact] public void YearlyUsesTheSeriesZoneDate() =>
        Assert.Equal(At("2028-03-12T12:00Z"), ReminderCalendar.Next(Yearly("2027-01-01", 3, 12) with { LocalTime = "09:00" }, "America/Sao_Paulo", At("2027-06-01T00:00Z"))!.DueAt);
    [Theory]
    [InlineData("yearly", null, 12, null)]
    [InlineData("yearly", 2, 30, null)]
    [InlineData("yearly", 13, 1, null)]
    [InlineData("daily", 3, null, null)]
    [InlineData("daily", null, null, "08:00")]
    [InlineData("daily", null, null, "12:00,12:00")]
    [InlineData("daily", null, null, "10:00,11:00,12:00,13:00,14:00,15:00")]
    [InlineData("daily", null, null, "9am")]
    public void InvalidYearlyAndTimeListsAreRefused(string frequency, int? month, int? monthDay, string? more)
    {
        var rule = new ReminderRecurrenceRule { Frequency = frequency, StartDate = "2027-01-01", LocalTime = "08:00", Month = month, MonthDay = monthDay, MoreTimes = more?.Split(',') };
        Assert.Throws<ArgumentException>(rule.Validate);
    }
    [Fact] public void Feb29RefusedWhenTheChosenYearsNeverHaveIt()
    {
        // 2027 + 2k is always odd: the series would never ring.
        Assert.Throws<ArgumentException>(Yearly("2027-01-01", 2, 29, interval: 2).Validate);
        Yearly("2028-01-01", 2, 29, interval: 2).Validate(); Yearly("2027-01-01", 2, 29, interval: 1).Validate();
    }
    [Fact] public void TheRuleRoundTripsThroughTheStoredJson()
    {
        var series = new ReminderSeries("remédio", "UTC", Times(), null, At("2027-01-01T00:00Z"));
        Assert.Equal(new[] { "20:00", "14:00" }, series.Rule().MoreTimes);
        Assert.Equal(At("2027-01-01T08:00Z"), series.Next(At("2027-01-01T00:00Z"))!.DueAt);
    }
    private static AegisDbContext Db(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("AEGIS_REMINDER_TEST_DATABASE") + ";Search Path=" + schema,
            o => o.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);
    // The 08:00 ring is created at 08:00 (clock 6 h back), then the day reaches 14:00 with it rung; the series is then changed to `changed`.
    private static async Task<DateTimeOffset?> NextAfterEditAt14(ReminderRecurrenceRule changed)
    {
        var schema = "series_times_" + Guid.NewGuid().ToString("N"); await using var setup = Db(schema); var clock = new ReminderTests.TestClock();
        try
        {
            await setup.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\""); await setup.Database.MigrateAsync();
            clock.Advance(TimeSpan.FromHours(-6));
            var series = new ReminderSeries("remédio", "UTC", new() { StartDate = "2026-09-27", LocalTime = "08:00" }, null, clock.GetUtcNow());
            await new ReminderSeriesStore(setup, clock).AddAsync(series, default); clock.Advance(TimeSpan.FromHours(6));
            await setup.Database.ExecuteSqlRawAsync("UPDATE reminders SET \"TriggeredAt\" = now()");
            await using (var edit = Db(schema))
                await new ReminderSeriesStore(edit, clock).ChangeAsync(series.Id, series.Revision, "update", null, changed, null, default);
            await using var check = Db(schema); await new ReminderSeriesStore(check, clock).MaterializePendingAsync(default);
            return (await check.Reminders.Where(r => r.Status == ReminderStatus.Scheduled && r.TriggeredAt == null).OrderBy(r => r.DueAtUtc).FirstOrDefaultAsync())?.DueAtUtc;
        }
        finally { await setup.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS \"" + schema + "\" CASCADE"); }
    }
    [ReminderPostgresTests.PostgresFact]
    public async Task EveryTimeOfADayMaterializesEvenAfterAnEarlierOneRang() =>
        Assert.Equal(DateTimeOffset.Parse("2026-09-27T14:00Z"), await NextAfterEditAt14(new() { StartDate = "2026-09-27", LocalTime = "08:00", MoreTimes = ["14:00", "20:00"] }));
    [ReminderPostgresTests.PostgresFact]
    public async Task OneTimeSeriesMovedAfterItRangDoesNotRingAgainTheSameDay() =>
        Assert.Equal(DateTimeOffset.Parse("2026-09-28T15:00Z"), await NextAfterEditAt14(new() { StartDate = "2026-09-27", LocalTime = "15:00" }));
}
