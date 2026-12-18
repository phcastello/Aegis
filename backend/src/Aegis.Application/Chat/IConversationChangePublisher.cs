// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Chat;

/// <summary>
/// Marks persisted conversation state for live clients to reconcile. Delivery is
/// best effort and must not block the transaction or convey conversation content.
/// </summary>
public interface IConversationChangePublisher
{
    void Publish(Guid conversationId);
}
