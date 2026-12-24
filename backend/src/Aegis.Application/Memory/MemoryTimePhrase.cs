// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using Aegis.Application.Runtime;
using Aegis.Domain.Entities;

namespace Aegis.Application.Memory;

// The one source of time wording for memory: the lines given to the model and the map's phrase.
// Passing time confirms nothing. A plan is closed only by a claim of its lineage that ends it.
public static class MemoryTimePhrase
{
    private static readonly string[] ShortMonths = ["jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez"];
    private static readonly string[] LongMonths = ["janeiro", "fevereiro", "março", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro", "novembro", "dezembro"];

    // Model line: only the time qualifier ("de A a B", "previsto de A a B", "realizado em D", "tempo: …").
    public static string ForModel(MemoryRecord record, DateTimeOffset now, MemoryClaimEffect? outcome) => Phrase(record, now, outcome, map: false);

    // Map: a short phrase for the fact card ("Previsto para março de 2028", "Desde set 2025").
    public static string ForMap(MemoryRecord record, DateTimeOffset now, MemoryClaimEffect? outcome) => Phrase(record, now, outcome, map: true);

    // Map "ended": a plan only when an outcome closed it; any other fact when its period has passed.
    public static bool Ended(MemoryRecord record, DateTimeOffset now, MemoryClaimEffect? outcome) =>
        record.Mode == MemoryMode.Intended
            ? outcome is MemoryClaimEffect.Realizes or MemoryClaimEffect.RealizesOtherWay or MemoryClaimEffect.Replaces or MemoryClaimEffect.Abandons
            : record.ValidUntil is { } until && until <= now;

    private static string Phrase(MemoryRecord record, DateTimeOffset now, MemoryClaimEffect? outcome, bool map)
    {
        var exact = record.TimePrecision is null or MemoryTimePrecision.Exact;
        var text = record.TimeText is { Length: > 0 } t ? t : null;
        var start = record.ValidFrom is { } fromInstant ? Local(fromInstant) : (DateTimeOffset?)null;
        var end = record.ValidUntil is { } until ? InclusiveEnd(until) : (DateTimeOffset?)null;
        if (record.Mode == MemoryMode.Intended) return Planned(record, now, outcome, map, text, start, end, exact);
        // What ended is said even beside the owner's own expression, so it is never read as current.
        if (text is not null) return map ? "Quando: " + text : "tempo: " + text + (end is { } known ? "; até " + Show(known, exact, map: false) : "");
        var fromPassed = record.ValidFrom is { } fv && fv <= now;
        var untilPassed = record.ValidUntil is { } uv && uv <= now;
        if (start is { } s && end is { } e && fromPassed && untilPassed)
        {
            // A legacy record without a mode never says that it happened.
            var span = Period(s, e, exact, map);
            if (!map) return span;
            return record.Mode == MemoryMode.Actual ? "Aconteceu " + span : Capitalize(span);
        }
        string phrase;
        if (start is { } startAt && end is { } endAt)
            phrase = (fromPassed ? "desde " : "previsto a partir de ") + Show(startAt, exact, map) + ", até " + Show(endAt, exact, map);
        else if (start is { } onlyStart) phrase = (fromPassed ? "desde " : "previsto a partir de ") + Show(onlyStart, exact, map);
        else if (end is { } onlyEnd) phrase = "até " + Show(onlyEnd, exact, map);
        else return "";
        return map ? Capitalize(phrase) : phrase;
    }

    // An intention with no ending outcome is open: its period is what was planned, not what happened.
    private static string Planned(MemoryRecord record, DateTimeOffset now, MemoryClaimEffect? outcome, bool map, string? text,
        DateTimeOffset? start, DateTimeOffset? end, bool exact)
    {
        var last = end ?? start;
        var structuredEnd = record.ValidUntil ?? record.ValidFrom;
        var datePassed = structuredEnd is { } se && se <= now;
        switch (outcome)
        {
            case MemoryClaimEffect.Realizes:
                // The plan holds when it was to happen or when that was told, never the day it happened: the fact that realized it does.
                return Was(map ? "Realizado" : "realizado; data do fato desconhecida", text, map);
            case MemoryClaimEffect.RealizesOtherWay: return Was(map ? "Realizado de outro jeito" : "realizado de outro jeito", text, map);
            case MemoryClaimEffect.Abandons: return Was(map ? "Cancelado" : "cancelado", text, map);
            case MemoryClaimEffect.Replaces: return Was(map ? "Substituído por outro plano" : "substituído por outro plano", text, map);
        }
        var postponed = outcome is MemoryClaimEffect.Postpones;
        if (map)
        {
            var mapPhrase = text is not null ? "Previsto: " + text
                : last is null ? "Planejado"
                : (datePassed ? "Realização ainda não confirmada · previsto " : "Previsto ") + Period(start, end, exact, map: true);
            return postponed ? mapPhrase + " · adiado" : mapPhrase;
        }
        var parts = new List<string> { "planejado" };
        if (text is not null) parts.Add("previsto para " + text);
        else if (last is not null) parts.Add("previsto " + Period(start, end, exact, map: false));
        if (datePassed) parts.Add("a data passou e não há confirmação do que aconteceu");
        if (postponed) parts.Add("adiado");
        return string.Join("; ", parts);
    }

    private static string Was(string outcome, string? planned, bool map) => planned is null ? outcome : outcome + (map ? " · estava previsto: " : "; estava previsto para ") + planned;

    // "de A a B", "em A" (same day), "a partir de A", "até B". The end is inclusive.
    private static string Period(DateTimeOffset start, DateTimeOffset end, bool exact, bool map) =>
        start.Date == end.Date || !exact && (start.Year, start.Month) == (end.Year, end.Month) ? "em " + Show(start, exact, map) : "de " + Show(start, exact, map) + " a " + Show(end, exact, map);

    private static string Period(DateTimeOffset? start, DateTimeOffset? end, bool exact, bool map)
    {
        if (start is { } s && end is { } e) return Period(s, e, exact, map);
        if (start is { } only) return "a partir de " + Show(only, exact, map);
        return "até " + Show(end!.Value, exact, map);
    }

    // Approximate or unknown precision never becomes an exact day: month and year only.
    private static string Show(DateTimeOffset local, bool exact, bool map)
    {
        if (!exact) return map ? $"{ShortMonths[local.Month - 1]} {local.Year}" : $"{LongMonths[local.Month - 1]} de {local.Year}";
        return map ? $"{local.Day} {ShortMonths[local.Month - 1]} {local.Year}" : local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    // The owner's day of an instant ("contado em D").
    public static string Day(DateTimeOffset instant) => Local(instant).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, RuntimeContextProvider.BrasiliaTimeZone);

    // The validity limit is exclusive: when it falls on local midnight, the last day that held is the day before.
    private static DateTimeOffset InclusiveEnd(DateTimeOffset until)
    {
        var local = Local(until);
        return local.TimeOfDay == TimeSpan.Zero ? local.AddDays(-1) : local;
    }

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
