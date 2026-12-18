// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Aegis.Application.Chat;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Prompts;
using Aegis.Application.Runtime;
using Aegis.Application.Tools;
using Aegis.Application.Turns;
using Aegis.Application.Voice;
using Aegis.Domain;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

/// <summary>ChatService with the parallel direction judge: the direct voice reply contract for hands-free turns.</summary>
public sealed class DirectVoiceChatTests
{
    [Fact]
    public async Task AnIgnoringJudgeYieldsOneIgnoredEventAndPersistsNothing()
    {
        var (chat, db, model) = Create([Reply("<fala>Oi.</fala>", null)], new Gate(false));

        var events = await Collect(chat.StreamMessageAsync(Request("Mãe, você viu minhas chaves?")));

        Assert.Equal(new[] { "ignored" }, events.Select(item => item.Type));
        Assert.Empty(model.Requests);
        Assert.Empty(db.Conversations);
        Assert.Empty(db.ChatMessages);
    }

    [Fact]
    public async Task AnAttendingJudgeOffersNoTerminalToolAndPersistsTheSpokenText()
    {
        var (chat, db, model) = Create([Reply("<fala>Tudo certo.</fala>", null)], new Gate(true));

        var events = await Collect(chat.StreamMessageAsync(Request("Quanto é dois mais dois?")));

        Assert.Equal("done", events[^1].Type);
        var first = model.Requests[0];
        var names = first.Tools.Select(tool => tool.Name).ToArray();
        Assert.DoesNotContain("hands_free_end", names);
        Assert.DoesNotContain(FinalSpeechSegments.ToolName, names);
        Assert.DoesNotContain(HandsFreeDirection.IgnoreToolName, names);

        var context = string.Join("\n", first.InputItems!.Select(item => item.GetRawText()));
        Assert.Contains("Formato da fala", context);
        Assert.DoesNotContain("Antes de responder, consultar", context);

        var assistant = db.ChatMessages.Single(message => message.Role == ChatRoles.Assistant);
        Assert.Equal("Tudo certo.", assistant.Content);
        Assert.DoesNotContain("<fala>", assistant.Content);
    }

    [Fact]
    public async Task WithoutAJudgeTheSegmentedContractIsUnchanged()
    {
        var segments = new ModelToolCall("call_1", FinalSpeechSegments.ToolName, JsonSerializer.SerializeToElement(new
        {
            segments = new[] { "Oi." }, continuation = "close"
        }));
        var (chat, _, model) = Create([Reply(null, segments)], gate: null);

        await Collect(chat.StreamMessageAsync(Request("Oi")));

        var names = model.Requests[0].Tools.Select(tool => tool.Name).ToArray();
        Assert.Contains(FinalSpeechSegments.ToolName, names);
        Assert.DoesNotContain("hands_free_end", names);
    }

    private static SendMessageRequest Request(string content) => new()
    {
        TurnId = Guid.NewGuid(), Origin = "hands_free", VoiceSessionId = Guid.NewGuid(),
        VoiceSegments = true, AllowSilentIgnore = true, Content = content
    };

    private static ModelToolResponse Reply(string? content, ModelToolCall? call) => new(
        content ?? "", "fake", "fake", ModelPurpose.Chat, call is null ? [] : [call], [], null, null,
        new LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, "{}", null, null));

    private static (ChatService Chat, AegisDbContext Db, ScriptedModel Model) Create(
        IReadOnlyList<ModelToolResponse> responses, IVoiceDirectionGate? gate)
    {
        var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var metrics = new AegisMetrics();
        var registry = new ActiveTurnRegistry(metrics);
        var voice = DispatchProxy.Create<IVoiceService, Proxy>();
        ((Proxy)(object)voice).Call = (_, args) => Task.FromResult(registry.Register((Guid)args![0]!, (Guid)args[1]!));
        var titles = DispatchProxy.Create<IConversationTitleJobQueue, Proxy>();
        ((Proxy)(object)titles).Call = (_, _) => ValueTask.CompletedTask;
        var model = new ScriptedModel(responses);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([]), NullLogger<AegisToolLoop>.Instance, metrics);
        var chat = new ChatService(db, new PromptBuilder(new Runtime()), loop, titles, registry, voice, voiceDirection: gate);
        return (chat, db, model);
    }

    private static async Task<List<ChatStreamEvent>> Collect(IAsyncEnumerable<ChatStreamEvent> events)
    {
        var result = new List<ChatStreamEvent>();
        await foreach (var item in events) result.Add(item);
        return result;
    }

    private sealed class Gate(bool attend) : IVoiceDirectionGate
    {
        public Task<bool> AttendAsync(IReadOnlyList<(string Role, string Content)> recent, string utterance, CancellationToken cancellationToken) =>
            Task.FromResult(attend);
    }

    private sealed class ScriptedModel(IReadOnlyList<ModelToolResponse> responses) : IAegisModelClient
    {
        public List<ModelToolRequest> Requests { get; } = [];

        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(responses[Requests.Count - 1]);
        }

        public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(
            ModelToolRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await RespondWithToolsAsync(request, cancellationToken);
            if (response.Content.Length > 0) yield return new(response.Content, false, [], []);
            yield return new(null, true, response.ToolCalls, response.OutputItems, response.ResponseId, response.Provider,
                response.Model, response.Purpose, response.MetadataJson, response.AuditData);
        }
    }

    public class Proxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Call { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args);
    }

    private sealed class Runtime : IRuntimeContextProvider
    {
        public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default) => Task.FromResult("Horário atual");
    }
}
