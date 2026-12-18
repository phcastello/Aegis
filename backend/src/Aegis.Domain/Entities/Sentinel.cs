// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Domain.Entities;

public sealed class Sentinel
{
    public Guid Id { get; set; }
    public Guid? ConversationId { get; set; }
    public string Objective { get; set; } = string.Empty;
    public int IntervalMinutes { get; set; }
    public bool IsGeneral { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public string Status { get; set; } = "active";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset NextRunAt { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public int Revision { get; set; }
    public string? LastError { get; set; }
    // Null means no daily limit. Only scheduled tasks (source task) set it.
    public int? MaxNoticesPerDay { get; set; }
}
