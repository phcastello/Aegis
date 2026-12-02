using System.Text.Json.Serialization;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Reminders;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReminderHomeObservation(Guid ReminderId, int Generation, string State);

// Only the authenticated reference phone supplies home evidence, for one
// presentation of one reminder. Neither Wi-Fi identifiers nor activity history are stored.
public sealed class ReminderDeliveryContext(TimeProvider clock, IOptions<ReminderOptions>? options = null)
{
    public const int MaximumIdleMilliseconds = 45_000;
    private const int NightIdleMilliseconds = 15_000;
    private static readonly TimeSpan HomeLifetime = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan AvailabilityLifetime = TimeSpan.FromSeconds(9);
    private static readonly TimeSpan MaximumPlaybackWindow = TimeSpan.FromSeconds(45);
    private readonly TimeZoneInfo? homeTimeZone = TimeZoneInfo.TryFindSystemTimeZoneById(
        (options?.Value ?? new ReminderOptions()).SpokenHomeTimeZoneId, out var zone) ? zone : null;
    private sealed record HomeReport(Guid NodeId, string State, long Received);
    private sealed record CandidateReport(int IdleMilliseconds, bool PrivateAudio, long Received);
    private readonly object gate = new();
    private readonly Dictionary<(Guid, int), HomeReport> observations = [];
    private readonly Dictionary<Guid, CandidateReport> availability = [];

    public static Task<Guid?> FindReferencePhoneAsync(AegisDbContext db, CancellationToken ct) =>
        (from profile in db.Set<NodeLocationProfile>().AsNoTracking()
         join node in db.Nodes.AsNoTracking() on profile.NodeId equals node.Id
         where profile.IsUserSource && node.Platform == NodePlatform.Android && node.Enabled &&
             node.RevokedAt == null && node.ReceiveReminders
         select (Guid?)node.Id).SingleOrDefaultAsync(ct);

    internal bool Observe(Guid reporter, ReminderHomeObservation observation)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            ForgetExpired(now);
            var key = (observation.ReminderId, observation.Generation);
            var state = observation.State;
            // When current observations disagree, retain silence for this window.
            if (observations.TryGetValue(key, out var previous) && previous.NodeId == reporter && previous.State != state)
                state = "unknown";
            observations[key] = new(reporter, state, now);
            return state == "home";
        }
    }

    public bool HasSpokenOpportunity()
    {
        lock (gate)
        {
            ForgetExpired(clock.GetTimestamp());
            return observations.Values.Any(report => report.State == "home");
        }
    }

    public bool RequiresPrivateAudio()
    {
        if (homeTimeZone is null) return true;
        var now = clock.GetUtcNow();
        // Apply the quieter route before an announcement can run into the night.
        return IsNight(TimeZoneInfo.ConvertTime(now, homeTimeZone)) ||
            IsNight(TimeZoneInfo.ConvertTime(now + MaximumPlaybackWindow, homeTimeZone));
    }

    private static bool IsNight(DateTimeOffset localTime) => localTime.Hour >= 22 || localTime.Hour < 7;

    internal void CompleteSpokenOpportunity(Guid reminderId, int generation)
    {
        lock (gate)
        {
            observations.Remove((reminderId, generation));
        }
    }

    internal void ReportAvailable(Guid nodeId, int idleMilliseconds, bool privateAudio)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            ForgetExpired(now);
            availability[nodeId] = new(idleMilliseconds, privateAudio, now);
        }
    }

    internal Guid[] AvailableNodes()
    {
        lock (gate)
        {
            ForgetExpired(clock.GetTimestamp());
            return availability.Keys.ToArray();
        }
    }

    internal Guid[] HomeReminders(Guid referencePhone)
    {
        lock (gate)
        {
            ForgetExpired(clock.GetTimestamp());
            return observations.Where(report => report.Value.NodeId == referencePhone && report.Value.State == "home")
                .Select(report => report.Key.Item1).Distinct().ToArray();
        }
    }

    internal Guid? Winner(Guid reminderId, int generation, Guid referencePhone,
        IReadOnlyList<AegisNode> eligible, bool requiresPrivateAudio)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            ForgetExpired(now);
            if (!observations.TryGetValue((reminderId, generation), out var home) ||
                home.NodeId != referencePhone || home.State != "home")
                return null;

            var maxIdle = requiresPrivateAudio ? NightIdleMilliseconds : MaximumIdleMilliseconds;
            // Only desktops can pin playback to a private output and stop it if the route changes.
            return eligible.Where(node => IsDesktop(node) || (!requiresPrivateAudio && node.Id == referencePhone))
                .Select(node => (Node: node, Idle: LastInputAge(node.Id, now, requiresPrivateAudio)))
                .Where(candidate => candidate.Idle <= maxIdle)
                .OrderBy(candidate => !requiresPrivateAudio && !IsDesktop(candidate.Node))
                .ThenBy(candidate => candidate.Idle)
                .ThenByDescending(candidate => candidate.Node.TargetPriority)
                .ThenBy(candidate => candidate.Node.Id)
                .Select(candidate => (Guid?)candidate.Node.Id)
                .FirstOrDefault();
        }
    }

    private static bool IsDesktop(AegisNode node) => node.Platform is NodePlatform.Windows or NodePlatform.Linux;

    private double LastInputAge(Guid nodeId, long now, bool requiresPrivateAudio) =>
        availability.TryGetValue(nodeId, out var report) && (!requiresPrivateAudio || report.PrivateAudio)
            ? report.IdleMilliseconds + clock.GetElapsedTime(report.Received, now).TotalMilliseconds
            : double.PositiveInfinity;

    private void ForgetExpired(long now)
    {
        foreach (var entry in observations)
            if (clock.GetElapsedTime(entry.Value.Received, now) >= HomeLifetime) observations.Remove(entry.Key);
        foreach (var entry in availability)
            if (clock.GetElapsedTime(entry.Value.Received, now) >= AvailabilityLifetime) availability.Remove(entry.Key);
    }
}
