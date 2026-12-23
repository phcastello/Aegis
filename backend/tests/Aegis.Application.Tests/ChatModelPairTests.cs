// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Prompts;
using Aegis.Application.Runtime;
using Aegis.Application.Tools;
using Aegis.Application.Turns;
using Aegis.Application.Voice;
using Aegis.Infrastructure.Models;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

/// <summary>Which model pair each background caller resolves to. Owner chat is covered in ChatModelChoiceTests.</summary>
public sealed class ChatModelPairTests
{
    [Fact]
    public async Task VoiceTurnWarmerRequestUsesTheVoicePairSoItWarmsTheHandsFreeCache()
    {
        var loop = new WarmCapture();
        await new VoiceTurnWarmer(new PromptBuilder(new Rt()), loop).WarmAsync(default);
        Assert.NotNull(loop.Request);
        Assert.True(loop.Request.Voice);
        Assert.Equal(("claude-sonnet-5-6", "low"), AnthropicPayload.Target(loop.Request, new AnthropicOptions()));
    }

    [Fact]
    public async Task VoiceDirectionGateJudgesOnTheVoicePair()
    {
        var model = new JudgeCapture();
        var gate = new VoiceDirectionGate(model, NullLogger<VoiceDirectionGate>.Instance);
        Assert.Equal(VoiceDirectionOutcome.Directed, await gate.AttendAsync([], "Oi", default));
        Assert.NotNull(model.Request);
        Assert.True(model.Request.Request.Voice);
        Assert.Equal(("claude-sonnet-5-6", "low"), AnthropicPayload.Target(model.Request.Request, new AnthropicOptions()));
    }

    [Fact]
    public async Task VoiceInterruptionDecisionJudgesOnTheVoicePair()
    {
        var database = new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AegisDbContext(database);
        await db.Database.EnsureCreatedAsync();
        using var metrics = new AegisMetrics();
        using var registry = new ActiveTurnRegistry(metrics);
        var model = new JudgeCapture();
        var judge = new VoiceInterruptionDecisionService(model, registry, db,
            new VoiceInterruptionReceipts(TimeProvider.System));
        await judge.ClassifyAsync(new VoiceInterruptionRequest(Guid.NewGuid(), null, "espera"), null, default);
        Assert.NotNull(model.Request);
        Assert.True(model.Request.Request.Voice);
        Assert.Equal(("claude-sonnet-5-6", "low"), AnthropicPayload.Target(model.Request.Request, new AnthropicOptions()));
    }

    [Fact]
    public void BackgroundPairIsTheDefaultAndVoiceAndChatChoicesOverrideIt()
    {
        var options = new AnthropicOptions();
        Assert.Equal(("claude-sonnet-5-5", "low"), AnthropicPayload.Target(new ModelRequest("", ""), options));
        Assert.Equal(("claude-sonnet-5-6", "low"), AnthropicPayload.Target(new ModelRequest("", "", Voice: true), options));
        Assert.Equal(("claude-opus-5-6", "high"),
            AnthropicPayload.Target(new ModelRequest("", "", Model: "claude-opus-5-6", ReasoningEffort: "high"), options));
    }

    private sealed class Rt : IRuntimeContextProvider
    {
        public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default) => Task.FromResult("Horário atual");
    }

    private sealed class WarmCapture : IAegisToolLoop
    {
        public ModelRequest? Request;

        public Task WarmVoiceAsync(ModelRequest request, ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.CompletedTask;
        }

        public Task<ModelToolResponse> RunAsync(ModelRequest request, ToolExecutionContext context, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<ModelStreamChunk> StreamAsync(ModelRequest request, ToolExecutionContext context, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class JudgeCapture : IAegisModelClient
    {
        private static readonly LlmRequestAuditData Audit = new("fake", "fake", true, 1, "{}", 200, "{}", null, null);
        public ModelToolRequest? Request;

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new ModelToolResponse("FALAR", "fake", "fake", ModelPurpose.Chat, [], [], null, null, Audit));
        }

        public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
