// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
using System.Collections.Concurrent;
using System.Threading.Channels;
using Aegis.Application.Chat;
using Aegis.Application.Turns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aegis.Infrastructure.Chat;

/// <summary>
/// Owns a typed chat turn from acceptance to saved answer. The HTTP request only relays its events,
/// so a dropped connection leaves the turn running and its answer is saved on the server.
/// </summary>
public sealed class DetachedChatTurns(
    IServiceScopeFactory scopes,
    IActiveTurnRegistry turnRegistry,
    ILogger<DetachedChatTurns> logger,
    IAnswerWork? answerWork = null,
    TimeProvider? timeProvider = null) : IDetachedChatTurns, IHostedService
{
    // Same safety bound as a research job; the research limit (10 minutes) only removes the tools long before it.
    // shortcut: one fixed ceiling for every typed answer, not per model or tool chain.
    public static readonly TimeSpan DefaultMaxDuration = Aegis.Application.Tools.ResearchTimeLimit.SafetyBound;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<Guid, Running> running = new();
    private readonly CancellationTokenSource shutdown = new();

    /// <summary>Tests shorten it; production keeps <see cref="DefaultMaxDuration"/>.</summary>
    public TimeSpan MaxDuration { get; set; } = DefaultMaxDuration;

    public DetachedChatTurn Start(SendMessageRequest request)
    {
        var turnId = request.TurnId ?? throw new ArgumentException("A valid turnId is required for streaming chat.", nameof(request));
        // The bound is its own source on the injected clock, so tests move it by hand and the chat service can tell it from a stop.
        var bound = new CancellationTokenSource(MaxDuration, clock);
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token, bound.Token);
        var entry = new Running(turnId, cancellation, bound);
        if (!running.TryAdd(turnId, entry))
        {
            cancellation.Dispose();
            bound.Dispose();
            throw new TurnAlreadyUsedException();
        }
        entry.Completion = Task.Run(() => RunAsync(request, entry));
        return new DetachedChatTurn(turnId, entry.Events.Reader, entry.Completion, () => entry.ClientGone = true);
    }

    public IReadOnlyList<Guid> RunningTurnIds(Guid conversationId) =>
        running.Values.Where(entry => entry.ConversationId == conversationId).Select(entry => entry.TurnId).ToList();

    public async Task CancelConversationAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var entries = running.Values.Where(entry => entry.ConversationId == conversationId).ToList();
        foreach (var entry in entries)
        {
            entry.Deleted = true;
            TryCancel(entry);
        }
        await WaitQuietlyAsync(entries.Select(entry => entry.Completion), cancellationToken);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // Shutdown cancels every turn through the linked tokens, then waits briefly so answers already in progress can end cleanly.
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        shutdown.Cancel();
        await WaitQuietlyAsync(running.Values.Select(entry => entry.Completion).ToList(), cancellationToken);
    }

    private async Task RunAsync(SendMessageRequest request, Running entry)
    {
        CancellationTokenRegistration? link = null;
        var outcome = AnswerWorkEnd.Done;
        try
        {
            // The scope belongs to this turn alone: the request's scope is disposed when the HTTP response ends.
            await using var scope = scopes.CreateAsyncScope();
            var chat = scope.ServiceProvider.GetRequiredService<IChatService>();
            await foreach (var streamEvent in chat.StreamMessageAsync(request, entry.Cancellation.Token, entry.Bound.Token,
                           () => !entry.Deleted && (entry.ClientGone || shutdown.IsCancellationRequested)))
            {
                if (streamEvent.Type == "conversation")
                {
                    entry.ConversationId = streamEvent.ConversationId ?? Guid.Empty;
                    link ??= LinkExplicitCancellation(entry);
                    if (entry.ConversationId != Guid.Empty) answerWork?.Begin(entry.TurnId, entry.ConversationId, MaxDuration);
                }
                entry.Events.Writer.TryWrite(streamEvent);
            }
        }
        catch (OperationCanceledException) when (!shutdown.IsCancellationRequested && entry.Bound.IsCancellationRequested)
        {
            logger.LogWarning("Chat turn {TurnId} stopped at the duration limit.", entry.TurnId);
            outcome = AnswerWorkEnd.Failed;
            throw new TimeoutException("A resposta demorou mais do que o limite e foi interrompida.");
        }
        catch (OperationCanceledException) { outcome = AnswerWorkEnd.Stopped; throw; }
        catch { outcome = AnswerWorkEnd.Failed; throw; }
        finally
        {
            answerWork?.End(entry.TurnId, outcome);
            link?.Dispose();
            running.TryRemove(new KeyValuePair<Guid, Running>(entry.TurnId, entry));
            entry.Events.Writer.TryComplete();
            entry.Cancellation.Dispose();
            entry.Bound.Dispose();
        }
    }

    // A stop, a superseding turn or an edit cancels the registry's turn; the model call only observes this linked token.
    private CancellationTokenRegistration? LinkExplicitCancellation(Running entry)
    {
        var active = turnRegistry.Find(entry.TurnId);
        return active is null ? null : active.Cancellation.Token.Register(() => TryCancel(entry));
    }

    private static void TryCancel(Running entry)
    {
        try { entry.Cancellation.Cancel(); }
        catch (ObjectDisposedException) { /* The turn already ended and released its source. */ }
    }

    private static async Task WaitQuietlyAsync(IEnumerable<Task> tasks, CancellationToken cancellationToken)
    {
        try { await Task.WhenAll(tasks).WaitAsync(WaitLimit, cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A turn's own failure already reached its relay; the wait only bounds how long a caller holds on.
        }
    }

    private sealed class Running(Guid turnId, CancellationTokenSource cancellation, CancellationTokenSource bound)
    {
        public Guid TurnId { get; } = turnId;
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public CancellationTokenSource Bound { get; } = bound;
        public Guid ConversationId { get; set; }
        public volatile bool ClientGone;
        // The conversation is being deleted: nothing is saved for this turn any more.
        public volatile bool Deleted;
        public Task Completion { get; set; } = Task.CompletedTask;
        public Channel<ChatStreamEvent> Events { get; } = Channel.CreateUnbounded<ChatStreamEvent>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    }
}
