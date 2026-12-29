// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Voice.Transcription;

/// <summary>Creates a server-only connection; provider credentials never enter the native contract.</summary>
public interface IRealtimeTranscriptionConnector
{
    Task<WebSocket> ConnectAsync(Uri uri, string apiKey, CancellationToken cancellationToken);
}

public sealed class RealtimeTranscriptionConnector : IRealtimeTranscriptionConnector
{
    public async Task<WebSocket> ConnectAsync(Uri uri, string apiKey, CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("xi-api-key", apiKey);
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        try { await socket.ConnectAsync(uri, cancellationToken); return socket; }
        catch { socket.Dispose(); throw; }
    }
}

public sealed class RealtimeTranscriptionException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>Commits is the number of answers sent in a check session (0 for a command turn); metrics never carry text.</summary>
public sealed record RealtimeTranscriptionResult(long AudioBytes, long CommitMilliseconds, int ConfirmedSegments, bool DigitalSilence, int Commits = 0);

/// <summary>
/// One bounded local turn, manual commit only. This transport has no reference to chat or tools.
/// A provider committed segment is accumulated; only a local commit can authorize a final result.
/// A check session (mode=check) is a separate shape: literal text, several commits, one answer per commit.
/// </summary>
public sealed class ElevenLabsRealtimeTranscription(
    IRealtimeTranscriptionConnector connector,
    IOptions<ElevenLabsSttOptions> providerOptions,
    IOptions<SttOptions> options)
{
    public const string Model = "scribe_v2_realtime";
    public const int MinimumAudioBytes = 2;
    public const int MaximumAudioBytes = 23 * 16000 * 2;
    // Long speech: the client commits a segment (checkpoint) every ~30 s at most; each segment and the whole turn have their own limit.
    public const int MaximumLongSegmentBytes = 36 * 16000 * 2;
    public const int MaximumLongAudioBytes = 125 * 16000 * 2;
    // Measured: partials come about every second, with 2.1 s at most between two.
    private const int RecentPartialMs = 3000;
    public const int MaximumCheckpoints = 6;
    // Early looks (about 5 s and 10 s) only count words; a client that does not see "looks" in ready never sends one.
    public const int MaximumLooks = 4;
    public static readonly TimeSpan LongTurnLimit = TimeSpan.FromSeconds(135);
    public const int MaximumFrameBytes = 64000;
    public const int MaximumTextCharacters = 16000;
    // The provider closes the session with commit_throttled below 0.3 s of new audio since the last commit.
    public const int MinimumCheckCommitBytes = 300 * 16 * 2;
    public const int MaximumCheckAudioBytes = 8 * 16000 * 2;
    public const int MaximumCheckCommits = 6;
    public static readonly TimeSpan CheckTurnLimit = TimeSpan.FromSeconds(15);
    public bool IsConfigured => options.Value.Enabled && options.Value.RealtimeEnabled &&
        options.Value.PrimaryProvider.Equals("elevenlabs", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(providerOptions.Value.ApiKey);

    public Uri ProviderUri(bool check = false)
    {
        var baseUri = new Uri(providerOptions.Value.BaseUrl.TrimEnd('/') + "/");
        if (baseUri.Scheme is not ("https" or "http")) throw new RealtimeTranscriptionException("provider_unavailable");
        var builder = new UriBuilder(new Uri(baseUri, "v1/speech-to-text/realtime")) {
            Scheme = baseUri.Scheme == "https" ? "wss" : "ws",
            Query = "model_id=" + Model + "&audio_format=pcm_16000&commit_strategy=manual&include_timestamps=false&include_language_detection=false&no_verbatim=" + (check ? "false" : "true") + "&language_code=" +
                Uri.EscapeDataString(Language(options.Value.Language))
        };
        return builder.Uri;
    }

    public async Task<RealtimeTranscriptionResult> RunAsync(WebSocket client, Guid requestId,
        Func<CancellationToken, Task> authorizeFinal, CancellationToken cancellationToken, bool check = false)
    {
        using var wholeTurn = new CancellationTokenSource(check ? CheckTurnLimit : TimeSpan.FromSeconds(40));
        using var commitDeadline = new CancellationTokenSource();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, wholeTurn.Token, commitDeadline.Token);
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        connect.CancelAfter(TimeSpan.FromSeconds(8));
        using var upstream = await connector.ConnectAsync(ProviderUri(check), providerOptions.Value.ApiKey, connect.Token);
        var upstreamStopped = false;
        void StopUpstream()
        {
            if (upstreamStopped) return;
            upstreamStopped = true;
            try { upstream.Abort(); }
            catch (ObjectDisposedException) { } // A remote disconnect may already have released it.
        }
        try
        {
            using (var started = await ReceiveJson(upstream, 32768, connect.Token))
            {
                var root = started.RootElement;
                if (Type(root) != "session_started") throw new RealtimeTranscriptionException("provider_unavailable");
                if (!root.TryGetProperty("config", out var config) || !ManualCommit(config) ||
                    !config.TryGetProperty("sample_rate", out var rate) || rate.GetInt32() != 16000 ||
                    !config.TryGetProperty("model_id", out var model) || model.GetString() != Model)
                    throw new RealtimeTranscriptionException("provider_configuration_mismatch");
            }
            // longSpeech: this server accepts checkpoints and up to two minutes; a client that does not see it stops at 20 s.
            await SendJson(client, new { type = "ready", transcriptionRequestId = requestId,
                model = Model, minAudioMilliseconds = 0, longSpeech = !check, looks = !check }, session.Token);
            var committed = 0;
            long audioBytes = 0;
            var hasSignal = false;
            var confirmedSilence = new TaskCompletionSource<(string Text, int Count)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var commitClock = new System.Diagnostics.Stopwatch();
            var answers = 0;
            var awaiting = false;
            long lastCommitBytes = 0;
            var checkpoints = 0;
            var looks = 0;
            // Words of the committed segments and of the one being spoken, only as numbers: partial text is never forwarded or kept.
            var committedWords = 0;
            var partialWords = 0;
            // When the provider last sent a partial or a commit after the previous look (0: never); without a recent one a count proves nothing.
            var heardAt = 0L;
            var awaitingCheckpoint = false;
            var finalSent = false;
            var text = new StringBuilder();
            var segments = 0;
            using var commitGate = new SemaphoreSlim(1);
            var input = SendInput();
            var output = ReceiveOutput();
            try
            {
                var first = await Task.WhenAny(input, output, confirmedSilence.Task);
                // Input only completes normally on disconnect; commit keeps monitoring client cancellation.
                if (first == input)
                {
                    await input;
                    // A check ends by the client closing: that is its normal end, not a failure.
                    if (check) return new(audioBytes, commitClock.ElapsedMilliseconds, answers, !hasSignal, answers);
                    throw new RealtimeTranscriptionException("client_disconnected");
                }
                var result = first == confirmedSilence.Task ? await confirmedSilence.Task : await output;
                await authorizeFinal(session.Token);
                await SendJson(client, new { type = "final", transcriptionRequestId = requestId, text = result.Text }, session.Token);
                return new(audioBytes, commitClock.ElapsedMilliseconds, result.Count, !hasSignal);
            }
            finally
            {
                session.Cancel();
                StopUpstream();
                try { await Task.WhenAll(input, output); }
                catch (Exception e) when (e is OperationCanceledException or WebSocketException or RealtimeTranscriptionException or JsonException or IOException or ObjectDisposedException) { }
            }

            async Task SendInput()
            {
                while (true)
                {
                    var (kind, payload) = await ReceiveMessage(client, MaximumFrameBytes, session.Token);
                    if (kind == WebSocketMessageType.Close) return;
                    if (!check && Volatile.Read(ref committed) != 0) throw new RealtimeTranscriptionException("already_committed");
                    if (kind == WebSocketMessageType.Binary)
                    {
                        if (payload.Length == 0 || payload.Length % 2 != 0) throw new RealtimeTranscriptionException("invalid_audio");
                        audioBytes += payload.Length;
                        if (check ? audioBytes > MaximumCheckAudioBytes
                            : audioBytes > MaximumLongAudioBytes || audioBytes - lastCommitBytes > (checkpoints > 0 ? MaximumLongSegmentBytes : MaximumAudioBytes))
                            throw new RealtimeTranscriptionException("audio_limit_exceeded");
                        // Only exact digital silence is unambiguously empty.
                        // A quiet/nonzero sample or noise is not classified here.
                        if (!hasSignal) hasSignal = payload.AsSpan().IndexOfAnyExcept((byte)0) >= 0;
                        await SendAudio(upstream, payload, false, session.Token);
                        continue;
                    }
                    using var message = JsonDocument.Parse(payload);
                    if (!message.RootElement.TryGetProperty("type", out var type) ||
                        type.GetString() is not ("commit" or "checkpoint" or "look") || message.RootElement.EnumerateObject().Count() != 1 ||
                        (check && type.GetString() is "checkpoint" or "look"))
                        throw new RealtimeTranscriptionException("invalid_commit");
                    if (check) { await CheckCommit(); continue; }
                    if (type.GetString() == "checkpoint") { await Checkpoint(); continue; }
                    if (type.GetString() == "look") { await Look(); continue; }
                    if (audioBytes < MinimumAudioBytes) throw new RealtimeTranscriptionException("audio_too_short");
                    await authorizeFinal(session.Token);
                    await commitGate.WaitAsync(session.Token);
                    try
                    {
                        commitClock.Start();
                        if (!hasSignal)
                        {
                            // No recognizer should guess words from zero PCM.
                            // Finish locally, still after identity authorization.
                            Volatile.Write(ref committed, 1);
                            confirmedSilence.TrySetResult(("", 0));
                            continue;
                        }
                        // The last segment too short for the provider: the checkpoints already hold the text.
                        if (checkpoints > 0 && lastCommitBytes > 0 && audioBytes - lastCommitBytes < MinimumCheckCommitBytes)
                        {
                            Volatile.Write(ref committed, 1);
                            if (!awaitingCheckpoint) confirmedSilence.TrySetResult((text.ToString(), segments));
                            commitDeadline.CancelAfter(TimeSpan.FromSeconds(10));
                            continue;
                        }
                        await SendAudio(upstream, [], true, session.Token);
                        finalSent = true;
                        Volatile.Write(ref committed, 1);
                        commitDeadline.CancelAfter(TimeSpan.FromSeconds(10));
                    }
                    finally { commitGate.Release(); }
                }
            }
            // Commits what was said so far, keeps listening, and answers with the text so far for the direction check.
            async Task Checkpoint()
            {
                await authorizeFinal(session.Token);
                await commitGate.WaitAsync(session.Token);
                try
                {
                    if (awaitingCheckpoint || checkpoints >= MaximumCheckpoints) throw new RealtimeTranscriptionException(awaitingCheckpoint ? "commit_overlap" : "commit_limit");
                    checkpoints++;
                    wholeTurn.CancelAfter(LongTurnLimit);
                    // Too little new audio would close the provider session; zero PCM never needs a commit.
                    if (audioBytes - lastCommitBytes < MinimumCheckCommitBytes || !hasSignal)
                    {
                        await SendJson(client, new { type = "checkpoint", transcriptionRequestId = requestId, commit = checkpoints, text = text.ToString(), skipped = true }, session.Token);
                        return;
                    }
                    lastCommitBytes = audioBytes;
                    awaitingCheckpoint = true;
                    await SendAudio(upstream, [], true, session.Token);
                }
                finally { commitGate.Release(); }
            }
            // Answers with how many words were heard so far, committed or not; null when the provider said nothing recent since the previous look.
            // It commits nothing, so no word is split.
            async Task Look()
            {
                await authorizeFinal(session.Token);
                await commitGate.WaitAsync(session.Token);
                try
                {
                    if (looks >= MaximumLooks) throw new RealtimeTranscriptionException("look_limit");
                    looks++;
                    await SendJson(client, new { type = "look", transcriptionRequestId = requestId, look = looks,
                        words = Environment.TickCount64 - Interlocked.Exchange(ref heardAt, 0) > RecentPartialMs ? (int?)null : Volatile.Read(ref committedWords) + Volatile.Read(ref partialWords) }, session.Token);
                }
                finally { commitGate.Release(); }
            }
            async Task CheckCommit()
            {
                await authorizeFinal(session.Token);
                await commitGate.WaitAsync(session.Token);
                try
                {
                    // One answer per commit, in order: the client waits for an answer before the next commit.
                    if (awaiting || answers >= MaximumCheckCommits) throw new RealtimeTranscriptionException(awaiting ? "commit_overlap" : "commit_limit_exceeded");
                    commitClock.Restart();
                    var tooLittle = audioBytes - lastCommitBytes < MinimumCheckCommitBytes;
                    // Too little new audio would make the provider close the session; zero PCM never needs it.
                    if (tooLittle || !hasSignal)
                    {
                        answers++;
                        await SendJson(client, new { type = "text", transcriptionRequestId = requestId, commit = answers, text = "", skipped = tooLittle ? "too_little_audio" : "silence" }, session.Token);
                        return;
                    }
                    lastCommitBytes = audioBytes;
                    awaiting = true;
                    await SendAudio(upstream, [], true, session.Token);
                }
                finally { commitGate.Release(); }
            }
            async Task<(string Text, int Count)> ReceiveOutput()
            {
                while (true)
                {
                    using var message = await ReceiveJson(upstream, 65536, session.Token);
                    var root = message.RootElement;
                    var type = Type(root);
                    // Partial text is a guess that is never forwarded, stored, logged or used; only how many words it has, for a look.
                    if (type == "partial_transcript")
                    {
                        if (!check && root.TryGetProperty("text", out var partial) && partial.ValueKind == JsonValueKind.String)
                        {
                            Volatile.Write(ref partialWords, WordCount(partial.GetString()!));
                            Volatile.Write(ref heardAt, Environment.TickCount64);
                        }
                        continue;
                    }
                    // The provider emits a second representation of each segment when timestamps
                    // are enabled. Never append both, and never deduplicate by text ("não, não").
                    if (type == "committed_transcript_with_timestamps") continue;
                    if (type != "committed_transcript") throw new RealtimeTranscriptionException(check ? ProviderErrorCode(type) : "provider_transcription_failed");
                    if (!root.TryGetProperty("text", out var textValue) || textValue.ValueKind != JsonValueKind.String)
                        throw new RealtimeTranscriptionException("provider_transcription_failed");
                    var segment = textValue.GetString()!.Trim();
                    if (check)
                    {
                        if (segment.Length > MaximumTextCharacters) throw new RealtimeTranscriptionException("transcript_limit_exceeded");
                        await authorizeFinal(session.Token);
                        await commitGate.WaitAsync(session.Token);
                        try
                        {
                            // A commit nobody asked for must not turn into text for the client.
                            if (!awaiting) throw new RealtimeTranscriptionException("provider_transcription_failed");
                            awaiting = false;
                            answers++;
                            await SendJson(client, new { type = "text", transcriptionRequestId = requestId, commit = answers, text = segment }, session.Token);
                        }
                        finally { commitGate.Release(); }
                        continue;
                    }
                    Volatile.Write(ref partialWords, 0);
                    if (segment.Length > 0)
                    {
                        if (text.Length > 0) text.Append(' ');
                        text.Append(segment);
                        Volatile.Write(ref committedWords, committedWords + WordCount(segment));
                        if (text.Length > MaximumTextCharacters || ++segments > 32) throw new RealtimeTranscriptionException("transcript_limit_exceeded");
                    }
                    Volatile.Write(ref heardAt, Environment.TickCount64);
                    await commitGate.WaitAsync(session.Token);
                    try
                    {
                        // The answer to a checkpoint comes before the final one, in order: it never ends the turn.
                        if (awaitingCheckpoint)
                        {
                            awaitingCheckpoint = false;
                            await SendJson(client, new { type = "checkpoint", transcriptionRequestId = requestId, commit = checkpoints, text = text.ToString() }, session.Token);
                            if (Volatile.Read(ref committed) != 0 && !finalSent) return (text.ToString(), segments);
                            continue;
                        }
                        if (Volatile.Read(ref committed) != 0)
                            return hasSignal ? (text.ToString(), segments) : ("", 0);
                    }
                    finally { commitGate.Release(); }
                }
            }
        }
        finally { StopUpstream(); }
    }

    // Only the provider's documented throttling codes get their own code; the rest stays one sanitized code.
    private static string ProviderErrorCode(string? type) => type switch
    {
        "commit_throttled" => "commit_throttled",
        "rate_limited" => "provider_rate_limited",
        "session_time_limit_exceeded" => "provider_session_time_limit",
        _ => "provider_transcription_failed"
    };
    private static int WordCount(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
    private static string Language(string language) => language.Trim().ToLowerInvariant() switch { "por" or "pt-br" => "pt", _ => language.Trim() };
    private static bool ManualCommit(JsonElement config) =>
        config.TryGetProperty("commit_strategy", out var strategy) ? strategy.GetString() == "manual" :
        config.TryGetProperty("vad_commit_strategy", out var vad) && vad.ValueKind == JsonValueKind.False;
    private static string? Type(JsonElement message) => message.TryGetProperty("message_type", out var type) ? type.GetString() : null;
    private static Task SendAudio(WebSocket socket, byte[] audio, bool commit, CancellationToken ct) =>
        SendJson(socket, new { message_type = "input_audio_chunk", audio_base_64 = Convert.ToBase64String(audio), commit, sample_rate = 16000 }, ct);
    public static Task SendJson(WebSocket socket, object value, CancellationToken ct) =>
        socket.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(value)), WebSocketMessageType.Text, true, ct);
    private static async Task<JsonDocument> ReceiveJson(WebSocket socket, int maximum, CancellationToken ct)
    {
        var (type, payload) = await ReceiveMessage(socket, maximum, ct);
        if (type != WebSocketMessageType.Text) throw new RealtimeTranscriptionException("provider_disconnected");
        return JsonDocument.Parse(payload);
    }
    private static async Task<(WebSocketMessageType Type, byte[] Payload)> ReceiveMessage(WebSocket socket, int maximum, CancellationToken ct)
    {
        using var message = new MemoryStream();
        var buffer = new byte[Math.Min(maximum, 8192)];
        WebSocketMessageType? kind = null;
        while (true)
        {
            var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (part.MessageType == WebSocketMessageType.Close) return (part.MessageType, []);
            if (kind.HasValue && kind != part.MessageType) throw new RealtimeTranscriptionException("invalid_message");
            kind = part.MessageType;
            if (message.Length + part.Count > maximum) throw new RealtimeTranscriptionException("frame_limit_exceeded");
            message.Write(buffer, 0, part.Count);
            if (part.EndOfMessage) return (part.MessageType, message.ToArray());
        }
    }
}
