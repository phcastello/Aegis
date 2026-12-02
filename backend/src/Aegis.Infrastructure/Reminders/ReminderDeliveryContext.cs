using System.Text.Json.Serialization;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Reminders;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReminderHomeObservation(Guid ReminderId, int Generation, string State);

// Only the authenticated reference phone supplies home evidence, for one
// presentation of one reminder. Neither Wi-Fi identifiers nor activity history are stored.
public sealed class ReminderDeliveryContext(TimeProvider clock)
{
    public const int MaximumDesktopIdleMilliseconds = 45_000;
    private static readonly TimeSpan HomeLifetime = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan AvailabilityLifetime = TimeSpan.FromSeconds(9);
    private sealed record HomeReport(Guid NodeId, string State, long Received);
    private sealed record CandidateReport(int? IdleMilliseconds, long Received);
    private readonly object gate = new();
    private readonly Dictionary<(Guid, int), HomeReport> observations = [];
    private readonly Dictionary<Guid, CandidateReport> availability = [];

    public static Task<Guid?> FindReferencePhoneAsync(AegisDbContext db, CancellationToken ct) =>
        (from profile in db.Set<NodeLocationProfile>().AsNoTracking()
         join node in db.Nodes.AsNoTracking() on profile.NodeId equals node.Id
         where profile.IsUserSource && node.Platform == NodePlatform.Android && node.Enabled &&
             node.RevokedAt == null && node.ReceiveReminders
         select (Guid?)node.Id).SingleOrDefaultAsync(ct);

    internal void Observe(Guid reporter, ReminderHomeObservation observation)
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
        }
    }

    internal void ReportAvailable(Guid nodeId, int? idleMilliseconds)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            ForgetExpired(now);
            availability[nodeId] = new(idleMilliseconds, now);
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

    internal Guid? Winner(Guid reminderId, int generation, Guid referencePhone, IReadOnlyList<AegisNode> eligible)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            ForgetExpired(now);
            if (!observations.TryGetValue((reminderId, generation), out var home) ||
                home.NodeId != referencePhone || home.State != "home")
                return null;

            var desktop = eligible.Where(node => node.Platform is NodePlatform.Windows or NodePlatform.Linux)
                .Select(node => (Node: node, Idle: LastInputAge(node.Id, now)))
                .Where(candidate => candidate.Idle <= MaximumDesktopIdleMilliseconds)
                .OrderBy(candidate => candidate.Idle)
                .ThenByDescending(candidate => candidate.Node.TargetPriority)
                .ThenBy(candidate => candidate.Node.Id)
                .Select(candidate => (Guid?)candidate.Node.Id)
                .FirstOrDefault();
            if (desktop is not null) return desktop;

            return eligible.Any(node => node.Id == referencePhone) &&
                availability.TryGetValue(referencePhone, out var phone) && phone.IdleMilliseconds is null
                ? referencePhone : null;
        }
    }

    private double LastInputAge(Guid nodeId, long now) =>
        availability.TryGetValue(nodeId, out var report) && report.IdleMilliseconds is { } idle
            ? idle + clock.GetElapsedTime(report.Received, now).TotalMilliseconds : double.PositiveInfinity;

    private void ForgetExpired(long now)
    {
        foreach (var entry in observations)
            if (clock.GetElapsedTime(entry.Value.Received, now) >= HomeLifetime) observations.Remove(entry.Key);
        foreach (var entry in availability)
            if (clock.GetElapsedTime(entry.Value.Received, now) >= AvailabilityLifetime) availability.Remove(entry.Key);
    }
}
