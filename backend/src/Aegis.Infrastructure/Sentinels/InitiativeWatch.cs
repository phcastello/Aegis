// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Application.Sentinels;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Sentinels;

// What a check sees of the owner's data: counts and dates only. A look loads the text it needs.
// NewMemories: active memories created after the watermark. DateMarks: dates that crossed their 7-day or 1-day mark since the last look.
// UrgentDate: a date crossed its 1-day mark. DueWithin48Hours: reminders and memories ending in the next 48 hours.
// A repeating reminder (a series) is never a date mark: its next occurrence is not news. Reminders are not "followed" subjects either:
// they are what the thinking step reads as dates, and a reminder is a moment, not a subject the owner asked to be researched.
// Followed: the objectives of the other active sentinels, which the initiative must not ask about again.
public sealed record InitiativeWatch(int NewMemories, DateTimeOffset? NewestMemoryAt, DateTimeOffset? LastActivityAt, bool ExtractionPending,
    int DateMarks, bool UrgentDate, int DueWithin48Hours, IReadOnlyList<string> Followed)
{
    public static readonly InitiativeWatch None = new(0, null, null, false, 0, false, 0, []);
}

public interface IInitiativeWatch
{
    Task<InitiativeWatch> ReadAsync(DateTimeOffset watermark, DateTimeOffset since, DateTimeOffset now, CancellationToken ct);
}

// Reads the signals with a few small queries, on the same database as the look.
public sealed class InitiativeWatchStore(AegisDbContext db) : IInitiativeWatch
{
    private const int ObjectiveLimit = 200;
    private const int FollowedLimit = 4_000;

    public async Task<InitiativeWatch> ReadAsync(DateTimeOffset watermark, DateTimeOffset since, DateTimeOffset now, CancellationToken ct)
    {
        var memories = db.MemoryRecords.AsNoTracking().Where(memory => memory.Status == MemoryStatus.Active);
        var newCount = await memories.CountAsync(memory => memory.CreatedAt > watermark, ct);
        var newest = await memories.MaxAsync(memory => (DateTimeOffset?)memory.CreatedAt, ct);
        // The owner's own messages only: notices, reminders and title changes of Aegis are not his activity. Two days are enough to look back.
        var recent = now.AddDays(-2);
        var activity = await db.ChatMessages.AsNoTracking().Where(message => message.Role == ChatRoles.User && message.CreatedAt > recent)
            .MaxAsync(message => (DateTimeOffset?)message.CreatedAt, ct);
        // A job stuck for an hour is a failed extraction, not a conversation in progress: it must not hold the initiative forever.
        var extracting = await db.MemoryExtractionJobs.AnyAsync(job => job.UpdatedAt > now.AddHours(-1) && (job.Status == MemoryExtractionStatus.Pending ||
            job.Status == MemoryExtractionStatus.Processing), ct);

        // A date crosses a mark when its 7-day or 1-day mark falls in (since, now]: its due time is in (since + 1 day, now + 7 days].
        var horizon = now.AddDays(7);
        var floor = since.AddDays(1);
        var reminders = await db.Reminders.AsNoTracking().Where(reminder => reminder.Status == ReminderStatus.Scheduled &&
            reminder.SeriesId == null && reminder.DueAtUtc > floor && reminder.DueAtUtc <= horizon).Select(reminder => reminder.DueAtUtc).ToArrayAsync(ct);
        var dated = await memories.Where(memory => memory.ValidUntil != null && memory.ValidUntil > floor && memory.ValidUntil <= horizon)
            .Select(memory => (DateTimeOffset?)memory.ValidUntil).ToArrayAsync(ct);
        var dues = reminders.Concat(dated.Where(due => due is not null).Select(due => due!.Value)).ToList();
        var crossed = dues.Count(due => (due > since.AddDays(7) && due <= now.AddDays(7)) || (due > since.AddDays(1) && due <= now.AddDays(1)));
        var urgent = dues.Any(due => due > since.AddDays(1) && due <= now.AddDays(1));

        var soon = now.AddHours(48);
        var dueSoon = await db.Reminders.CountAsync(reminder => reminder.Status == ReminderStatus.Scheduled &&
            reminder.SeriesId == null && reminder.DueAtUtc > now && reminder.DueAtUtc <= soon, ct) +
            await memories.CountAsync(memory => memory.ValidUntil > now && memory.ValidUntil <= soon, ct);

        // Scheduled tasks and the other sentinels: their objectives, never the initiative's own.
        var active = new[] { "active", SentinelService.GeneralActiveStatus, SentinelService.TimedActiveStatus, SentinelService.NewsActiveStatus };
        var objectives = await db.Sentinels.AsNoTracking().Where(sentinel => active.Contains(sentinel.Status) &&
                (sentinel.EndsAt == null || sentinel.EndsAt > now) &&
                !db.SentinelSourceStates.Any(state => state.SentinelId == sentinel.Id && state.Kind == InitiativeSource.SourceKind))
            .OrderBy(sentinel => sentinel.Id).Select(sentinel => sentinel.Objective).ToArrayAsync(ct);
        var followed = new List<string>();
        var total = 0;
        foreach (var objective in objectives)
        {
            var text = objective.Trim();
            if (text.Length == 0) continue;
            text = text[..Math.Min(ObjectiveLimit, text.Length)];
            if (total + text.Length > FollowedLimit) break;
            followed.Add(text);
            total += text.Length;
        }
        return new(newCount, newest, activity, extracting, crossed, urgent, dueSoon, followed);
    }
}
