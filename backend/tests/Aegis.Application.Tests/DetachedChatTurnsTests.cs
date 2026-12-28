// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
using Aegis.Application.Chat;
using Aegis.Application.Tools;
using Aegis.Application.Turns;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Chat;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class DetachedChatTurnsTests
{
    // The first test is the proof: before the detached turn, a dropped reader cancelled the model call and nothing was saved.
    [Fact]
    public async Task DroppedConnectionKeepsTheTurnRunningAndSavesItsAnswer()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var gate = new TaskCompletionSource();
        h.Loop.Gate = gate.Task;
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var turns = CreateTurns(h);

        var turn = turns.Start(TypedRequest(conversationId, "NOVA"));
        using var dropped = new CancellationTokenSource();
        var reader = ReadUntilDropped(turn, dropped.Token);
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Contains(turn.TurnId));

        dropped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader);
        await Task.Delay(50);
        Assert.Contains(turn.TurnId, turns.RunningTurnIds(conversationId));

        gate.SetResult();
        await turn.Completion;

        Assert.Empty(turns.RunningTurnIds(conversationId));
        var answers = (await h.VisibleAsync(conversationId)).Where(m => m.Role == "assistant").Select(m => m.Content).ToArray();
        Assert.Equal(new[] { "Parcial" }, answers);
    }

    // The real controller path: the client reads the relay, leaves, and the turn still saves its answer, once.
    [Fact]
    public async Task ControllerRelayKeepsTheTurnRunningAfterTheClientDropsAndSavesTheAnswerOnce()
    {
        var gate = new TaskCompletionSource();
        await using var h = await ChatEditHarness.CreateAsync();
        h.Loop.Gate = gate.Task;
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var turns = CreateTurns(h);
        var controller = new Aegis.Api.Controllers.ChatController(h.Chat, null!, NullLogger<Aegis.Api.Controllers.ChatController>.Instance, turns)
        { ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() } };
        await using var body = new MemoryStream();
        controller.Response.Body = body;
        using var client = new CancellationTokenSource();

        var request = controller.StreamMessage(TypedRequest(conversationId, "NOVA"), client.Token);
        await WaitUntilAsync(() => body.Length > 0 && turns.RunningTurnIds(conversationId).Count == 1);
        client.Cancel();
        await request;
        await Task.Delay(50);
        Assert.Single(turns.RunningTurnIds(conversationId));

        gate.SetResult();
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Count == 0);
        var answers = (await h.VisibleAsync(conversationId)).Where(m => m.Role == "assistant").Select(m => m.Content).ToList();
        Assert.Equal(["Parcial"], answers);
    }

    [Fact]
    public async Task ExplicitStopCancelsTheRunningModelCallAndSavesNoAnswer()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        h.Loop.Gate = new TaskCompletionSource().Task;
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var turns = CreateTurns(h);

        var turn = turns.Start(TypedRequest(conversationId, "NOVA"));
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Contains(turn.TurnId));

        // Same path as DELETE /api/chat/turns/{id}.
        var result = h.Registry.CancelAndGetInfo(turn.TurnId, "user_stop").Result;
        Assert.True(result.LlmCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn.Completion);

        Assert.Empty(turns.RunningTurnIds(conversationId));
        Assert.DoesNotContain("assistant", (await h.VisibleAsync(conversationId)).Select(m => m.Role));
    }

    [Fact]
    public async Task DeletingTheConversationCancelsItsRunningTurn()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        h.Loop.Gate = new TaskCompletionSource().Task;
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var turns = CreateTurns(h);

        var turn = turns.Start(TypedRequest(conversationId, "NOVA"));
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Contains(turn.TurnId));

        await turns.CancelConversationAsync(conversationId, CancellationToken.None);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn.Completion);
        Assert.Empty(turns.RunningTurnIds(conversationId));
    }

    [Fact]
    public async Task SameTurnIdIsRefusedWhileItRuns()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var gate = new TaskCompletionSource();
        h.Loop.Gate = gate.Task;
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var turns = CreateTurns(h);
        var request = TypedRequest(conversationId, "NOVA");

        var turn = turns.Start(request);
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Contains(turn.TurnId));
        Assert.Throws<TurnAlreadyUsedException>(() => turns.Start(request));

        gate.SetResult();
        await turn.Completion;
        Assert.Equal(1, (await h.VisibleAsync(conversationId)).Count(m => m.Role == "assistant"));
    }

    [Fact]
    public void TheSafetyBoundIsTwentyMinutesLikeAResearchJob() =>
        Assert.Equal(TimeSpan.FromMinutes(20), DetachedChatTurns.DefaultMaxDuration);

    [Fact]
    public async Task AtTheSafetyBoundTheTextAlreadyWrittenStaysAsAnIncompleteAnswerWithTheFixedSentence()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        h.Loop.Gate = new TaskCompletionSource().Task;
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var turns = CreateTurns(h, clock);

        var turn = turns.Start(TypedRequest(conversationId, "NOVA"));
        await foreach (var streamEvent in turn.Events.ReadAllAsync())
            if (streamEvent.Type == "token") break;
        // Just before the bound nothing happens; at the bound the clock, not real time, ends the turn.
        clock.Advance(DetachedChatTurns.DefaultMaxDuration - TimeSpan.FromSeconds(1));
        Assert.False(turn.Completion.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAsync<TimeoutException>(() => turn.Completion);
        Assert.Empty(turns.RunningTurnIds(conversationId));
        var answers = (await h.VisibleAsync(conversationId)).Where(m => m.Role == "assistant").Select(m => m.Content).ToList();
        Assert.Equal(["Parcial\n\n" + ResearchTimeLimit.SafetyBoundNotice], answers);
    }

    [Fact]
    public async Task ServerShutdownEndsRunningTurns()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        h.Loop.Gate = new TaskCompletionSource().Task;
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var turns = CreateTurns(h);

        var turn = turns.Start(TypedRequest(conversationId, "NOVA"));
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Contains(turn.TurnId));

        await turns.StopAsync(CancellationToken.None);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn.Completion);
    }

    private static async Task<List<string>> AssistantAsync(ChatEditHarness h, Guid conversationId) =>
        (await h.VisibleAsync(conversationId)).Where(m => m.Role == "assistant").Select(m => m.Content).ToList();

    // The relay of the real controller, then the client leaves while the model is still working.
    private static async Task<(DetachedChatTurns Turns, TaskCompletionSource Gate, Task Request)> StartAndLeaveAsync(ChatEditHarness h, Guid conversationId)
    {
        var gate = new TaskCompletionSource();
        h.Loop.Gate = gate.Task;
        var turns = CreateTurns(h);
        var controller = new Aegis.Api.Controllers.ChatController(h.Chat, null!, NullLogger<Aegis.Api.Controllers.ChatController>.Instance, turns)
        { ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() } };
        var body = new MemoryStream();
        controller.Response.Body = body;
        var client = new CancellationTokenSource();
        var request = controller.StreamMessage(TypedRequest(conversationId, "NOVA"), client.Token);
        await WaitUntilAsync(() => body.Length > 0 && turns.RunningTurnIds(conversationId).Count == 1);
        client.Cancel();
        await request;
        await Task.Delay(50);
        return (turns, gate, request);
    }

    [Fact]
    public async Task AProviderFailureAfterTheAppLeftSavesTheTextWrittenAndOneSentence()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var (turns, gate, _) = await StartAndLeaveAsync(h, conversationId);

        gate.SetException(new InvalidOperationException("provider failed"));
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Count == 0);

        Assert.Equal(["Parcial\n\n" + ResearchTimeLimit.FailureNotice], await AssistantAsync(h, conversationId));
    }

    [Fact]
    public async Task AProviderFailureWhileTheAppIsStillReadingSavesNothingSoTheErrorIsShownOnce()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var gate = new TaskCompletionSource();
        h.Loop.Gate = gate.Task;
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var turns = CreateTurns(h);

        var turn = turns.Start(TypedRequest(conversationId, "NOVA"));
        await foreach (var streamEvent in turn.Events.ReadAllAsync())
            if (streamEvent.Type == "token") break;
        gate.SetException(new InvalidOperationException("provider failed"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => turn.Completion);
        Assert.Empty(await AssistantAsync(h, conversationId));
    }

    [Fact]
    public async Task AShutdownAfterTheAppLeftSavesOneSentenceWhetherTheRegistryOrTheHostStopsFirst()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var (turns, _, _) = await StartAndLeaveAsync(h, conversationId);

        h.Registry.BeginShutdownAndCancelAll("shutdown");
        await turns.StopAsync(CancellationToken.None);
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Count == 0);

        Assert.Equal(["Parcial\n\n" + ResearchTimeLimit.FailureNotice], await AssistantAsync(h, conversationId));
    }

    [Fact]
    public async Task AHostShutdownThatTheRegistryDoesNotSeeYetAlsoSavesOneSentence()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var (turns, _, _) = await StartAndLeaveAsync(h, conversationId);

        await turns.StopAsync(CancellationToken.None);
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Count == 0);

        Assert.Equal(["Parcial\n\n" + ResearchTimeLimit.FailureNotice], await AssistantAsync(h, conversationId));
    }

    [Fact]
    public async Task AnExplicitStopAfterTheAppLeftSavesNothing()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var (turns, _, _) = await StartAndLeaveAsync(h, conversationId);

        var turnId = turns.RunningTurnIds(conversationId).Single();
        h.Registry.CancelAndGetInfo(turnId, "user_stop");
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Count == 0);

        Assert.Empty(await AssistantAsync(h, conversationId));
    }

    [Fact]
    public async Task DeletingTheConversationAfterTheAppLeftSavesNothing()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, _) = await h.SeedAsync(("user", "PRIMEIRA"));
        var (turns, _, _) = await StartAndLeaveAsync(h, conversationId);

        await turns.CancelConversationAsync(conversationId, CancellationToken.None);
        await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Count == 0);

        Assert.Empty(await AssistantAsync(h, conversationId));
    }

    // The same proof on PostgreSQL: the answer written after the reader left is in the saved conversation.
    [NodePostgresTests.PostgresFact]
    public Task DroppedConnectionAnswerIsSavedInPostgres() =>
        NodePostgresTests.WithDatabase(async create =>
        {
            Guid conversationId;
            await using (var seed = create())
            {
                var conversation = new Conversation("Teste");
                seed.Conversations.Add(conversation);
                seed.ChatMessages.Add(new ChatMessage(conversation.Id, "user", "PRIMEIRA", DateTimeOffset.UtcNow.AddMinutes(-1)));
                await seed.SaveChangesAsync();
                conversationId = conversation.Id;
            }
            await using var h = ChatEditHarness.Create(create());
            var gate = new TaskCompletionSource();
            h.Loop.Gate = gate.Task;
            var turns = CreateTurns(h);

            var turn = turns.Start(TypedRequest(conversationId, "NOVA"));
            await WaitUntilAsync(() => turns.RunningTurnIds(conversationId).Contains(turn.TurnId));
            gate.SetResult();
            await turn.Completion;

            await using var check = create();
            var answers = await check.ChatMessages.Where(m => m.ConversationId == conversationId && m.Role == "assistant")
                .Select(m => m.Content).ToListAsync();
            Assert.Equal(new[] { "Parcial" }, answers);
        });

    private static DetachedChatTurns CreateTurns(ChatEditHarness h, TimeProvider? clock = null)
    {
        // Each turn opens its own scope; the test resolves the same chat service for every scope.
        var provider = new ServiceCollection().AddScoped<IChatService>(_ => h.Chat).BuildServiceProvider();
        return new DetachedChatTurns(provider.GetRequiredService<IServiceScopeFactory>(), h.Registry,
            NullLogger<DetachedChatTurns>.Instance, timeProvider: clock);
    }

    private static SendMessageRequest TypedRequest(Guid conversationId, string content) => new()
    {
        TurnId = Guid.NewGuid(),
        ConversationId = conversationId,
        Content = content
    };

    private static async Task ReadUntilDropped(DetachedChatTurn turn, CancellationToken token)
    {
        await foreach (var _ in turn.Events.ReadAllAsync(token))
        {
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "The turn did not start in time.");
    }
}
