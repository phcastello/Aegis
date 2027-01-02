// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Chat;
using Aegis.Application.Common;
using Aegis.Application.Memory;
using Aegis.Domain;
using Aegis.Domain.Entities;

namespace Aegis.Application.Voice;

/// <summary>
/// The silent "is this long speech for her?" check, asked while the command is still being spoken. It uses the same judge as a
/// finished command, with the same rule (a talk older than five minutes is over; forgotten messages are dropped).
/// The text is judged and forgotten: it is never stored or logged.
/// </summary>
public sealed class VoiceDirectionCheck(IVoiceDirectionGate gate, IAegisDbContext db, TimeProvider? clock = null, MemoryService? memory = null)
{
    public const int MaximumTextCharacters = 16000;

    /// <summary>Never throws except for cancellation: no conversation, no text or a broken judge is "unavailable" or a first-words judgement.</summary>
    public async Task<VoiceDirectionOutcome> JudgeAsync(Guid? conversationId, string text, CancellationToken cancellationToken, string? before = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaximumTextCharacters || before?.Length > MaximumTextCharacters) return VoiceDirectionOutcome.Unavailable;
        var messages = conversationId is { } id ? (await db.GetConversationWithMessagesAsync(id, cancellationToken))?.Messages.ToList() ?? [] : [];
        var excluded = memory is null || messages.Count == 0
            ? new HashSet<Guid>()
            : await memory.FindContextExcludedAsync(messages.Select(message => message.Id).ToArray(), cancellationToken);
        var talk = VoiceDirectionGate.OngoingTalk(messages
            .Where(message => !excluded.Contains(message.Id) && (message.Role == ChatRoles.User || message.Role == ChatRoles.Assistant))
            .OrderBy(message => message.CreatedAt).ThenBy(message => message.Id).ToList(), (clock ?? TimeProvider.System).GetUtcNow());
        return await gate.AttendAsync(talk, text.Trim(), before?.Trim() ?? "", cancellationToken);
    }
}
