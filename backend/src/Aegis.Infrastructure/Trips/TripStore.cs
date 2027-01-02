// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Reminders;
using Aegis.Application.Trips;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Trips;

// Saves an item and adjusts its notices (ordinary reminders) in ONE transaction. It does not call ReminderService: that opens its own transaction per call.
public sealed class TripStore(AegisDbContext db, IReminderStore reminders, TimeProvider clock) : ITripStore
{
    internal sealed record Notice(Guid Id, string Kind, DateTimeOffset Until, DateTimeOffset Due);
    internal static List<Notice> Read(TripItem i) => i.NoticesJson is null ? [] : JsonSerializer.Deserialize<List<Notice>>(i.NoticesJson)!;

    // A refused item must leave nothing tracked: the same scope saves the next item of the call.
    public async Task<TripSaveResult> SaveAsync(Guid? itemId, TripFields f, TripSource? source, string? check, bool checkGiven, CancellationToken ct)
    {
        try { return await SaveCoreAsync(itemId, f, source, check, checkGiven, ct); }
        catch { db.ChangeTracker.Clear(); throw; }
    }
    private async Task<TripSaveResult> SaveCoreAsync(Guid? itemId, TripFields f, TripSource? source, string? check, bool checkGiven, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        TripItem? item = null;
        if (itemId is { } id) item = await db.TripItems.FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new ArgumentException("Item da viagem não encontrado. Use trip_show.");
        else if (f.Kind is not null && f.Code is not null && f.Start is { Length: >= 10 })
        {
            // Same kind, code and start day is the same booking, unless it is another leg of it (a connection the same day has the same code): same start or same title.
            var day = f.Start[..10]; var code = f.Code.ToUpper();
            var same = await db.TripItems.Where(i => i.Kind == f.Kind && i.Code != null && i.Code.ToUpper() == code && i.StartsLocal != null && i.StartsLocal.StartsWith(day)).ToListAsync(ct);
            item = same.FirstOrDefault(i => i.StartsLocal == f.Start || f.Title is null || string.Equals(i.Title, f.Title, StringComparison.OrdinalIgnoreCase));
        }
        // An older e-mail (the original booking) must not undo a newer one (the change) that was saved before.
        if (item is { MailAt: { } saved } && source?.At is { } incoming && incoming < saved)
            throw new ArgumentException("Este e-mail é mais antigo que o e-mail já guardado neste item. Use o mais novo.");
        if (item is null && await db.TripItems.CountAsync(ct) >= 100) throw new ArgumentException("Limite de 100 itens de viagem. Apague os antigos antes.");
        var created = item is null;
        if (item is null) { item = new TripItem(now) { LeadMinutes = -1 }; db.TripItems.Add(item); }
        item.Trip = f.Trip ?? item.Trip; item.Kind = f.Kind ?? item.Kind; item.Title = f.Title ?? item.Title;
        item.Place = f.Place ?? item.Place; item.Code = f.Code ?? item.Code; item.Details = f.Details ?? item.Details;
        item.StartsLocal = f.Start ?? item.StartsLocal; item.StartZone = f.StartZone ?? item.StartZone;
        item.EndsLocal = f.End ?? item.EndsLocal; item.EndZone = f.EndZone ?? item.EndZone;
        item.Cancelled = f.Cancelled ?? item.Cancelled;
        if (item.LeadMinutes < 0 || f.LeadMinutes is not null) item.LeadMinutes = f.LeadMinutes ?? TripRules.DefaultLead(item.Kind);
        if (source is null) item.OwnerEdited = true;
        else { item.MailId = source.MailId; item.MailThread = source.Thread; item.MailSender = source.Sender; item.MailAt = source.At; }
        if (checkGiven) item.Check = check;
        TripRules.Validate(item);
        item.Stamp(now);
        var (open, noDevice) = await SyncNoticesAsync(item, now, ct);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return new(item, created, open, noDevice);
    }

    public async Task<IReadOnlyList<TripItem>> ListAsync(string? trip, CancellationToken ct) =>
        await db.TripItems.AsNoTracking().Where(i => trip == null || i.Trip == trip).OrderBy(i => i.StartsLocal).ThenBy(i => i.Id).Take(200).ToListAsync(ct);

