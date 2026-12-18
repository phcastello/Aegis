// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public interface IConversationTitleJobQueue
{
    ValueTask EnqueueAsync(ConversationTitleJob job, CancellationToken cancellationToken = default);

    ValueTask<ConversationTitleJob> DequeueAsync(CancellationToken cancellationToken = default);
}
