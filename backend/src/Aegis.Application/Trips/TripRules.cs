// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Globalization;
using Aegis.Domain.Entities;

namespace Aegis.Application.Trips;

public sealed record TripNotice(string Kind, DateTimeOffset Due, DateTimeOffset Until, string Text, bool Urgent, string Zone);

// Pure rules of the trip: what a saved item must look like, which notices it has and what is still missing.
public static class TripRules
{
    public static readonly string[] Kinds = ["flight", "ground", "lodging", "other"];
    public static int DefaultLead(string kind) => kind switch { "flight" => 180, "lodging" or "ground" => 120, _ => 60 };

    public static void Validate(TripItem i)
    {
        if (string.IsNullOrWhiteSpace(i.Trip) || string.IsNullOrWhiteSpace(i.Title)) throw new ArgumentException("Informe a viagem e o título do item.");
        if (!Kinds.Contains(i.Kind)) throw new ArgumentException("kind deve ser flight, ground, lodging ou other.");
        foreach (var (name, value, max) in new (string, string?, int)[] { ("trip", i.Trip, 80), ("title", i.Title, 120), ("place", i.Place, 300), ("code", i.Code, 40), ("details", i.Details, 300) })
            if (value is not null && value.Length > max) throw new ArgumentException($"{name} passa de {max} caracteres.");
        if (i.LeadMinutes is < 0 or > 1440) throw new ArgumentException("leadMinutes deve estar entre 0 e 1440.");
        CheckMoment("start", i.StartsLocal, i.StartZone); CheckMoment("end", i.EndsLocal, i.EndZone);
    }
    private static void CheckMoment(string name, string? local, string? zone)
    {
        if (local is null) return;
        if (!DateTime.TryParseExact(local, local.Length == 10 ? "yyyy-MM-dd" : "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException($"{name} deve ser 2027-01-07T15:00 (hora do lugar) ou só 2027-01-07.");
        if (local.Length == 10) return;
        if (zone is null) throw new ArgumentException($"Informe o fuso IANA do lugar para {name} ({name}Zone).");
        Zone(zone);
    }
    public static TimeZoneInfo Zone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { throw new ArgumentException("Fuso desconhecido: " + id + "."); }
    }
    private static DateTime? Local(string? value) => value is { Length: 16 } ? DateTime.ParseExact(value, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) : null;
    private static DateTimeOffset At(DateTime local, string zone) => ReminderCalendar.ResolveLocal(local, Zone(zone));
    // The instant an item with an hour starts; null when it has no hour or no zone.
    public static DateTimeOffset? StartsAt(TripItem i) => Local(i.StartsLocal) is { } s && i.StartZone is { } z ? At(s, z) : null;
    public static string Hm(DateTime t) => t.Minute == 0 ? $"{t.Hour}h" : $"{t.Hour}h{t.Minute:00}";

    // Every notice the item should have; those whose moment already ended are left out. A due in the past is the caller's decision.
    public static IReadOnlyList<TripNotice> Plan(TripItem i, DateTimeOffset now)
    {
        var plan = new List<TripNotice>();
        if (i.Cancelled) return plan;
        var start = Local(i.StartsLocal); var end = Local(i.EndsLocal);
        var noun = i.Kind switch { "flight" => "voo", "ground" => "trajeto", _ => "" };
        if (i.Kind == "lodging")
        {
            if (end is { } e && i.LeadMinutes > 0)
            {
                var zone = i.EndZone ?? i.StartZone!; var until = At(e, zone);
                plan.Add(new("out", until.AddMinutes(-i.LeadMinutes), until, $"Saída do {i.Title} até {Hm(e)}.", false, zone));
            }
        }
        else if (start is { } s)
        {
            var zone = i.StartZone!; var departure = At(s, zone);
            var lead = i.LeadMinutes > 0 ? departure.AddMinutes(-i.LeadMinutes) : departure;
            if (i.Kind != "other")
                plan.Add(new("eve", At(s.Date.AddDays(-1).AddHours(18), zone), lead, $"{(noun == "voo" ? "Voo" : "Trajeto")} {i.Title} amanhã às {Hm(s)}.", false, zone));
            if (i.LeadMinutes > 0)
                plan.Add(new("go", lead, departure, $"Hora de ir: {(noun + " " + i.Title).Trim()} às {Hm(s)}.", true, zone));
        }
        return plan.Where(n => n.Until > now).ToList();
    }

    private static readonly string[] Months = ["janeiro", "fevereiro", "março", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro", "novembro", "dezembro"];
    private static string Span(DateOnly a, DateOnly b) => a.Month == b.Month ? $"{a.Day} a {b.Day} de {Months[b.Month - 1]}" : $"{a.Day} de {Months[a.Month - 1]} a {b.Day} de {Months[b.Month - 1]}";

    // What is not there. Computed by code from the items, never guessed: "return ticket" is not judged (he may go by car), only empty fields and nights without a bed.
    public static IReadOnlyList<string> Missing(IEnumerable<TripItem> items)
    {
        var live = items.Where(i => !i.Cancelled).ToList(); var missing = new List<string>();
        foreach (var i in live)
        {
            if (i.Kind is "flight" or "ground" && i.StartsLocal is not { Length: 16 }) missing.Add($"{i.Title}: falta a hora.");
            if (i.Kind == "lodging" && string.IsNullOrWhiteSpace(i.Place)) missing.Add($"{i.Title}: falta o endereço.");
            if (i.Check is not null) missing.Add($"{i.Title}: confira {i.Check}.");
        }
        var lodging = live.Where(i => i.Kind == "lodging" && i.StartsLocal is not null).Select(i => (From: Day(i.StartsLocal), To: i.EndsLocal is null ? Day(i.StartsLocal).AddDays(1) : Day(i.EndsLocal))).ToList();
        var legs = live.Where(i => i.Kind is "flight" or "ground" && i.StartsLocal is not null).OrderBy(i => i.StartsLocal, StringComparer.Ordinal).ToList();
        for (var n = 0; n + 1 < legs.Count; n++)
        {
            var arrive = Day(legs[n].EndsLocal ?? legs[n].StartsLocal); var leave = Day(legs[n + 1].StartsLocal);
            DateOnly? from = null;
            for (var night = arrive; night <= leave; night = night.AddDays(1))
            {
                var bare = night < leave && !lodging.Any(l => l.From <= night && night < l.To);
                if (bare) from ??= night;
                else if (from is { } f) { missing.Add($"Sem hospedagem de {Span(f, night)}."); from = null; }
            }
        }
        return missing;
    }
    private static DateOnly Day(string? local) => DateOnly.ParseExact(local![..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);
}
