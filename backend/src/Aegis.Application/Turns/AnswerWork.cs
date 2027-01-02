// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Turns;

public enum AnswerWorkEnd { Done, Spoken, Stopped, Failed }

/// <summary>Answer work still running. <c>Until</c> is the server bound plus a margin, so a phone can drop a lost end by itself.</summary>
public sealed record AnswerWorkItem(Guid Id, Guid ConversationId, string Phase, DateTimeOffset StartedAt, DateTimeOffset Until);

/// <summary>What a phone is told: ids and phase only, never text. Phase is thinking, researching, or an end (done, spoken, stopped, failed).</summary>
public sealed record AnswerWorkSignal(Guid WorkId, Guid ConversationId, string Phase, long Sequence, DateTimeOffset Until);

public interface IAnswerWorkSink { Task SendAsync(AnswerWorkSignal signal, CancellationToken ct); }

/// <summary>Report that an answer is being produced, whatever the origin (typed, hands-free, research, any node).</summary>
public interface IAnswerWork
{
    void Begin(Guid id, Guid conversationId, TimeSpan maxDuration, string phase = AnswerWorkTracker.Thinking);
    void End(Guid id, AnswerWorkEnd outcome);
    IReadOnlyList<AnswerWorkItem> Active();
}

/// <summary>
/// One source of "the Aegis is working on an answer for conversation X". Only work that outlives
/// <see cref="AnnounceAfter"/> is announced, but an announced work always gets an end signal.
/// </summary>
public sealed class AnswerWorkTracker(TimeProvider clock) : IAnswerWork
{
    public const string Thinking = "thinking", Researching = "researching";
    /// <summary>Any phase that is not a working phase ends the notice (done, spoken, stopped, failed).</summary>
    public static bool IsEnd(string phase) => phase is not (Thinking or Researching);
    // Quick answers (a few seconds) finish before a status would be read; flashing one is noise.
    public static readonly TimeSpan AnnounceAfter = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Margin = TimeSpan.FromMinutes(1);

    private sealed class Entry(AnswerWorkItem item, bool external)
    {
        public AnswerWorkItem Item = item;
        public bool External = external, Announced;
        public string? SentPhase;
        public AnswerWorkEnd? Ended;
        public long Sequence;
    }
    private readonly object gate = new();
    private readonly Dictionary<Guid, Entry> entries = [];

    public void Begin(Guid id, Guid conversationId, TimeSpan maxDuration, string phase = Thinking)
    {
        var now = clock.GetUtcNow();
        lock (gate) entries[id] = new(new(id, conversationId, phase, now, now + maxDuration + Margin), false);
    }

    public void End(Guid id, AnswerWorkEnd outcome)
    {
        lock (gate) if (entries.TryGetValue(id, out var entry)) entry.Ended ??= outcome;
    }

    public IReadOnlyList<AnswerWorkItem> Active()
    {
        lock (gate) return entries.Values.Where(e => e.Ended is null).Select(e => e.Item).ToList();
    }

    /// <summary>
    /// Merges work that lives elsewhere (research jobs in the database) and sends what changed.
    /// <paramref name="outcome"/> says how an external work that disappeared ended.
    /// </summary>
    public async Task TickAsync(IReadOnlyList<AnswerWorkItem> external, Func<Guid, Task<AnswerWorkEnd>> outcome, IAnswerWorkSink sink, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var lost = new List<Guid>();
        lock (gate)
        {
            var seen = external.Select(i => i.Id).ToHashSet();
            foreach (var item in external)
            {
                if (!entries.TryGetValue(item.Id, out var known)) entries[item.Id] = new(item, true);
                else if (known.External && known.Ended is null) known.Item = item;
            }
            lost.AddRange(entries.Values.Where(e => e.External && e.Ended is null && !seen.Contains(e.Item.Id)).Select(e => e.Item.Id));
        }
        var ended = new Dictionary<Guid, AnswerWorkEnd>();
        foreach (var id in lost) ended[id] = await outcome(id);
        var signals = new List<AnswerWorkSignal>();
        lock (gate)
        {
            foreach (var (id, end) in ended) if (entries.TryGetValue(id, out var e)) e.Ended ??= end;
            foreach (var entry in entries.Values.ToList())
            {
                // A work that outlives its bound is over; the phone drops it the same way.
                if (entry.Ended is null && now > entry.Item.Until) entry.Ended = AnswerWorkEnd.Stopped;
                if (entry.Ended is { } end)
                {
                    if (entry.Announced) signals.Add(Signal(entry, end.ToString().ToLowerInvariant()));
                    entries.Remove(entry.Item.Id);
                }
                else if (now - entry.Item.StartedAt >= AnnounceAfter && entry.SentPhase != entry.Item.Phase)
                {
                    entry.Announced = true; entry.SentPhase = entry.Item.Phase;
                    signals.Add(Signal(entry, entry.Item.Phase));
                }
            }
        }
        foreach (var signal in signals) await SendQuietly(sink, signal, ct);
    }

    private static AnswerWorkSignal Signal(Entry e, string phase) => new(e.Item.Id, e.Item.ConversationId, phase, ++e.Sequence, e.Item.Until);

    private static async Task SendQuietly(IAnswerWorkSink sink, AnswerWorkSignal signal, CancellationToken ct)
    {
        try { await sink.SendAsync(signal, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* the phone's own timeout and the reconcile on open cover a lost message */ }
    }
}

public static class AnswerWorkStreams
{
    /// <summary>Reports a directly streamed turn (hands-free) as answer work from its conversation event until the stream ends.</summary>
    public static async IAsyncEnumerable<Aegis.Application.Chat.ChatStreamEvent> TrackAnswerWork(
        this IAsyncEnumerable<Aegis.Application.Chat.ChatStreamEvent> events, IAnswerWork? work, Guid turnId, TimeSpan maxDuration,
        AnswerWorkEnd success, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var finished = false; var begun = false;
        try
        {
            await foreach (var streamEvent in events.WithCancellation(ct))
            {
                if (!begun && streamEvent.Type == "conversation" && streamEvent.ConversationId is { } id && id != Guid.Empty) { work?.Begin(turnId, id, maxDuration); begun = true; }
                yield return streamEvent;
            }
            finished = true;
        }
        finally { if (begun) work?.End(turnId, finished ? success : ct.IsCancellationRequested ? AnswerWorkEnd.Stopped : AnswerWorkEnd.Failed); }
    }
}
