// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
namespace Aegis.Application.Sentinels;

// What the owner taught about notices, in his own words. Kept apart from the common memory (docs/v0.10.0/proatividade.md, section 1).
// SourceKind null means every source.
public sealed record NoticeLesson(Guid Id, string Text, string? SourceKind, DateTimeOffset CreatedAt);

public interface INoticeLessons
{
    // A lesson on speech with no other lasting fact also suppresses that message's common memory extraction (a second write, after the lesson is saved).
    Task<NoticeLesson> SaveAsync(string text, string? sourceKind, Guid? sourceMessageId, Guid? sourceConversationId, bool suppressExtraction, CancellationToken ct);
    Task<IReadOnlyList<NoticeLesson>> ReadAsync(string? sourceKind, CancellationToken ct);
    Task<bool> RemoveAsync(Guid id, CancellationToken ct);
}
