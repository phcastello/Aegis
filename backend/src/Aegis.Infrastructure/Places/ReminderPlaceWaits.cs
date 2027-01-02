// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Nodes;
using Aegis.Application.Places;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Reminders;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Places;

// The worker's place step: a waiting task rings only if the phone does not contradict it, and a one-time rule ends with its task.
public sealed class ReminderPlaceWaits(AegisDbContext db, ReminderStore reminders, TimeProvider clock, INodeDomainSignals? signals = null)
{
    public static readonly TimeSpan FreshPosition = TimeSpan.FromMinutes(2), SettleTime = TimeSpan.FromMinutes(1);
    private const int Batch = 20;

    public async Task StepAsync(CancellationToken ct)
    {
        await WakeAsync(ct);
        await CleanAsync(ct);
    }

    private async Task WakeAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var ids = await db.Reminders.AsNoTracking().Where(r => r.WaitRuleId != null && r.WakeAt != null && r.WakeAt <= now)
            .OrderBy(r => r.WakeAt).Select(r => r.Id).Take(Batch).ToListAsync(ct);
        var ask = new HashSet<Guid>();
        foreach (var id in ids)
            if (await reminders.LockedAsync(id, r => WakeOneAsync(r, now, ct), ct) is { } observer) ask.Add(observer);
        foreach (var observer in ask) await Signal(observer, "location.current", new { operation = "refresh", requestId = Guid.NewGuid() }, ct);
    }

    // Returns the phone to ask for a position, when there is none fresh enough.
    private async Task<Guid?> WakeOneAsync(Reminder r, DateTimeOffset now, CancellationToken ct)
    {
        if (r.WaitRuleId is not { } ruleId || r.WakeAt is not { } at || at > now || !r.IsOpen) return null;
        var rule = await db.Set<GeographicReminderRule>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == ruleId, ct);
        if (rule is null || rule.Status != "active") { r.Disarm(now); return null; }
        var position = await db.Set<NodeLocationProfile>().AsNoTracking().SingleOrDefaultAsync(p => p.NodeId == rule.ObserverNodeId, ct);
        if (position is not { Latitude: { } lat, Longitude: { } lon, AccuracyMeters: { } accuracy, CapturedAt: { } captured } || now - captured > FreshPosition || captured > now.AddMinutes(2))
        {
            r.CheckLater(now);
            return rule.ObserverNodeId;
        }
        var places = await db.Set<Place>().AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var states = rule.PlaceIds.Where(places.ContainsKey).Select(id => PlaceGeometry.Classify(PlaceGeometry.EffectiveCircles(places[id], places), lat, lon, accuracy)).ToArray();
        // Only a clear contradiction holds the notice back: outside an arrival place, or inside an exit place.
        var contradicts = rule.Transition == "enter" ? states.All(s => s == "outside") : states.Any(s => s == "inside");
        if (states.Length > 0 && contradicts) r.Disarm(now); else r.Ring(now);
        return null;
    }

    private async Task CleanAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var settled = now - SettleTime;
        var rules = db.Set<GeographicReminderRule>();
        // A task that is over (done, cancelled, rang) ends its one-time rule; a cancelled rule turns its waiting task into a plain one.
        var candidates = await rules.Where(x => x.Status == "active" && !x.Repeat && x.UpdatedAt <= settled &&
            (x.ReminderId != null || x.LastEventAt != null) && (x.DelayMinutes > 0 || x.NotBefore != null || x.Urgent || x.ItemsJson != null || x.ReminderId != null))
            .OrderBy(x => x.UpdatedAt).Take(Batch).ToListAsync(ct);
        var observers = new HashSet<Guid>();
        foreach (var rule in candidates)
            if (!await db.Reminders.AnyAsync(r => r.WaitRuleId == rule.Id, ct)) { rule.Complete(now); observers.Add(rule.ObserverNodeId); }
        await db.SaveChangesAsync(ct);
        foreach (var observer in observers) await Signal(observer, "geofence.monitor", new { operation = "sync" }, ct);
        var orphans = await db.Reminders.Where(r => r.WaitRuleId != null && db.Set<GeographicReminderRule>().Any(x => x.Id == r.WaitRuleId && (x.Status == "cancelled" || x.Status == "completed")))
            .Take(Batch).Select(r => r.Id).ToListAsync(ct);
        foreach (var id in orphans) await reminders.LockedAsync(id, r => { r.StopWaiting(now); return Task.FromResult(true); }, ct);
        db.ChangeTracker.Clear();
    }

    private async Task Signal(Guid node, string capability, object input, CancellationToken ct)
    {
        if (signals is null) return;
        try { await signals.SendAsync(node, capability, input, ct); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { }
    }
}
