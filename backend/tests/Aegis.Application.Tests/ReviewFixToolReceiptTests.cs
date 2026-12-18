// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Reflection;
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
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Chat;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ReviewFixToolReceiptTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceiptAndResearchDelegationOfOneTurnAreBothSaved(bool streaming)
    {
        using var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        using var metrics = new AegisMetrics();
        using var registry = new ActiveTurnRegistry(metrics);
        var tool = new ReceiptTool();
        var delegation = new ModelToolCall("research", "delegate_web_research", JsonSerializer.SerializeToElement(new
        {
            intent = "Vou pesquisar os preços.",
            brief = "Pesquise os preços de X em fontes oficiais."
        }));
        var model = new ScriptedModel([
            Response([new("act", tool.Name, JsonSerializer.SerializeToElement(new { }))]),
            Response([delegation])
        ]);
        var loop = new AegisToolLoop(model, new AegisToolRegistry([tool]), NullLogger<AegisToolLoop>.Instance, metrics, new WebSearchOptions());
        var chat = new ChatService(db, new PromptBuilder(new Runtime()), loop, Titles(), registry, Voice(registry),
            researchQueue: new ResearchJobStore(db, TimeProvider.System));

        var request = new SendMessageRequest { TurnId = Guid.NewGuid(), Content = "Crie um lembrete e pesquise os preços de X." };
        if (streaming)
        {
            await foreach (var _ in chat.StreamMessageAsync(request)) { }
        }
        else
        {
            await chat.SendMessageAsync(request);
        }

        Assert.Equal(1, tool.Calls);
        var user = await db.ChatMessages.SingleAsync(message => message.Role == ChatRoles.User);
        Assert.Contains("\"researchDelegation\"", user.MetadataJson);
        Assert.Contains("\"toolReceipts\"", user.MetadataJson);
    }

    [NodePostgresTests.PostgresFact]
    public Task MessageMetadataSaveLeavesOtherPendingRowsUnsaved() => NodePostgresTests.WithDatabase(async create =>
    {
        Guid userId;
        await using (var setup = create())
        {
            var conversation = new Conversation("Conversa de teste");
            setup.AddConversation(conversation);
            var user = conversation.AddMessage(ChatRoles.User, "Crie um lembrete.");
            setup.AddChatMessage(user);
            await setup.SaveChangesAsync();
            userId = user.Id;
        }

        await using (var writer = create())
        {
            var conversation = await writer.Conversations.SingleAsync();
            var user = await writer.ChatMessages.SingleAsync(message => message.Id == userId);
            user.AttachAuditData(null, null, null, "{\"toolReceipts\":[{\"tool\":\"test_read\"}]}");
            // A reply the user never received: it must stay unsaved.
            writer.AddChatMessage(conversation.AddMessage(ChatRoles.Assistant, "Resposta que não chegou ao usuário."));
            await writer.SaveMessageMetadataAsync(user, CancellationToken.None);
        }

        await using var check = create();
        var saved = await check.ChatMessages.AsNoTracking().SingleAsync(message => message.Id == userId);
        Assert.Contains("toolReceipts", saved.MetadataJson);
        Assert.Equal(1, await check.ChatMessages.CountAsync());
    });

    private static IConversationTitleJobQueue Titles()
    {
        var titles = DispatchProxy.Create<IConversationTitleJobQueue, HandsFreeVoiceTests.Proxy>();
        ((HandsFreeVoiceTests.Proxy)(object)titles).Call = (_, _) => ValueTask.CompletedTask;
        return titles;
    }

    private static IVoiceService Voice(ActiveTurnRegistry registry)
    {
        var voice = DispatchProxy.Create<IVoiceService, HandsFreeVoiceTests.Proxy>();
        ((HandsFreeVoiceTests.Proxy)(object)voice).Call = (method, args) => method.Name switch
        {
            nameof(IVoiceService.RegisterTurnAsync) => Task.FromResult(registry.Register((Guid)args![0]!, (Guid)args[1]!)),
            nameof(IVoiceService.CancelTurnAsync) => Task.FromResult(registry.CancelAndGetInfo((Guid)args![0]!, (string)args[1]!).Result),
            _ => throw new NotSupportedException()
        };
        return voice;
    }

    private static ModelToolResponse Response(IReadOnlyList<ModelToolCall> calls) =>
        new("", "fake", "fake", ModelPurpose.Chat, calls, [], null, null,
            new LlmRequestAuditData("fake", "fake", true, 1, "{}", 200, "{}", null, null));

    private sealed class ScriptedModel(IReadOnlyList<ModelToolResponse> responses) : IAegisModelClient
    {
        private int next;
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(responses[next++]);

        public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await RespondWithToolsAsync(request, cancellationToken);
            yield return new(null, true, response.ToolCalls, response.OutputItems, response.ResponseId, response.Provider,
                response.Model, response.Purpose, response.MetadataJson, response.AuditData);
        }
    }

    private sealed class ReceiptTool : IAegisTool
    {
        public int Calls;
        public string Name => "test_read";
        public string Description => "Leitura sintética";
        public JsonElement ParametersSchema => JsonSerializer.SerializeToElement(new { type = "object" });
        public Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new AegisToolResult(true, "{}"));
        }
    }

    private sealed class Runtime : IRuntimeContextProvider
    {
        public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default) => Task.FromResult("Horário atual");
    }
}
