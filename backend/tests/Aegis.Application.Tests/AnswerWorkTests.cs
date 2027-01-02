// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Chat;
using Aegis.Application.Turns;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class AnswerWorkTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Sink : IAnswerWorkSink
    {
        public readonly List<AnswerWorkSignal> Sent = [];
        public bool Fail;
        public Task SendAsync(AnswerWorkSignal signal, CancellationToken ct) { if (Fail) throw new InvalidOperationException("push down"); Sent.Add(signal); return Task.CompletedTask; }
    }
    private static readonly Func<Guid, Task<AnswerWorkEnd>> Stopped = _ => Task.FromResult(AnswerWorkEnd.Stopped);
    private static Task Tick(AnswerWorkTracker t, Sink s, params AnswerWorkItem[] external) => t.TickAsync(external, Stopped, s, default);

    [Fact]
    public async Task Short_answers_are_never_announced_and_send_nothing_at_the_end()
    {
        var clock = new Clock(); var tracker = new AnswerWorkTracker(clock); var sink = new Sink(); var id = Guid.NewGuid();
        tracker.Begin(id, Guid.NewGuid(), TimeSpan.FromMinutes(10));
        clock.Now += TimeSpan.FromSeconds(4); await Tick(tracker, sink);
        tracker.End(id, AnswerWorkEnd.Done); await Tick(tracker, sink);
        Assert.Empty(sink.Sent); Assert.Empty(tracker.Active());
    }

    [Theory]
    [InlineData(AnswerWorkEnd.Done, "done")]
    [InlineData(AnswerWorkEnd.Spoken, "spoken")]
    [InlineData(AnswerWorkEnd.Stopped, "stopped")]
    [InlineData(AnswerWorkEnd.Failed, "failed")]
    public async Task A_long_answer_is_announced_once_and_always_gets_its_end(AnswerWorkEnd end, string phase)
    {
        var clock = new Clock(); var tracker = new AnswerWorkTracker(clock); var sink = new Sink(); var id = Guid.NewGuid(); var conversation = Guid.NewGuid();
        tracker.Begin(id, conversation, TimeSpan.FromMinutes(10));
        clock.Now += TimeSpan.FromSeconds(6); await Tick(tracker, sink); await Tick(tracker, sink);
        tracker.End(id, end); await Tick(tracker, sink);
        Assert.Equal(["thinking", phase], sink.Sent.Select(s => s.Phase));
        Assert.Equal([1L, 2L], sink.Sent.Select(s => s.Sequence));
        Assert.All(sink.Sent, s => { Assert.Equal(id, s.WorkId); Assert.Equal(conversation, s.ConversationId); });
        Assert.True(sink.Sent[0].Until > clock.Now + TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task A_failed_push_does_not_stop_the_end_from_being_sent_later()
    {
        var clock = new Clock(); var tracker = new AnswerWorkTracker(clock); var sink = new Sink { Fail = true }; var id = Guid.NewGuid();
        tracker.Begin(id, Guid.NewGuid(), TimeSpan.FromMinutes(10));
        clock.Now += TimeSpan.FromSeconds(6); await Tick(tracker, sink);
        sink.Fail = false; tracker.End(id, AnswerWorkEnd.Done); await Tick(tracker, sink);
        Assert.Equal(["done"], sink.Sent.Select(s => s.Phase));
    }

    [Fact]
    public async Task Research_that_survives_a_restart_is_announced_and_its_end_comes_from_its_final_state()
    {
        var clock = new Clock(); var sink = new Sink(); var id = Guid.NewGuid(); var conversation = Guid.NewGuid();
        var item = new AnswerWorkItem(id, conversation, AnswerWorkTracker.Researching, clock.Now - TimeSpan.FromMinutes(2), clock.Now + TimeSpan.FromMinutes(20));
        var restarted = new AnswerWorkTracker(clock);
        await Tick(restarted, sink, item);
        await restarted.TickAsync([], _ => Task.FromResult(AnswerWorkEnd.Done), sink, default);
        Assert.Equal(["researching", "done"], sink.Sent.Select(s => s.Phase));
    }

    [Fact]
    public async Task Work_past_its_bound_is_ended_so_nothing_stays_announced_forever()
    {
        var clock = new Clock(); var tracker = new AnswerWorkTracker(clock); var sink = new Sink(); var id = Guid.NewGuid();
        tracker.Begin(id, Guid.NewGuid(), TimeSpan.FromMinutes(1));
        clock.Now += TimeSpan.FromSeconds(6); await Tick(tracker, sink);
        clock.Now += TimeSpan.FromMinutes(3); await Tick(tracker, sink);
        Assert.Equal(["thinking", "stopped"], sink.Sent.Select(s => s.Phase));
    }

    private static async IAsyncEnumerable<ChatStreamEvent> Events(Guid conversation, bool fail)
    {
        yield return new ChatStreamEvent("conversation", ConversationId: conversation);
        await Task.Yield();
        if (fail) throw new InvalidOperationException("model down");
    }

    [Fact]
    public async Task A_hands_free_stream_is_tracked_from_its_conversation_event_to_its_end()
    {
        var clock = new Clock(); var tracker = new AnswerWorkTracker(clock); var turn = Guid.NewGuid();
        await foreach (var _ in Events(Guid.NewGuid(), false).TrackAnswerWork(tracker, turn, TimeSpan.FromMinutes(10), AnswerWorkEnd.Spoken)) Assert.Single(tracker.Active());
        Assert.Empty(tracker.Active());
        var failing = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { await foreach (var _ in Events(Guid.NewGuid(), true).TrackAnswerWork(tracker, failing, TimeSpan.FromMinutes(10), AnswerWorkEnd.Spoken)) { } });
        Assert.Empty(tracker.Active());
    }
}
