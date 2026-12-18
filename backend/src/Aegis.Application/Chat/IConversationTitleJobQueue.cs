// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Chat;

public interface IConversationTitleJobQueue
{
    ValueTask EnqueueAsync(ConversationTitleJob job, CancellationToken cancellationToken = default);

    ValueTask<ConversationTitleJob> DequeueAsync(CancellationToken cancellationToken = default);
}
