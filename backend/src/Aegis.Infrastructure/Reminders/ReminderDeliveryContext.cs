using System.Text.Json.Serialization;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Reminders;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReminderHomeObservation(Guid ReminderId, int Generation, string State, bool? RequiresPrivateAudio = null,
    bool? PhoneInteractive = null, int? PhoneInputAgeMilliseconds = null);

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
    private sealed record HomeReport(Guid NodeId, string State, bool RequiresPrivateAudio, long Received, bool? PhoneInteractive, int? PhoneInputAge);
    private sealed record CandidateReport(SpokenReminderActivity Activity, long Received);
    private sealed class Election(long opened)
    {
        public long Opened { get; } = opened;
        // Null until the collection closes. Guid.Empty means the signals were ambiguous.
        public Guid? Device { get; set; }
        public string? Reason { get; set; }
    }
    private sealed record Presence(Guid Device, string Reason, double? InputAge = null);
    private readonly object gate = new();
    private readonly Dictionary<(Guid, int), HomeReport> observations = [];
    private readonly Dictionary<(Guid ReminderId, int Generation, Guid Phone), Election> elections = [];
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
            observations[key] = new(reporter, state, requiresPrivateAudio, now, observation.PhoneInteractive, observation.PhoneInputAgeMilliseconds);
            if (state == "home")
                elections.TryAdd((observation.ReminderId, observation.Generation, reporter), new(now));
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

    internal (Guid NodeId, bool RequiresPrivateAudio, string SelectionReason, bool QuietHours)? Winner(Guid reminderId, int generation, Guid referencePhone,
        IReadOnlyList<AegisNode> eligible)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            ForgetExpired(now);
            if (!HasMatchingHome((reminderId, generation), referencePhone)) return null;

            var quiet = CurrentHomePolicy(referencePhone) != false;
            var election = elections[(reminderId, generation, referencePhone)];
            if (clock.GetElapsedTime(election.Opened, now) < CandidateCollection) return null;

            if (election.Device is null)
            {
                var home = observations[(reminderId, generation)];
                var presence = Locate(now, quiet, referencePhone, home, eligible);
                if (presence is null) return null; // No evidence yet.
                election.Device = presence.Device;
                election.Reason = presence.Reason;
            }

            var device = election.Device.Value;
            if (!eligible.Any(node => node.Id == device) || !availability.TryGetValue(device, out var report)) return null;
            // Presence and permission to speak are separate. Never hand off to another device when this one cannot speak.
            var desktop = device != referencePhone;
            if (desktop)
            {
                var age = report.Activity.IdleMilliseconds + clock.GetElapsedTime(report.Received, now).TotalMilliseconds;
                if (!report.Activity.PrivateAudio || (!report.Activity.MediaPlaying &&
                    age > (quiet ? NightIdleMilliseconds : MaximumIdleMilliseconds))) return null;
            }
            else if (quiet || observations[(reminderId, generation)].PhoneInteractive == false) return null;
            return (device, desktop || quiet, election.Reason!, quiet);
        }
    }

    private Presence? Locate(long now, bool quiet, Guid phone, HomeReport home, IReadOnlyList<AegisNode> eligible)
    {
        var maximum = quiet ? NightIdleMilliseconds : MaximumIdleMilliseconds;
        var homeAge = clock.GetElapsedTime(home.Received, now).TotalMilliseconds;
        var phoneInteractive = home.PhoneInteractive ?? eligible.Any(node => node.Id == phone);
        var phoneInputAge = home.PhoneInputAge + homeAge;
        var inputs = new List<Presence>();
        var media = new List<Presence>();
        var phoneHasInput = phoneInteractive && phoneInputAge is not null && phoneInputAge <= maximum;
        if (phoneHasInput) inputs.Add(new(phone, "phone_input", phoneInputAge));

        foreach (var desktop in eligible.Where(IsDesktop))
        {
            if (!availability.TryGetValue(desktop.Id, out var sample)) continue;
            var age = sample.Activity.IdleMilliseconds + clock.GetElapsedTime(sample.Received, now).TotalMilliseconds;
            // A screen observed in use elsewhere makes an old desktop click weak evidence.
            // Keep dated input comparable on both devices, or a desktop input contemporary with the phone observation.
            if (age <= maximum && (!phoneInteractive || phoneHasInput ||
                age <= homeAge + CandidateCollection.TotalMilliseconds))
                inputs.Add(new(desktop.Id, "desktop_input", age));
            if (sample.Activity.MediaPlaying) media.Add(new(desktop.Id, "desktop_media"));
        }

        if (inputs.Count > 0)
        {
            var ordered = inputs.OrderBy(item => item.InputAge).Take(2).ToArray();
            // Close observations from different devices cannot be ordered reliably across network round trips.
            if (ordered.Length == 2 && ordered[1].InputAge - ordered[0].InputAge <= 1000)
                return new(Guid.Empty, "ambiguous");
            return ordered[0];
        }
        if (phoneInteractive) return new(phone, "phone_interactive");
        return media.Count switch { 0 => null, 1 => media[0], _ => new(Guid.Empty, "ambiguous") };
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
        foreach (var (key, election) in elections)
            if (clock.GetElapsedTime(election.Opened, now) >= SpokenReminderClaims.Freshness &&
                !HasMatchingHome((key.ReminderId, key.Generation), key.Phone)) elections.Remove(key);
        foreach (var entry in availability)
            if (clock.GetElapsedTime(entry.Value.Received, now) >= AvailabilityLifetime) availability.Remove(entry.Key);
    }
}
