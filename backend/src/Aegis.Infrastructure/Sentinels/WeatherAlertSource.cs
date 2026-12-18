// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Text.Json;
using Aegis.Application.Places;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Sentinels;

// Owner rules: only INMET red alerts notify, and only when the owner is inside the alert area and outside every house.
// Each alert is decided once: its observation id is stored, so the worker never asks again for that alert.
public sealed class WeatherAlertSource(IWeatherAlertFeed feed, IPlaceService places, IOptions<LocationContextOptions> location,
    TimeProvider clock, ILogger<WeatherAlertSource>? log = null) : IContextualSentinelSource
{
    public const string SourceKind = "weather_alert";
    // Round reason of a round that recorded at least one notice candidate.
    public const string AlertsSelected = "alerts_selected";
    internal const int RedLevel = 8;
    internal const int OrangeLevel = 7;
    // Same limit as PlaceGeometry.Classify: a less accurate fix is unknown.
    internal const double FixAccuracyLimitMeters = 200;
    internal const int MaximumFixAttempts = 3;
    // Early rechecks requested by the source; the worker only applies them when they are sooner than the interval.
    internal const int PendingRecheckMinutes = 15;
    internal const int OrangeRecheckMinutes = 30;
    private const string Baseline = "weather:v1";
    // INMET's public alerts page (checked 2026-12-18); the feed has no per-alert page for people, only CAP XML.
    private const string SourceUrl = "https://avisos.inmet.gov.br/";
    private const string Publisher = "INMET";

    public string Kind => SourceKind;

    // Activation needs a checkpoint without reading the feed or the owner's location.
    public Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct) =>
        Task.FromResult(new SentinelSourceBatch(cursor ?? Baseline, []));

    public async Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt,
        SentinelSourceContext context, CancellationToken ct)
    {
        // The news daily limit does not apply: each red alert is decided once, by its own id.
        var now = clock.GetUtcNow();
        IReadOnlyList<WeatherAlert> alerts;
        try
        {
            alerts = WeatherAlertFeed.Parse(await feed.ReadAsync(ct), now,
                id => log?.LogWarning("Red weather alert {AlertId} has an unreadable area and was skipped.", id));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Silent(cursor, "evaluation_timeout");
        }
        catch (Exception error)
        {
            log?.LogWarning("Weather alert feed unavailable: {Exception}.", error.GetType().Name);
            return Silent(cursor, "source_unavailable");
        }

        var houses = await HousesAsync(ct);
        var observations = new List<SentinelObservation>();
        // Orange alerts are only recorded, when they touch a house or the last stored fix (no refresh); yellow ones are ignored.
        var spots = houses.SelectMany(circles => circles).Select(c => (c.Latitude, c.Longitude)).ToList();
        if ((await places.SettingsAsync(ct)).Latest is { } stored) spots.Add((stored.Latitude, stored.Longitude));
        foreach (var orange in alerts.Where(a => a.Level == OrangeLevel))
            if (spots.Any(p => orange.Contains(p.Latitude, p.Longitude))) observations.Add(Observation(orange, "below_severity"));

        bool inside = false, uncertain = false;
        DateTimeOffset? startsLater = null;
        // Red alerts with a final decision are skipped, so no phone location is requested for them.
        var decided = context.DecidedObservationIds ?? new HashSet<string>();
        var reds = alerts.Where(a => a.Level == RedLevel && !decided.Contains($"weather:{a.Id}:red")).ToArray();
        if (reds.Length > 0)
        {
            var fix = await CurrentFixAsync(ct);
            // No decision is recorded for these alerts, so the next round asks again.
            if (fix is null) return new(cursor ?? Baseline, observations, Round: "location_unavailable",
                RecheckAt: now.AddMinutes(PendingRecheckMinutes));
            foreach (var alert in reds)
            {
                if (!alert.Contains(fix.Latitude, fix.Longitude))
                {
                    // Before the alert starts the owner may still enter its area, so nothing is final yet; the round waits for the start.
                    if (alert.Starts <= now) observations.Add(Observation(alert, "outside_area"));
                    else startsLater = startsLater is { } s && s < alert.Starts ? s : alert.Starts;
                    continue;
                }
                // Inside the area and inside a house: no warning, but this is not final, the owner may leave the house.
                var states = houses.Select(circles => PlaceGeometry.Classify(circles, fix.Latitude, fix.Longitude, fix.AccuracyMeters)).ToArray();
                if (states.Contains("inside")) inside = true;
                else if (states.Contains("uncertain")) uncertain = true;
                else observations.Add(Observation(alert, null));
            }
        }
        var notifying = observations.Any(o => o.SilentReason is null);
        // An orange alert over the owner or a house may escalate to red, so the worker checks again sooner.
        var orangeActive = observations.Any(o => o.SilentReason == "below_severity");
        var round = notifying ? AlertsSelected : uncertain ? "location_unavailable" : inside ? "inside_house" : "no_alert_to_notify";
        DateTimeOffset? recheck = uncertain ? now.AddMinutes(PendingRecheckMinutes)
            : inside || orangeActive ? now.AddMinutes(OrangeRecheckMinutes) : null;
        if (startsLater is { } start && (recheck is null || start < recheck)) recheck = start;
        return new(cursor ?? Baseline, observations, Round: round, RecheckAt: recheck);
    }

    public Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct) =>
        Task.FromResult<SentinelObservation?>(null);

    // The stored fix is used while fresh and accurate; otherwise the phone is asked, up to three times in this round.
    private async Task<LocationObservationView?> CurrentFixAsync(CancellationToken ct)
    {
        var maximumAge = location.Value.MaximumAgeSeconds;
        for (var attempt = 1; ; attempt++)
        {
            var latest = (await places.SettingsAsync(ct)).Latest;
            // An empty Source marks a stored profile with missing coordinates, which the place service fills with 0.
            if (latest is { Source: not "", AccuracyMeters: > 0 and <= FixAccuracyLimitMeters } && latest.AgeSeconds <= maximumAge) return latest;
            if (attempt > MaximumFixAttempts) return null;
            try
            {
                await places.RefreshAsync(ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                log?.LogWarning("Owner location refresh failed: {Exception}.", error.GetType().Name);
            }
        }
    }

    private async Task<IReadOnlyList<IReadOnlyList<PlaceCircle>>> HousesAsync(CancellationToken ct)
    {
        var all = await places.ListAsync(ct);
        var byId = all.ToDictionary(p => p.Id);
        return all.Where(p => p.Type == "property").Select(p => EffectiveCircles(p, byId))
            .Where(circles => circles.Count > 0).ToArray();
    }

    private static IReadOnlyList<PlaceCircle> EffectiveCircles(PlaceView place, IReadOnlyDictionary<Guid, PlaceView> places)
    {
        var current = place;
        var seen = new HashSet<Guid>();
        while (current.Circles.Count == 0 && current.ParentId is { } parent && seen.Add(current.Id) &&
            places.TryGetValue(parent, out var next)) current = next;
        return current.Circles;
    }

    // A null reason is a notice candidate. The observation id is per alert and level, so the worker asks once per alert.
    private static SentinelObservation Observation(WeatherAlert alert, string? silentReason)
    {
        var fact = $"weather:{alert.Id}";
        var level = alert.Level == RedLevel ? "red" : "orange";
        var notice = silentReason is null;
        return new($"{fact}:{level}", alert.Id, alert.Starts, "Alerta do INMET", "",
            notice ? Summary(alert) : "", null, SourceUrl, SilentReason: silentReason,
            ConfirmedFact: notice ? new(fact, "grande_perigo", [new(Publisher, Publisher, SourceUrl)]) : null);
    }

    // Deterministic pt-BR text from the alert fields, so no model call is needed.
    private static string Summary(WeatherAlert alert)
    {
        var what = WeatherAlertFeed.Clean(alert.Description).TrimEnd('.');
        if (what.Length == 0) what = "grande perigo";
        var risk = WeatherAlertFeed.FirstSentence(alert.Risks);
        var text = $"Alerta vermelho do INMET: {Clamp(what, 160)}. " +
            $"Vigência de {WeatherAlertFeed.Show(alert.Starts)} a {WeatherAlertFeed.Show(alert.Ends)}." +
            (risk.Length == 0 ? "" : $" Risco: {risk}.");
        return Clamp(text, 400);
    }

    private static string Clamp(string value, int maximum) => value.Length <= maximum ? value : value[..maximum].TrimEnd();

    private static SentinelSourceBatch Silent(string? cursor, string reason) => new(cursor ?? Baseline, [], Round: reason);
}

