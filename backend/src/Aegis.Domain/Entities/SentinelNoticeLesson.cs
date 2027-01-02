// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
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
