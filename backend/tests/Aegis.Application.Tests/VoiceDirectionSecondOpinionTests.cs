// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Net;
using System.Text;
using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Voice;
using Aegis.Infrastructure.Models;
using Aegis.Infrastructure.Titles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class VoiceDirectionSecondOpinionTests
{
    private static readonly (string Role, string Content)[] NoContext = [];

    [Fact]
    public async Task AMainJudgeThatNeverAnswersTakesTheSecondOpinionAtTheLimit()
    {
        var model = new FakeModel((_, _) => new TaskCompletionSource<ModelToolResponse>().Task);
        var gate = Gate(model, new FakeSecond((_, _, _) => Task.FromResult<bool?>(false)), TimeSpan.FromMilliseconds(200));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(VoiceDirectionOutcome.NotDirected, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(180));
    }

    [Fact]
    public async Task AMainJudgeThatNeverAnswersTakesAnAttendFromTheSecondOpinion()
    {
        var model = new FakeModel((_, _) => new TaskCompletionSource<ModelToolResponse>().Task);
        var gate = Gate(model, new FakeSecond((_, _, _) => Task.FromResult<bool?>(true)), TimeSpan.FromMilliseconds(200));

        Assert.Equal(VoiceDirectionOutcome.Directed, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
    }

    [Fact]
    public async Task AFastMainAttendIsAuthoritativeOverAnIgnoreAndDoesNotWait()
    {
        var model = new FakeModel((_, _) => Task.FromResult(Response("ATENDER")));
        var gate = Gate(model, new FakeSecond((_, _, _) => Task.FromResult<bool?>(false)), TimeSpan.FromSeconds(5));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(VoiceDirectionOutcome.Directed, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task AFastMainIgnoreIsAuthoritativeOverAnAttendFromTheSecondOpinion()
    {
        var model = new FakeModel((_, _) => Task.FromResult(Response("IGNORAR")));
        var gate = Gate(model, new FakeSecond((_, _, _) => Task.FromResult<bool?>(true)), TimeSpan.FromSeconds(5));

        Assert.Equal(VoiceDirectionOutcome.NotDirected, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
    }

    [Fact]
    public async Task AFailedMainJudgeWaitsForASecondOpinionThatAnswersBeforeTheLimit()
    {
        var model = new FakeModel((_, _) => throw new InvalidOperationException("falha simulada"));
        var second = new FakeSecond(async (_, _, ct) =>
        {
            await Task.Delay(100, ct);
            return false;
        });
        var gate = Gate(model, second, TimeSpan.FromSeconds(3));

        Assert.Equal(VoiceDirectionOutcome.NotDirected, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
    }

    [Fact]
    public async Task AMainJudgeThatNeverAnswersAndASecondOpinionThatNeverAnswersIsUnavailableAtTheLimit()
    {
        var model = new FakeModel((_, _) => new TaskCompletionSource<ModelToolResponse>().Task);
        var gate = Gate(model, new FakeSecond((_, _, _) => new TaskCompletionSource<bool?>().Task), TimeSpan.FromMilliseconds(200));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(VoiceDirectionOutcome.Unavailable, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(180));
    }

    [Fact]
    public async Task AFailedMainJudgeTakesTheVerdictOfTheSecondOpinion()
    {
        var model = new FakeModel((_, _) => throw new InvalidOperationException("falha simulada"));
        var gate = Gate(model, new FakeSecond((_, _, _) => Task.FromResult<bool?>(true)), TimeSpan.FromSeconds(3));

        Assert.Equal(VoiceDirectionOutcome.Directed, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
    }

    [Fact]
    public async Task ANullSecondOpinionIsUnavailable()
    {
        var model = new FakeModel((_, _) => new TaskCompletionSource<ModelToolResponse>().Task);
        var gate = Gate(model, new FakeSecond((_, _, _) => Task.FromResult<bool?>(null)), TimeSpan.FromMilliseconds(200));

        Assert.Equal(VoiceDirectionOutcome.Unavailable, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
    }

    [Fact]
    public async Task AThrowingSecondOpinionIsUnavailableAndTheGateDoesNotThrow()
    {
        var model = new FakeModel((_, _) => new TaskCompletionSource<ModelToolResponse>().Task);
        var gate = Gate(model, new FakeSecond((_, _, _) => throw new InvalidOperationException("falha simulada")), TimeSpan.FromMilliseconds(200));

        Assert.Equal(VoiceDirectionOutcome.Unavailable, await gate.AttendAsync(NoContext, "fala", CancellationToken.None));
    }

    [Fact]
    public async Task TheSecondOpinionReceivesTheGateInstructionsAndInput()
    {
        var model = new FakeModel((_, _) => Task.FromResult(Response("ATENDER")));
        var second = new FakeSecond((_, _, _) => Task.FromResult<bool?>(true));
        var recent = new[] { ("user", "antes") };

        await Gate(model, second, TimeSpan.FromSeconds(5)).AttendAsync(recent, "agora", CancellationToken.None);

        var call = Assert.Single(second.Calls);
        Assert.Equal(HandsFreeDirection.GateInstructions, call.Instructions);
        Assert.Equal(VoiceDirectionGate.GateInput(recent, "agora"), call.Input);
    }

    [Theory]
    [InlineData("IGNORAR", false)]
    [InlineData("ignorar.", false)]
    [InlineData("ATENDER", true)]
    [InlineData(" atender", true)]
    [InlineData("talvez", null)]
    [InlineData("", null)]
    public void VerdictReadsOnlyTheLeadingWord(string text, bool? expected)
    {
        Assert.Equal(expected, VoiceDirectionSecondOpinion.Verdict(text));
    }

    [Theory]
    [InlineData("IGNORAR", false)]
    [InlineData("talvez", null)]
    public async Task TheClientReturnsTheParsedVerdict(string text, bool? expected)
    {
        var handler = new ReplyHandler(text);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        var opinion = new VoiceDirectionSecondOpinion(http, Options.Create(new TitleOptions()), Options.Create(new OpenAIOptions { ApiKey = "fake" }));

        Assert.Equal(expected, await opinion.AttendAsync("instrucoes", "entrada", CancellationToken.None));
        using var payload = JsonDocument.Parse(handler.Body!);
        Assert.Equal(16, payload.RootElement.GetProperty("max_output_tokens").GetInt32());
    }

    [Fact]
    public async Task AFailingClientHasNoVerdict()
    {
        using var http = new HttpClient(new ReplyHandler(null, fail: true)) { BaseAddress = new Uri("https://api.openai.com/") };
        var opinion = new VoiceDirectionSecondOpinion(http, Options.Create(new TitleOptions()), Options.Create(new OpenAIOptions { ApiKey = "fake" }));

        Assert.Null(await opinion.AttendAsync("instrucoes", "entrada", CancellationToken.None));
    }

    private static VoiceDirectionGate Gate(IAegisModelClient model, IVoiceDirectionSecondOpinion second, TimeSpan timeLimit) =>
        new(model, NullLogger<VoiceDirectionGate>.Instance, second)
        {
            TimeLimit = timeLimit,
            HedgeAfter = TimeSpan.FromSeconds(10)
        };

    private static ModelToolResponse Response(string text) => new(text, "fake", "fake", ModelPurpose.Chat, [], [], null, null,
        new LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, "{}", null, null));

    private sealed class FakeModel(Func<ModelToolRequest, CancellationToken, Task<ModelToolResponse>> respond) : IAegisModelClient
    {
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            respond(request, cancellationToken);

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSecond(Func<string, string, CancellationToken, Task<bool?>> respond) : IVoiceDirectionSecondOpinion
    {
        public List<(string Instructions, string Input)> Calls { get; } = [];

        public Task<bool?> AttendAsync(string instructions, string input, CancellationToken cancellationToken)
        {
            Calls.Add((instructions, input));
            return respond(instructions, input, cancellationToken);
        }
    }

    private sealed class ReplyHandler(string? text, bool fail = false) : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (fail) throw new HttpRequestException("falha simulada");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { output_text = text }), Encoding.UTF8, "application/json")
            };
        }
    }
}