    public async Task<int> RemoveAsync(IReadOnlyList<Guid> itemIds, string? trip, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var items = await db.TripItems.Where(i => itemIds.Contains(i.Id) || (trip != null && i.Trip == trip)).ToListAsync(ct);
        foreach (var item in items)
        {
            foreach (var n in Read(item)) if (await LockAsync(n.Id, ct) is { IsOpen: true } r) r.Cancel(now);
            db.TripItems.Remove(item);
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return items.Count;
    }

    // The same FOR UPDATE read ReminderStore.LockedAsync does, without opening a transaction of its own.
    private async Task<Reminder?> LockAsync(Guid id, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return await db.Reminders.FirstOrDefaultAsync(r => r.Id == id, ct);
        var row = (await db.Reminders.FromSqlInterpolated($"SELECT * FROM reminders WHERE \"Id\" = {id} FOR UPDATE").AsNoTracking().ToListAsync(ct)).SingleOrDefault();
        if (row is null) return null;
        var tracked = db.ChangeTracker.Entries<Reminder>().FirstOrDefault(e => e.Entity.Id == id);
        if (tracked is not null) tracked.State = EntityState.Detached;
        db.Attach(row);
        return row;
    }

    private async Task<(int Open, bool NoDevice)> SyncNoticesAsync(TripItem item, DateTimeOffset now, CancellationToken ct)
    {
        var plan = TripRules.Plan(item, now).ToDictionary(n => n.Kind); var old = Read(item); var next = new List<Notice>(); var noDevice = false;
        bool? device = null;
        foreach (var kind in plan.Keys.Concat(old.Select(o => o.Kind)).Distinct())
        {
            var e = old.FirstOrDefault(o => o.Kind == kind); var p = plan.GetValueOrDefault(kind);
            var r = e is null ? null : await LockAsync(e.Id, ct);
            if (p is null)
            {
                if (r is { IsOpen: true }) { if (item.Cancelled) r.Cancel(now); else r.Expire(now); }
                continue;
            }
            if (r is { IsOpen: true })
            {
                if (p.Due > now) { if (r.Text != p.Text || e!.Due != p.Due) r.Update(p.Text, e!.Due == p.Due ? null : p.Due, now, p.Zone); next.Add(e! with { Until = p.Until, Due = p.Due }); }
                else if (r.TriggeredAt is null) r.Cancel(now);
                else { if (r.Text != p.Text) r.Update(p.Text, null, now); next.Add(e! with { Until = p.Until }); }
                continue;
            }
            // Closed by him (or never made): a new one only if the moment moved.
            if (e is not null && e.Due == p.Due) { next.Add(e with { Until = p.Until }); continue; }
            if (p.Due <= now) continue;
            device ??= await reminders.HasNotificationNodeAsync(ct);
            if (device == false) { noDevice = true; continue; }
            var reminder = new Reminder(p.Text, p.Due, p.Zone, null, now); reminder.SetUrgent(p.Urgent, now, touch: false);
            db.Reminders.Add(reminder); next.Add(new(reminder.Id, kind, p.Until, p.Due));
        }
        item.NoticesJson = next.Count == 0 ? null : JsonSerializer.Serialize(next);
        item.CloseNoticesAt = next.Count == 0 ? null : next.Min(n => n.Until);
        return (next.Count, noDevice);
    }

    // Worker step: a notice whose moment ended ("Voo amanhã" after the flight) is closed by the server, so it does not sit in the list and the widget.
    public async Task CloseDueNoticesAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var ids = await db.TripItems.AsNoTracking().Where(i => i.CloseNoticesAt != null && i.CloseNoticesAt <= now).OrderBy(i => i.CloseNoticesAt).Select(i => i.Id).Take(20).ToListAsync(ct);
        foreach (var id in ids)
        {
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            var item = await db.TripItems.FirstOrDefaultAsync(i => i.Id == id, ct); if (item is null) continue;
            var kept = new List<Notice>();
            foreach (var n in Read(item))
            {
                if (n.Until > now) { kept.Add(n); continue; }
                if (await LockAsync(n.Id, ct) is { IsOpen: true } r) r.Expire(now);
            }
            item.NoticesJson = kept.Count == 0 ? null : JsonSerializer.Serialize(kept);
            item.CloseNoticesAt = kept.Count == 0 ? null : kept.Min(n => n.Until);
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }
    }
}
