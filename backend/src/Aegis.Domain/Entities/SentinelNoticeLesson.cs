// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
namespace Aegis.Domain.Entities;

public sealed class SentinelNoticeLesson
{
    public Guid Id { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? SourceKind { get; set; }
    public Guid? SourceMessageId { get; set; }
    public Guid? SourceConversationId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
}
