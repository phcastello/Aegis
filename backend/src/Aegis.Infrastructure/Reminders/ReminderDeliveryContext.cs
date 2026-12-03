using System.Text.Json.Serialization;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Reminders;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReminderHomeObservation(Guid ReminderId, int Generation, string State, bool? RequiresPrivateAudio = null);

public sealed record SpokenReminderActivity(int IdleMilliseconds, bool PrivateAudio, bool MediaPlaying = false);

// Only the authenticated reference phone supplies home evidence, for one
// presentation of one reminder. Neither Wi-Fi identifiers nor activity history are stored.
public sealed class ReminderDeliveryContext(TimeProvider clock)
{
    public const int MaximumIdleMilliseconds = 45_000;
    public const int MaximumMediaIdleMilliseconds = 86_400_000;
    private const int NightIdleMilliseconds = 15_000;
    private static readonly TimeSpan HomeLifetime = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan AvailabilityLifetime = TimeSpan.FromSeconds(9);
    private static readonly TimeSpan CandidateCollection = TimeSpan.FromSeconds(5);
    private sealed record HomeReport(Guid NodeId, string State, bool RequiresPrivateAudio, long Received);
    private sealed record CandidateReport(SpokenReminderActivity Activity, long Received);
    private readonly object gate = new();
    private readonly Dictionary<(Guid, int), HomeReport> observations = [];
    private readonly Dictionary<(Guid ReminderId, int Generation, Guid Phone), long> firstHomeConfirmations = [];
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
            // Missing policy is private-only. A retry cannot relax an observation still in force.
            var requiresPrivateAudio = observation.RequiresPrivateAudio != false;
            if (observations.TryGetValue(key, out var previous) && previous.NodeId == reporter)
            {
                if (previous.State != state) state = "unknown";
                requiresPrivateAudio |= previous.RequiresPrivateAudio;
            }
            observations[key] = new(reporter, state, requiresPrivateAudio, now);
            if (state == "home")
                firstHomeConfirmations.TryAdd((observation.ReminderId, observation.Generation, reporter), now);
            return state == "home";
        }
    }

    public bool? GetSpokenOpportunity()
    {
        lock (gate)
        {
            ForgetExpired(clock.GetTimestamp());
            return CurrentHomePolicy();
        }
    }

    internal bool? CompleteSpokenOpportunity(Guid reminderId, int generation, Guid referencePhone)
    {
        lock (gate)
        {
            ForgetExpired(clock.GetTimestamp());
            var key = (reminderId, generation);
            if (!HasMatchingHome(key, referencePhone)) return null;
            var requiresPrivateAudio = CurrentHomePolicy(referencePhone);
            observations.Remove(key);
            return requiresPrivateAudio;
        }
    }

    internal bool RegisterCandidateIfCurrent(Guid nodeId, SpokenReminderActivity? activity)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            ForgetExpired(now);
            if (CurrentHomePolicy() is null) return false;
            if (activity is not null) availability[nodeId] = new(activity, now);
            // Reusing a report while the election is open preserves its expiry.
            return availability.ContainsKey(nodeId);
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

    internal (Guid NodeId, bool RequiresPrivateAudio, string SelectionReason)? Winner(Guid reminderId, int generation, Guid referencePhone,
        IReadOnlyList<AegisNode> eligible)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            ForgetExpired(now);
            if (!HasMatchingHome((reminderId, generation), referencePhone)) return null;

            // Match the occurrence, and keep the stricter rule while the phone reports overlapping opportunities.
            var requiresPrivateAudio = CurrentHomePolicy(referencePhone) != false;
            var maxIdle = requiresPrivateAudio ? NightIdleMilliseconds : MaximumIdleMilliseconds;
            // A late push can confirm home after the election from trigger time already elapsed.
            // Give the phone and desktops time to report; recent desktop input already has top priority.
            var firstHome = firstHomeConfirmations[(reminderId, generation, referencePhone)];
            var collecting = clock.GetElapsedTime(firstHome, now) < CandidateCollection;
            // Only desktops can pin playback to a private output and stop it if the route changes.
            var winner = eligible
                .Where(node => (IsDesktop(node) || (!requiresPrivateAudio && node.Id == referencePhone)) &&
                    availability.TryGetValue(node.Id, out var report) && (!requiresPrivateAudio || report.Activity.PrivateAudio))
                .Select(node =>
                {
                    var report = availability[node.Id];
                    var inputAge = report.Activity.IdleMilliseconds + clock.GetElapsedTime(report.Received, now).TotalMilliseconds;
                    return (Node: node, InputAge: inputAge, Direct: inputAge <= maxIdle,
                        Media: IsDesktop(node) && report.Activity.MediaPlaying);
                })
                .Where(candidate => candidate.Direct || candidate.Media)
                .Where(candidate => !collecting || (IsDesktop(candidate.Node) && candidate.Direct))
                .OrderByDescending(candidate => candidate.Direct)
                .ThenByDescending(candidate => IsDesktop(candidate.Node))
                .ThenBy(candidate => candidate.Direct ? candidate.InputAge : 0)
                .ThenByDescending(candidate => candidate.Node.TargetPriority)
                .ThenBy(candidate => candidate.Node.Id)
                .FirstOrDefault();
            if (winner.Node is null) return null;
            var reason = !IsDesktop(winner.Node) ? "phone_interactive" : winner.Direct ? "desktop_input" : "desktop_media";
            return (winner.Node.Id, requiresPrivateAudio, reason);
        }
    }

    private bool HasMatchingHome((Guid, int) key, Guid referencePhone) =>
        observations.TryGetValue(key, out var home) && home.NodeId == referencePhone && home.State == "home";

    private bool? CurrentHomePolicy(Guid? referencePhone = null)
    {
        bool? requiresPrivateAudio = null;
        foreach (var report in observations.Values)
        {
            if (report.State != "home" || referencePhone is { } phone && report.NodeId != phone) continue;
            if (report.RequiresPrivateAudio) return true;
            requiresPrivateAudio = false;
        }
        return requiresPrivateAudio;
    }

    private static bool IsDesktop(AegisNode node) => node.Platform is NodePlatform.Windows or NodePlatform.Linux;

    private void ForgetExpired(long now)
    {
        foreach (var entry in observations)
            if (clock.GetElapsedTime(entry.Value.Received, now) >= HomeLifetime) observations.Remove(entry.Key);
        // Keep the election start through Wi-Fi expiry and renewal for the lifetime of the occurrence.
        foreach (var (key, firstHome) in firstHomeConfirmations)
            if (clock.GetElapsedTime(firstHome, now) >= SpokenReminderClaims.Freshness &&
                !HasMatchingHome((key.ReminderId, key.Generation), key.Phone)) firstHomeConfirmations.Remove(key);
        foreach (var entry in availability)
            if (clock.GetElapsedTime(entry.Value.Received, now) >= AvailabilityLifetime) availability.Remove(entry.Key);
    }
}
