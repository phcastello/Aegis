// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Domain.Entities;
using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Voice;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class VoiceDirectionGateTests
{
    private static readonly (string Role, string Content)[] NoContext = [];

    [Theory]
    [InlineData("IGNORAR", VoiceDirectionOutcome.NotDirected)]
    [InlineData("  ignorar  ", VoiceDirectionOutcome.NotDirected)]
    [InlineData("ATENDER", VoiceDirectionOutcome.Directed)]
    [InlineData("ignorado?", VoiceDirectionOutcome.Directed)]
    [InlineData("", VoiceDirectionOutcome.Directed)]
    [InlineData("Outra coisa", VoiceDirectionOutcome.Directed)]
    public async Task OnlyAClearIgnorarDropsTheUtterance(string reply, VoiceDirectionOutcome expected)
    {
        var gate = Gate(new FakeModel((_, _) => Task.FromResult(Response(reply))));
        Assert.Equal(expected, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
    }

    [Fact]
    public async Task AModelFailureIsUnavailableNotDirected()
    {
        var gate = Gate(new FakeModel((_, _) => throw new InvalidOperationException("falha simulada")));
        Assert.Equal(VoiceDirectionOutcome.Unavailable, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
    }

    [Fact]
    public async Task ACallThatNeverReturnsIsUnavailableAfterTheTimeLimit()
    {
        var gate = Gate(new FakeModel((_, _) => new TaskCompletionSource<ModelToolResponse>().Task), TimeSpan.FromMilliseconds(50));
        Assert.Equal(VoiceDirectionOutcome.Unavailable, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
    }

    [Fact]
    public async Task CallerCancellationIsUnavailableWithoutFaulting()
    {
        using var cancellation = new CancellationTokenSource();
        var gate = Gate(new FakeModel((_, _) => new TaskCompletionSource<ModelToolResponse>().Task));
        var decision = gate.AttendAsync(NoContext, "fala", cancellation.Token);
        cancellation.Cancel();
        Assert.Equal(VoiceDirectionOutcome.Unavailable, await decision);
    }

    [Fact]
    public void DefaultTimeLimitIsOneAndAHalfSecondsAndHedgeIsSixHundredMilliseconds()
    {
        var gate = new VoiceDirectionGate(new FakeModel((_, _) => throw new InvalidOperationException()), NullLogger<VoiceDirectionGate>.Instance);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), gate.TimeLimit);
        Assert.Equal(TimeSpan.FromMilliseconds(600), gate.HedgeAfter);
    }

    [Fact]
    public async Task ASlowFirstCallIsHedgedAndTheSecondAnswerDecides()
    {
        var started = 0;
        var model = new FakeModel((_, _) => started++ == 0
            ? new TaskCompletionSource<ModelToolResponse>().Task
            : Task.FromResult(Response("IGNORAR")));
        var gate = Gate(model, timeLimit: TimeSpan.FromSeconds(5), hedgeAfter: TimeSpan.FromMilliseconds(50));

        Assert.Equal(VoiceDirectionOutcome.NotDirected, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
        Assert.Equal(2, model.Requests.Count);
    }

    [Fact]
    public async Task AFirstCallThatFailsAfterTheHedgeStartedDoesNotHideTheSecondAnswer()
    {
        var first = new TaskCompletionSource<ModelToolResponse>();
        var second = new TaskCompletionSource<ModelToolResponse>();
        var started = 0;
        var model = new FakeModel((_, _) => started++ == 0 ? first.Task : second.Task);
        var gate = Gate(model, timeLimit: TimeSpan.FromSeconds(5), hedgeAfter: TimeSpan.FromMilliseconds(50));

        var verdict = gate.AttendAsync(NoContext, "fala", CancellationToken.None);
        while (Volatile.Read(ref started) < 2) await Task.Delay(10);
        first.SetException(new HttpRequestException("falhou"));
        await Task.Delay(50);
        second.SetResult(Response("IGNORAR"));

        Assert.Equal(VoiceDirectionOutcome.NotDirected, await verdict);
    }

    [Fact]
    public async Task AFastFirstCallIsNotHedged()
    {
        var model = new FakeModel((_, _) => Task.FromResult(Response("IGNORAR")));
        var gate = Gate(model, timeLimit: TimeSpan.FromSeconds(5), hedgeAfter: TimeSpan.FromSeconds(2));

        Assert.Equal(VoiceDirectionOutcome.NotDirected, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
        Assert.Single(model.Requests);
    }

    [Fact]
    public async Task BothCallsStuckAreUnavailableAtTheTimeLimit()
    {
        var model = new FakeModel((_, _) => new TaskCompletionSource<ModelToolResponse>().Task);
        var gate = Gate(model, timeLimit: TimeSpan.FromMilliseconds(100), hedgeAfter: TimeSpan.FromMilliseconds(20));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(VoiceDirectionOutcome.Unavailable, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(90));
    }

    [Fact]
    public void GateInputKeepsTheLastSixMessages()
    {
        var recent = Enumerable.Range(0, 8).Select(i => (i % 2 == 0 ? "user" : "assistant", "msg" + i)).ToArray();
        var input = VoiceDirectionGate.GateInput(recent, "agora");
        Assert.DoesNotContain("msg1", input);
        Assert.DoesNotContain("msg0", input);
        for (var i = 2; i < 8; i++) Assert.Contains("msg" + i, input);
        Assert.EndsWith("Fala atual: agora", input);
    }

    [Fact]
    public void GateInputCutsEachMessageAtFourHundredCharacters()
    {
        var input = VoiceDirectionGate.GateInput([("user", new string('x', 500))], "oi");
        Assert.Contains(new string('x', 400) + "…", input);
        Assert.DoesNotContain(new string('x', 401), input);
    }

    [Fact]
    public void GateInputSaysWhenThereIsNoRecentConversation()
    {
        Assert.Contains("(sem conversa recente)", VoiceDirectionGate.GateInput(NoContext, "oi"));
    }

    [Fact]
    public async Task TheFirstWordsAreJudgedMoreStrictlyThanAnAnswerToHer()
    {
        var model = new FakeModel((_, _) => Task.FromResult(Response("ATENDER")));
        await Gate(model).AttendAsync([], "Sim.", CancellationToken.None);
        await Gate(model).AttendAsync([("assistant", "Quer que eu marque?")], "Sim.", CancellationToken.None);
        Assert.Contains("PRIMEIRA fala", model.Requests[0].Request.Instructions);
        Assert.DoesNotContain("PRIMEIRA fala", model.Requests[1].Request.Instructions);
        Assert.Contains("conversa em andamento com ela, mostrada", model.Requests[1].Request.Instructions);
    }

    [Fact]
    public void AnOldConversationIsNotAnOngoingTalk()
    {
        var conversation = new Conversation(Conversation.DefaultTitle);
        var message = conversation.AddMessage("assistant", "Quer que eu marque?");
        var last = message.UpdatedAt > message.CreatedAt ? message.UpdatedAt : message.CreatedAt;
        Assert.Single(VoiceDirectionGate.OngoingTalk([message], last + TimeSpan.FromMinutes(4)));
        Assert.Empty(VoiceDirectionGate.OngoingTalk([message], last + TimeSpan.FromMinutes(6)));
        Assert.Empty(VoiceDirectionGate.OngoingTalk([], last));
    }

    [Fact]
    public async Task ALongSpeechAlreadyAcceptedJudgesOnlyWhatCameAfterWithItAsContextAndIgnoresOnlyWhenClear()
    {
        var model = new FakeModel((_, _) => Task.FromResult(Response("ATENDER")));
        await Gate(model).AttendAsync([("user", "antes")], "e então ela disse que", "quero marcar o dentista", CancellationToken.None);
        var request = Assert.Single(model.Requests);
        Assert.Equal(HandsFreeDirection.GateInstructions(true, continuing: true), request.Request.Instructions);
        Assert.Contains("Na dúvida, ATENDER", request.Request.Instructions);
        Assert.Contains("Já aceito como dito a ela, no começo desta mesma fala: quero marcar o dentista", request.Request.Input);
        Assert.EndsWith("Fala atual (só o que veio depois): e então ela disse que", request.Request.Input);
        // Without the accepted part nothing changes: the same instructions and input as before.
        var plain = new FakeModel((_, _) => Task.FromResult(Response("ATENDER")));
        await Gate(plain).AttendAsync([("user", "antes")], "agora", CancellationToken.None);
        Assert.DoesNotContain("já foi aceito", plain.Requests[0].Request.Instructions);
        Assert.DoesNotContain("Já aceito", plain.Requests[0].Request.Input);
    }

    [Fact]
    public async Task TheRequestHasNoToolsAndTheGateInstructions()
    {
        var model = new FakeModel((_, _) => Task.FromResult(Response("ATENDER")));
        await Gate(model).AttendAsync([("user", "antes")], "agora", CancellationToken.None);
        var request = Assert.Single(model.Requests);
        Assert.Empty(request.Tools);
        Assert.Equal(HandsFreeDirection.GateInstructions(true), request.Request.Instructions);
        Assert.Equal(VoiceDirectionGate.GateInput([("user", "antes")], "agora"), request.Request.Input);
    }

    [Theory]
    [InlineData("Mãe, você viu minhas chaves?")]
    [InlineData("Oi, mãe")]
    [InlineData("Obrigado a todos os passageiros da companhia")]
    public void EveryForeignAddresseeExampleIsInTheMainGuidance(string example)
    {
        Assert.Contains(example, HandsFreeDirection.Guidance);
    }

    private static VoiceDirectionGate Gate(IAegisModelClient model, TimeSpan? timeLimit = null, TimeSpan? hedgeAfter = null) =>
        new(model, NullLogger<VoiceDirectionGate>.Instance)
        {
            TimeLimit = timeLimit ?? TimeSpan.FromSeconds(3),
            HedgeAfter = hedgeAfter ?? TimeSpan.FromSeconds(10)
        };

    private static ModelToolResponse Response(string text) => new(text, "fake", "fake", ModelPurpose.Chat, [], [], null, null,
        new LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, "{}", null, null));

    private sealed class FakeModel(Func<ModelToolRequest, CancellationToken, Task<ModelToolResponse>> respond) : IAegisModelClient
    {
        public List<ModelToolRequest> Requests { get; } = [];

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return respond(request, cancellationToken);
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
