// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Turns;

// A turn identifier is single-use; a retry must send a new one.
public sealed class TurnAlreadyUsedException() : InvalidOperationException(TurnAlreadyUsedText)
{
    public const string TurnAlreadyUsedText = "Esta mensagem já foi enviada. Atualize a conversa e tente de novo.";
}
