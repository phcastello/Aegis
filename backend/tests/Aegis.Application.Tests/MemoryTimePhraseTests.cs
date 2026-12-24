// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Xunit;

namespace Aegis.Application.Tests;

// Fictional data only. Clock: 2027-02-10 09:00 in Brasilia (UTC-3). Local midnights are 03:00Z.
public sealed class MemoryTimePhraseTests
{
    private static readonly DateTimeOffset Now = new(2027, 2, 10, 12, 0, 0, TimeSpan.Zero);

    private static MemoryRecord Actual(DateTimeOffset? from, DateTimeOffset? until, MemoryTimePrecision precision = MemoryTimePrecision.Exact, string? timeText = null) =>
        new("Fato de teste.", from, until, Now.AddYears(-1), new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, timeText, precision));

    private static MemoryRecord Planned(DateTimeOffset? from, DateTimeOffset? until, MemoryTimePrecision precision = MemoryTimePrecision.Exact, string? timeText = null) =>
        new("Plano de teste.", from, until, Now.AddYears(-1), new MemoryClaimAttributes(MemoryMode.Intended, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, timeText, precision));

    private static string Model(MemoryRecord record, MemoryClaimEffect? outcome = null) => MemoryTimePhrase.ForModel(record, Now, outcome);
    private static string Map(MemoryRecord record, MemoryClaimEffect? outcome = null) => MemoryTimePhrase.ForMap(record, Now, outcome);

    [Fact]
    public void PastStartAndEndReadAsAPeriodWithAnInclusiveLastDay()
    {
        var record = Actual(new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero));
        Assert.Equal("de 2026-11-01 a 2026-11-30", Model(record));
        Assert.Equal("Aconteceu de 1 nov 2026 a 30 nov 2026", Map(record));
    }

    [Fact]
    public void SameDayReadsAsOneDay()
    {
        var record = Actual(new DateTimeOffset(2026, 11, 5, 13, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 5, 20, 0, 0, TimeSpan.Zero));
        Assert.Equal("em 2026-11-05", Model(record));
    }

    [Fact]
    public void PastEndWithoutStartReadsAsUntilTheLastDayThatHeld()
    {
        var record = Actual(null, new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero));
        Assert.Equal("até 2026-10-31", Model(record));
        Assert.Equal("Até 31 out 2026", Map(record));
    }

    [Fact]
    public void PastStartWithoutEndReadsAsSince()
    {
        Assert.Equal("desde 2025-09-01", Model(Actual(new DateTimeOffset(2025, 9, 1, 3, 0, 0, TimeSpan.Zero), null)));
        Assert.Equal("Desde 1 set 2025", Map(Actual(new DateTimeOffset(2025, 9, 1, 3, 0, 0, TimeSpan.Zero), null)));
    }

    [Fact]
    public void PastStartWithFutureEndReadsAsSinceAndUntil()
    {
        var record = Actual(new DateTimeOffset(2025, 9, 1, 3, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 1, 3, 0, 0, TimeSpan.Zero));
        Assert.Equal("desde 2025-09-01, até 2027-05-31", Model(record));
    }

    [Fact]
    public void FutureStartReadsAsForecastNeverAsDone()
    {
        var record = Actual(new DateTimeOffset(2027, 3, 1, 3, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 4, 1, 3, 0, 0, TimeSpan.Zero));
        Assert.Equal("previsto a partir de 2027-03-01, até 2027-03-31", Model(record));
        Assert.DoesNotContain("Aconteceu", Map(record));
    }

    [Fact]
    public void TimeTextIsSaidAsWritten()
    {
        var record = Actual(null, null, MemoryTimePrecision.Approximate, "começo de 2026");
        Assert.Equal("tempo: começo de 2026", Model(record));
        Assert.Equal("Quando: começo de 2026", Map(record));
    }

    [Fact]
    public void ApproximateDatesShowMonthAndYearOnly()
    {
        var record = Planned(new DateTimeOffset(2028, 3, 1, 3, 0, 0, TimeSpan.Zero), null, MemoryTimePrecision.Approximate);
        Assert.Equal("planejado; previsto a partir de março de 2028", Model(record));
    }

    [Fact]
    public void OpenPlanWithAPassedDateSaysItIsNotConfirmed()
    {
        var record = Planned(new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 2, 1, 3, 0, 0, TimeSpan.Zero));
        var phrase = Model(record);
        Assert.StartsWith("planejado; previsto de 2026-12-01 a 2027-01-31; ", phrase);
        Assert.Contains("a data passou e não há confirmação do que aconteceu", phrase);
        Assert.DoesNotContain("realizado", phrase);
        Assert.StartsWith("Realização ainda não confirmada · previsto de 1 dez 2026 a 31 jan 2027", Map(record));
    }

    [Fact]
    public void OpenPlanWithOnlyATextSaysWhatWasSaid()
    {
        var record = Planned(null, null, MemoryTimePrecision.Approximate, "começo de 2027");
        Assert.Equal("planejado; previsto para começo de 2027", Model(record));
        Assert.Equal("Previsto: começo de 2027", Map(record));
    }

    [Fact]
    public void PostponedPlanStaysOpenAndSaysSo()
    {
        var record = Planned(null, null, MemoryTimePrecision.Approximate, "começo de 2027");
        Assert.Equal("planejado; previsto para começo de 2027; adiado", Model(record, MemoryClaimEffect.Postpones));
        Assert.Equal("Previsto: começo de 2027 · adiado", Map(record, MemoryClaimEffect.Postpones));
    }

    [Fact]
    public void RealizedExactPlanNeverGivesThePlannedDayAsTheDayItHappened()
    {
        var record = Planned(new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero));
        Assert.Equal("realizado; data do fato desconhecida", Model(record, MemoryClaimEffect.Realizes));
        Assert.Equal("Realizado", Map(record, MemoryClaimEffect.Realizes));
    }

    [Fact]
    public void RealizedPlanWithoutExactDateSaysTheDateIsUnknown()
    {
        var record = Planned(new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero), null, MemoryTimePrecision.Unknown);
        Assert.Equal("realizado; data do fato desconhecida", Model(record, MemoryClaimEffect.Realizes));
        Assert.Equal("Realizado", Map(record, MemoryClaimEffect.Realizes));
    }

    [Fact]
    public void AnApproximateMonthIsSaidOnce()
    {
        var record = Planned(new DateTimeOffset(2028, 3, 1, 3, 0, 0, TimeSpan.Zero), new DateTimeOffset(2028, 4, 1, 3, 0, 0, TimeSpan.Zero), MemoryTimePrecision.Approximate);
        Assert.Equal("planejado; previsto em março de 2028", Model(record, null));
    }

    [Fact]
    public void OtherEndingsReadAsTheyEnded()
    {
        var record = Planned(null, null, MemoryTimePrecision.Unknown);
        Assert.Equal("realizado de outro jeito", Model(record, MemoryClaimEffect.RealizesOtherWay));
        Assert.Equal("cancelado", Model(record, MemoryClaimEffect.Abandons));
        Assert.Equal("substituído por outro plano", Model(record, MemoryClaimEffect.Replaces));
    }

    [Fact]
    public void LegacyRecordWithoutModeNeverSaysItHappened()
    {
        var legacy = new MemoryRecord("Fato antigo.", new DateTimeOffset(2025, 9, 1, 3, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 6, 1, 3, 0, 0, TimeSpan.Zero), Now.AddYears(-1));
        Assert.Equal("desde 2025-09-01, até 2027-05-31", Model(legacy));
        Assert.DoesNotContain("Aconteceu", Map(legacy));
    }

    [Fact]
    public void LegacyRecordWithPastPeriodReadsAsAPeriodNotAnEvent()
    {
        var legacy = new MemoryRecord("Fato antigo.", new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 2, 10, 3, 0, 0, TimeSpan.Zero), Now.AddYears(-1));
        Assert.Equal("de 2027-01-01 a 2027-02-09", Model(legacy));
        Assert.Equal("De 1 jan 2027 a 9 fev 2027", Map(legacy));
    }

    [Fact]
    public void InstantBeforeLocalMidnightIsThePreviousLocalDay()
    {
        // 01:00Z on 2027-02-10 is 22:00 on 2027-02-09 in Brasilia.
        var record = Actual(new DateTimeOffset(2027, 2, 10, 1, 0, 0, TimeSpan.Zero), null);
        Assert.Equal("desde 2027-02-09", Model(record));
    }

    [Fact]
    public void OpenPlanIsNotEndedByItsPassedDate()
    {
        var record = Planned(new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 2, 1, 3, 0, 0, TimeSpan.Zero));
        Assert.False(MemoryTimePhrase.Ended(record, Now, null));
        Assert.False(MemoryTimePhrase.Ended(record, Now, MemoryClaimEffect.Postpones));
        Assert.True(MemoryTimePhrase.Ended(record, Now, MemoryClaimEffect.Abandons));
        Assert.True(MemoryTimePhrase.Ended(Actual(null, new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero)), Now, null));
    }
}
