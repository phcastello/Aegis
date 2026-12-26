// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Chat;

public interface IChatService
{
    Task<SendMessageResponse?> SendMessageAsync(
        SendMessageRequest request,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<ChatStreamEvent> StreamMessageAsync(
        SendMessageRequest request,
        CancellationToken cancellationToken = default);

    Task<ConversationResponse?> GetConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<Aegis.Application.Memory.MemoryActivitySnapshot?> GetMemoryActivityAsync(
        Guid assistantMessageId, CancellationToken cancellationToken = default);

    Task<ConversationPageResponse> GetRecentConversationsAsync(
        int limit = 30,
        string? cursor = null,
        CancellationToken cancellationToken = default);

    Task<ConversationSummaryResponse?> RenameConversationAsync(
        Guid conversationId,
        string? title,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);

    /// <summary>Records in the conversation that the spoken answer was not heard past this position.</summary>
    Task<bool> RecordUnheardPlaybackAsync(
        Guid conversationId,
        Aegis.Application.Voice.VoicePlaybackInterruption position,
        CancellationToken cancellationToken = default);
}
