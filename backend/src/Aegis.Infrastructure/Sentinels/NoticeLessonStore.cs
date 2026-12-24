// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Application.Memory;
using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Sentinels;

public sealed class NoticeLessonStore(AegisDbContext db, IMemoryStore memory, TimeProvider clock) : INoticeLessons
{
    public async Task<NoticeLesson> SaveAsync(string text, string? sourceKind, Guid? sourceMessageId, Guid? sourceConversationId, bool suppressExtraction, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var lesson = new SentinelNoticeLesson
        {
            Id = Guid.NewGuid(), Text = text, SourceKind = sourceKind,
            SourceMessageId = sourceMessageId, SourceConversationId = sourceConversationId, CreatedAt = now
        };
        db.NoticeLessons.Add(lesson);
        await db.SaveChangesAsync(ct);
        if (suppressExtraction)
            // Second write, after the lesson: the message's job stops before the model can learn it as a common fact. Same SQL as the forget path.
            await memory.WriteAsync(async store =>
            {
                await store.SuppressExtractionForMessageAsync(sourceMessageId, now, ct);
                return true;
            }, ct);
        return new(lesson.Id, lesson.Text, lesson.SourceKind, lesson.CreatedAt);
    }

    public async Task<IReadOnlyList<NoticeLesson>> ReadAsync(string? sourceKind, CancellationToken ct)
    {
        var rows = await db.NoticeLessons.AsNoTracking()
            .Where(x => x.RemovedAt == null && (sourceKind == null || x.SourceKind == null || x.SourceKind == sourceKind))
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(ct);
        return rows.Select(x => new NoticeLesson(x.Id, x.Text, x.SourceKind, x.CreatedAt)).ToList();
    }

    public async Task<bool> RemoveAsync(Guid id, CancellationToken ct)
    {
        var row = await db.NoticeLessons.FirstOrDefaultAsync(x => x.Id == id && x.RemovedAt == null, ct);
        if (row is null) return false;
        row.RemovedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return true;
    }
}
