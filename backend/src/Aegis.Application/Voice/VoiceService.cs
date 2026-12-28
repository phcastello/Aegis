// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Common;
using Aegis.Application.Reminders;
using Aegis.Application.Sentinels;
using Aegis.Application.Turns;
using Aegis.Domain;

namespace Aegis.Application.Voice;

public sealed class VoiceService(
    IAegisDbContext dbContext,
    IActiveTurnRegistry turnRegistry,
    IAegisSpeechClient speechClient,
    VoiceStatusCache statusCache) : IVoiceService
{
    public async Task<ActiveTurn> RegisterTurnAsync(Guid turnId, Guid conversationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var registration = turnRegistry.RegisterAndGetSuperseded(turnId, conversationId);
        if (!string.IsNullOrWhiteSpace(registration.SupersededNativeSpeechRequestId))
        {
            await speechClient.CancelAsync(registration.SupersededNativeSpeechRequestId, CancellationToken.None);
        }

        foreach (var native in registration.SupersededSegmentRequestIds ?? [])
            await speechClient.CancelAsync(native, CancellationToken.None);
        return registration.Turn;
    }

    public async Task<VoiceStream> StartSegmentSpeechAsync(StartSegmentSpeechRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.TurnId == Guid.Empty || request.SpeechRequestId == Guid.Empty || request.AssistantMessageId == Guid.Empty || request.SegmentId == Guid.Empty || request.Sequence < 0)
            throw new ArgumentException("Valid segment identifiers are required.");
        var turn = turnRegistry.Find(request.TurnId) ?? throw new KeyNotFoundException("Unknown turn.");
        var segment = turnRegistry.FindSpeechSegment(request.TurnId, request.SegmentId)
            ?? throw new InvalidOperationException("The speech segment is not authorized.");
        var message = await dbContext.GetChatMessageAsync(request.AssistantMessageId, cancellationToken)
            ?? throw new KeyNotFoundException("Unknown assistant message.");
        if (segment.AssistantMessageId != message.Id || segment.Sequence != request.Sequence || message.Role != ChatRoles.Assistant ||
            message.ConversationId != turn.ConversationId || !turnRegistry.IsCurrent(turn.ConversationId, turn.TurnId))
            throw new InvalidOperationException("The segment does not belong to this turn.");
        var nativeId = NativeSpeechRequestId.Create();
        if (!turnRegistry.TryBeginSegmentSpeech(turn.TurnId, segment.Id, request.SpeechRequestId, nativeId))
            throw new InvalidOperationException("The segment was already requested, is out of order or exceeds queue capacity.");
        try
        {
            using var acquisition = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, turn.Cancellation.Token);
            var upstream = await speechClient.StreamSpeechAsync(new SpeechRequest(turn.TurnId, request.SpeechRequestId, nativeId,
                segment.SpokenContent ?? new SpeechTextFilter().Append(segment.Content), turn.ConversationId), acquisition.Token);
            if (!turnRegistry.IsCurrent(turn.ConversationId, turn.TurnId))
            {
                await upstream.DisposeAsync();
                throw new OperationCanceledException(turn.Cancellation.Token);
            }
            return new VoiceStream(turn.TurnId, request.SpeechRequestId, turn.Cancellation.Token, upstream);
        }
        catch
        {
            await CancelTurnAsync(turn.TurnId, "segment_speech_failed", CancellationToken.None);
            throw;
        }
    }

    public async Task<VoiceStream> StartSpeechAsync(StartSpeechRequest request, CancellationToken cancellationToken = default)
    {
        if (request.TurnId == Guid.Empty || request.SpeechRequestId == Guid.Empty || request.AssistantMessageId == Guid.Empty)
        {
            throw new ArgumentException("Valid turn, speech request, and assistant message identifiers are required.");
        }

        var message = await dbContext.GetChatMessageAsync(request.AssistantMessageId, cancellationToken)
            ?? throw new KeyNotFoundException("The assistant message was not found.");
        if (!string.Equals(message.Role, ChatRoles.Assistant, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Only Aegis messages can be spoken.");
        }

        var turn = turnRegistry.Find(request.TurnId);
        var playback = turn is null;
        if (turn is null)
        {
            // Replaying a saved message must not supersede the answer being written in this conversation.
            turn = turnRegistry.RegisterPlayback(request.TurnId, message.ConversationId);
            turnRegistry.TryTransition(turn.TurnId, TurnStatus.Created, TurnStatus.GeneratingText);
            if (!turnRegistry.TrySetTextCompleted(turn.TurnId, message.Id))
            {
                throw new OperationCanceledException(turn.Cancellation.Token);
            }
        }

        if (turn.ConversationId != message.ConversationId ||
            (turn.AssistantMessageId is { } knownMessage && knownMessage != message.Id) ||
            (playback ? !turnRegistry.IsActive(turn.TurnId) : !turnRegistry.IsCurrent(turn.ConversationId, turn.TurnId)))
        {
            throw new InvalidOperationException("The speech request does not belong to the active conversation turn.");
        }

        var nativeRequestId = NativeSpeechRequestId.Create();
        if (!turnRegistry.TryBeginSpeech(turn.TurnId, request.SpeechRequestId, nativeRequestId))
        {
            throw new InvalidOperationException("The turn is no longer eligible for speech.");
        }

        var spoken = SentinelNoticeSpeech.Read(message) ?? SpokenReminderMessage.TextForSpeech(message);
        // A typed answer speaks its announcement as soon as it is written, so the end speaks only what came after it.
        if (playback) turnRegistry.MarkAnnouncementSpoken(message.ConversationId, message.Id);
        else if (turnRegistry.SpokenAnnouncementText(turn.TurnId) is { } announced && spoken.StartsWith(announced, StringComparison.Ordinal))
            spoken = spoken[announced.Length..];
        try
        {
            var upstream = await speechClient.StreamSpeechAsync(
                new SpeechRequest(turn.TurnId, request.SpeechRequestId, nativeRequestId,
                    new SpeechTextFilter().Append(spoken),
                    message.ConversationId),
                turn.Cancellation.Token);
            if (!turnRegistry.TrySetStreamingAudio(turn.TurnId, request.SpeechRequestId))
            {
                await upstream.DisposeAsync();
                await speechClient.CancelAsync(nativeRequestId, CancellationToken.None);
                throw new OperationCanceledException(turn.Cancellation.Token);
            }

            return new VoiceStream(turn.TurnId, request.SpeechRequestId, turn.Cancellation.Token, upstream);
        }
        catch (OperationCanceledException) when (turn.Cancellation.IsCancellationRequested)
        {
            await speechClient.CancelAsync(nativeRequestId, CancellationToken.None);
            throw;
        }
        catch
        {
            turnRegistry.Fail(turn.TurnId);
            await speechClient.CancelAsync(nativeRequestId, CancellationToken.None);
            throw;
        }
    }

    public async Task<CancelTurnResult> CancelSpeechAsync(Guid speechRequestId, CancellationToken cancellationToken = default)
    {
        var turn = turnRegistry.FindBySpeechRequest(speechRequestId);
        if (turn is null)
        {
            return new CancelTurnResult(speechRequestId, "cancelled", false, true);
        }

        var cancellation = turnRegistry.CancelAndGetInfo(turn.TurnId, "speech_stop", cancellationToken);
        if (cancellation.Result.SpeechCancellationRequested && !string.IsNullOrWhiteSpace(cancellation.NativeSpeechRequestId))
        {
            await speechClient.CancelAsync(cancellation.NativeSpeechRequestId, CancellationToken.None);
        }

        foreach (var native in cancellation.SegmentNativeSpeechRequestIds ?? [])
            await speechClient.CancelAsync(native, CancellationToken.None);
        return cancellation.Result;
    }

    public async Task<CancelTurnResult> CancelTurnAsync(Guid turnId, string reason, CancellationToken cancellationToken = default)
    {
        var cancellation = turnRegistry.CancelAndGetInfo(turnId, reason, cancellationToken);
        if (cancellation.Result.SpeechCancellationRequested && !string.IsNullOrWhiteSpace(cancellation.NativeSpeechRequestId))
        {
            await speechClient.CancelAsync(cancellation.NativeSpeechRequestId, CancellationToken.None);
        }
        foreach (var native in cancellation.SegmentNativeSpeechRequestIds ?? [])
            await speechClient.CancelAsync(native, CancellationToken.None);
        return cancellation.Result;
    }

    public async Task<VoiceGenerationReceipt?> CancelVoiceGenerationAsync(Guid turnId, Guid sessionId, Guid? destination,
        CancellationToken cancellationToken = default)
    {
        var handoff = turnRegistry.BeginVoiceGenerationHandoff(turnId, sessionId, destination, cancellationToken);
        // Ownership and local invalidation are already committed together. Stop
        // only the unfinished native speech requests from that snapshot; do not
        // serially repeat a DELETE for every completed segment of a long reply.
        var cancellation = handoff.Cancellation;
        var nativeRequests = new List<string>(cancellation.SegmentNativeSpeechRequestIds ?? []);
        if (cancellation.Result.SpeechCancellationRequested && !string.IsNullOrWhiteSpace(cancellation.NativeSpeechRequestId))
            nativeRequests.Add(cancellation.NativeSpeechRequestId);
        await Task.WhenAll(nativeRequests.Distinct().Select(native => speechClient.CancelAsync(native, CancellationToken.None)));
        return handoff.Receipt;
    }

    public async Task CancelAllTurnsAsync(string reason, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cancellations = turnRegistry.BeginShutdownAndCancelAll(reason);
        foreach (var cancellation in cancellations)
        {
            foreach (var native in cancellation.SegmentNativeSpeechRequestIds ?? [])
                await speechClient.CancelAsync(native, CancellationToken.None);
            if (cancellation.Result.SpeechCancellationRequested && !string.IsNullOrWhiteSpace(cancellation.NativeSpeechRequestId))
            {
                await speechClient.CancelAsync(cancellation.NativeSpeechRequestId, CancellationToken.None);
            }
        }
    }

    public bool TryCompleteTurnWithoutSpeech(Guid turnId) => turnRegistry.TryCompleteWithoutSpeech(turnId);

    public void CompleteSpeech(Guid speechRequestId)
    {
        var turn = turnRegistry.FindBySpeechRequest(speechRequestId);
        if (turn is not null && !turn.Cancellation.IsCancellationRequested)
        {
            if (turnRegistry.CompleteSegmentSpeech(speechRequestId)) return;
            turnRegistry.Complete(turn.TurnId);
        }
    }

    public void FailSpeech(Guid speechRequestId)
    {
        var turn = turnRegistry.FindBySpeechRequest(speechRequestId);
        if (turn is not null) turnRegistry.Fail(turn.TurnId);
    }

    public Task<SpeechServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
        statusCache.GetAsync(cancellationToken);
}

public static class NativeSpeechRequestId
{
    private const string Crockford32 = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    // Native IDs are actual ULIDs; browser UUIDs remain the public correlation IDs.
    public static string Create()
    {
        Span<byte> bytes = stackalloc byte[16];
        var milliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (var index = 5; index >= 0; index--)
        {
            bytes[index] = (byte)(milliseconds & 0xff);
            milliseconds >>= 8;
        }
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes[6..]);

        Span<char> result = stackalloc char[26];
        var buffer = 0;
        var bits = 2; // ULID is 128 bits represented in 26 base32 characters.
        var byteIndex = 0;
        for (var index = 0; index < result.Length; index++)
        {
            while (bits < 5)
            {
                buffer = (buffer << 8) | bytes[byteIndex++];
                bits += 8;
            }
            bits -= 5;
            result[index] = Crockford32[(buffer >> bits) & 31];
            buffer &= (1 << bits) - 1;
        }
        return new string(result);
    }
}
