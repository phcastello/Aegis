// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Domain.Entities;

public sealed class SentinelDecision
{
    public Guid Id { get; set; }
    public Guid SentinelId { get; set; }
    public string SourceKind { get; set; } = string.Empty;
    public string ObservationId { get; set; } = string.Empty;
    public string? RecheckedObservationId { get; set; }
    public string ThreadKey { get; set; } = string.Empty;
    public DateTimeOffset ObservedAt { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string Completion { get; set; } = "unknown";
    public string Reason { get; set; } = string.Empty;
    public bool? IsRead { get; set; }
    public string? FactKey { get; set; }
    public string? MaterialKey { get; set; }
    public string? ReferenceUrl { get; set; }
    public DateTimeOffset? RecheckAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public string? RecheckEvidence { get; set; }
    public string? PendingSummary { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public Guid? MessageId { get; set; }
    // Gmail only: the sender of the observed e-mail, used by thumbs-down to mute it.
    public string? SenderAddress { get; set; }
}
