// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Chat;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Chat;

public sealed class PrimaryConversationService(AegisDbContext db, ReminderInterventionStore transactions) : IPrimaryConversation
{
    public async Task<Guid> GetOrCreateAsync(CancellationToken cancellationToken)
    {
        var current = await db.Conversations.Where(c => c.IsPrimary && c.DeletedAt == null)
            .Select(c => (Guid?)c.Id).SingleOrDefaultAsync(cancellationToken);
        return current ?? await transactions.Locked(async () => (await GetOrCreateLockedAsync(db, cancellationToken)).Id,
            cancellationToken);
    }

    // Called inside the same transaction and advisory lock used to persist Sentinel decisions.
    internal static async Task<Conversation> GetOrCreateLockedAsync(AegisDbContext db, CancellationToken ct)
    {
        var current = db.Conversations.Local.FirstOrDefault(c => c.IsPrimary && c.DeletedAt == null);
        if (current is not null) return current;

        var id = await db.Conversations.Where(c => c.IsPrimary && c.DeletedAt == null)
            .Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
        if (id is { } primaryId && await LockLiveConversationAsync(db, primaryId, ct) is { } primary) return primary;

        var legacyId = await db.Sentinels.Where(s => s.IsGeneral).Select(s => s.ConversationId).SingleOrDefaultAsync(ct);
        var conversation = legacyId is { } legacyConversationId
            ? await LockLiveConversationAsync(db, legacyConversationId, ct)
            : null;
        if (conversation is null)
        {
            conversation = new Conversation();
            db.Conversations.Add(conversation);
        }
        conversation.MarkPrimary();
        return conversation;
    }

    private static Task<Conversation?> LockLiveConversationAsync(AegisDbContext db, Guid id, CancellationToken ct) =>
        db.Database.IsNpgsql()
            ? db.Conversations.FromSqlInterpolated($"SELECT * FROM conversations WHERE \"Id\" = {id} AND \"DeletedAt\" IS NULL FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : db.Conversations.SingleOrDefaultAsync(c => c.Id == id && c.DeletedAt == null, ct);
}
