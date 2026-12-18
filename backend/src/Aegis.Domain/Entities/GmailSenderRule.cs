// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Domain.Entities;

// One rule per exact sender address (lowercase). Absence of a row means no rule.
public sealed class GmailSenderRule
{
    public Guid Id { get; set; }
    public string SenderAddress { get; set; } = string.Empty;
    public string Mode { get; set; } = GmailSenderRuleModes.Mute;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
