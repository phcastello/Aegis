// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Turns;

// A turn identifier is single-use; a retry must send a new one.
public sealed class TurnAlreadyUsedException() : InvalidOperationException(TurnAlreadyUsedText)
{
    public const string TurnAlreadyUsedText = "Esta mensagem já foi enviada. Atualize a conversa e tente de novo.";
}
