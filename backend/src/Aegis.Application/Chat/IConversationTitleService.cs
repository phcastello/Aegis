// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public interface IConversationTitleService
{
    Task GenerateTitleAsync(ConversationTitleJob job, CancellationToken cancellationToken = default);
}
