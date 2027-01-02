// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
using System.Threading.Channels;

namespace Aegis.Application.Chat;

/// <summary>
/// Runs typed chat turns on the server, apart from the HTTP request that started them.
/// Stopping the reader of <see cref="DetachedChatTurn.Events"/> never cancels the turn; only
/// an explicit stop, a superseding turn, a deleted conversation, the duration limit or shutdown does.
/// </summary>
public interface IDetachedChatTurns
{
    /// <exception cref="Aegis.Application.Turns.TurnAlreadyUsedException">The turn ID is already running.</exception>
    DetachedChatTurn Start(SendMessageRequest request);

    /// <summary>Turns of the conversation that are still running on the server.</summary>
    IReadOnlyList<Guid> RunningTurnIds(Guid conversationId);

    /// <summary>Cancels the running turns of a conversation and waits, bounded, for them to end.</summary>
    Task CancelConversationAsync(Guid conversationId, CancellationToken cancellationToken);
}

public sealed class DetachedChatTurn(Guid turnId, ChannelReader<ChatStreamEvent> events, Task completion, Action? onLeave = null)
{
    /// <summary>The reader went away (a dropped connection): the turn goes on, and a later failure must leave its own sentence.</summary>
    public void Leave() => onLeave?.Invoke();

    public Guid TurnId { get; } = turnId;

    /// <summary>Events in order; completes when the turn ends. Read them only while the client waits.</summary>
    public ChannelReader<ChatStreamEvent> Events { get; } = events;

    /// <summary>Ends with the turn's own exception (for example a missing conversation), so callers map it as before.</summary>
    public Task Completion { get; } = completion;
}