internal sealed record WeatherAlert(string Id, int Level, DateTimeOffset Starts, DateTimeOffset Ends,
    string Description, string Risks, IReadOnlyList<(double Longitude, double Latitude)[]> Rings)
{
    // Even-odd over all rings, so holes and multi-polygons work.
    public bool Contains(double latitude, double longitude)
    {
        var inside = false;
        foreach (var ring in Rings)
            for (var i = 0; i < ring.Length; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Length];
                if ((a.Latitude > latitude) != (b.Latitude > latitude) &&
                    longitude < (b.Longitude - a.Longitude) * (latitude - a.Latitude) / (b.Latitude - a.Latitude) + a.Longitude)
                    inside = !inside;
            }
        return inside;
    }
}

internal static class WeatherAlertFeed
{
    internal static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    private const int HorizonHours = 24;

    // Throws when the body is not the expected shape; the source then records source_unavailable.
    public static IReadOnlyList<WeatherAlert> Parse(string json, DateTimeOffset now, Action<string>? unreadable = null)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var sections = 0;
        var alerts = new Dictionary<string, WeatherAlert>(StringComparer.Ordinal);
        foreach (var name in new[] { "hoje", "futuro" })
        {
            if (!root.TryGetProperty(name, out var list)) continue;
            if (list.ValueKind != JsonValueKind.Array) throw new FormatException("weather_feed_shape");
            sections++;
            foreach (var item in list.EnumerateArray())
            {
                // The same alert can appear in both sections: one decision per alert.
                if (Read(item, unreadable) is { } alert && alert.Ends > now && alert.Starts <= now.AddHours(HorizonHours))
                    alerts.TryAdd(alert.Id, alert);
            }
        }
        if (sections == 0) throw new FormatException("weather_feed_shape");
        return alerts.Values.ToArray();
    }

    internal static string Clean(string? value) => new string((value ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();

    internal static string FirstSentence(string? value)
    {
        var text = Clean(value);
        var dot = text.IndexOf('.');
        var first = (dot < 0 ? text : text[..dot]).Trim();
        return first.Length <= 160 ? first : first[..160].TrimEnd();
    }

    internal static string Show(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, Zone).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);

    private static WeatherAlert? Read(JsonElement item, Action<string>? unreadable)
    {
        try
        {
            var level = item.GetProperty("id_severidade").GetInt32();
            if (level is not (WeatherAlertSource.RedLevel or WeatherAlertSource.OrangeLevel)) return null;
            var id = item.GetProperty("id").ToString();
            IReadOnlyList<(double Longitude, double Latitude)[]> rings;
            try { rings = ParseRings(item.GetProperty("poligono").GetString() ?? ""); }
            catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                // Only the id is reported: the area itself is never logged.
                if (level == WeatherAlertSource.RedLevel) unreadable?.Invoke(id);
                return null;
            }
            return new(id, level, Local(item.GetProperty("inicio").GetString()),
                Local(item.GetProperty("fim").GetString()), Text(item, "descricao"), Risks(item), rings);
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    // The feed gives riscos as an array of sentences; a plain string is accepted too.
    private static string Risks(JsonElement item)
    {
        if (!item.TryGetProperty("riscos", out var value)) return "";
        if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString())
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? ""
            : "";
    }

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    // INMET gives "YYYY-MM-DD HH:MM" without a zone; it is Sao Paulo local time.
    private static DateTimeOffset Local(string? value)
    {
        var local = DateTime.ParseExact(value ?? "", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Zone), TimeSpan.Zero);
    }

    // GeoJSON coordinates are [longitude, latitude].
    public static IReadOnlyList<(double Longitude, double Latitude)[]> ParseRings(string geojson)
    {
        using var document = JsonDocument.Parse(geojson);
        var root = document.RootElement;
        var coordinates = root.GetProperty("coordinates");
        IEnumerable<JsonElement> polygons = root.GetProperty("type").GetString() switch
        {
            "Polygon" => new[] { coordinates },
            "MultiPolygon" => coordinates.EnumerateArray(),
            _ => throw new FormatException("weather_geometry"),
        };
        var rings = new List<(double Longitude, double Latitude)[]>();
        foreach (var polygon in polygons)
            foreach (var ring in polygon.EnumerateArray())
            {
                var points = ring.EnumerateArray().Select(position =>
                {
                    var xy = position.EnumerateArray().ToArray();
                    if (xy.Length < 2) throw new FormatException("weather_geometry");
                    return (Longitude: xy[0].GetDouble(), Latitude: xy[1].GetDouble());
                }).ToArray();
                if (points.Length < 3) throw new FormatException("weather_geometry");
                rings.Add(points);
            }
        if (rings.Count == 0) throw new FormatException("weather_geometry");
        return rings;
    }
}
