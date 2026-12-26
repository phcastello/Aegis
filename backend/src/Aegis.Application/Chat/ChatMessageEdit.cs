// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

// One client-facing refusal for every edit that cannot be accepted; nothing is changed when it is thrown.
public static class ChatMessageEdit
{
    public const string InvalidText = "Não consegui editar essa mensagem. Atualize a conversa e tente de novo.";

    public static ArgumentException Invalid() => new(InvalidText, nameof(SendMessageRequest.ReplaceMessageId));
}
