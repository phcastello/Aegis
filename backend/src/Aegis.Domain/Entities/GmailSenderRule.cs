// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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
