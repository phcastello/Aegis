// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public interface IChatService
{
    Task<SendMessageResponse?> SendMessageAsync(
        SendMessageRequest request,
        CancellationToken cancellationToken = default);

    /// <param name="noReader">True when nobody reads the stream any more (the app left, or the server is shutting down); a failure then leaves a saved sentence.</param>
    /// <param name="safetyBound">Cancelled when the answer passes its safety bound; text already written is then saved as incomplete.</param>
    IAsyncEnumerable<ChatStreamEvent> StreamMessageAsync(
        SendMessageRequest request,
        CancellationToken cancellationToken = default,
        CancellationToken safetyBound = default,
        Func<bool>? noReader = null);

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
