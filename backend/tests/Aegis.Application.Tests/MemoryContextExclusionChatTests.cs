// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Aegis.Application.Chat;
using Aegis.Application.Llm;
using Aegis.Application.Memory;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Prompts;
using Aegis.Application.Runtime;
using Aegis.Application.Tools;
using Aegis.Application.Turns;
using Aegis.Application.Voice;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Models;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

// Invented story only. The real main-model input of a chat turn is inspected with synthetic data (memoria.md section 8).
public sealed class MemoryContextExclusionChatTests
{
    [Fact]
    public async Task MessagesThatRepeatForgottenContentNeverReachTheMainModel()
    {
        var database = new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AegisDbContext(database);
        await db.Database.EnsureCreatedAsync();
        using var metrics = new AegisMetrics();
        using var registry = new ActiveTurnRegistry(metrics);
        var voice = DispatchProxy.Create<IVoiceService, HandsFreeVoiceTests.Proxy>();
        ((HandsFreeVoiceTests.Proxy)(object)voice).Call = (_, args) => Task.FromResult(registry.Register((Guid)args![0]!, (Guid)args[1]!));
        var titles = DispatchProxy.Create<IConversationTitleJobQueue, HandsFreeVoiceTests.Proxy>();
        ((HandsFreeVoiceTests.Proxy)(object)titles).Call = (_, _) => ValueTask.CompletedTask;

        var conversation = new Conversation();
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        // ASCII only: the serialized request escapes accents, and the control must find its text.
        var forgotten = new ChatMessage(conversation.Id, ChatRoles.User, "Dora guarda um segredo de familia");
        var kept = new ChatMessage(conversation.Id, ChatRoles.User, "Dora gosta de cha de hortela");
        db.ChatMessages.AddRange(forgotten, kept);
        await db.SaveChangesAsync();
        db.MemoryContextExclusions.Add(new MemoryContextExclusion(forgotten.Id, "owner_forget", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();

        var loop = new CaptureLoop();
        var memory = new MemoryService(new MemoryStore(db), TimeProvider.System, metrics);
        var chat = new ChatService(db, new PromptBuilder(new Runtime()), loop, titles, registry, voice,
            chatModels: new OwnerChatModelStore(db, Options.Create(new AnthropicOptions())), memory: memory);

        await chat.SendMessageAsync(new SendMessageRequest { TurnId = Guid.NewGuid(), ConversationId = conversation.Id, Content = "Oi de novo" });

        var sent = JsonSerializer.Serialize(loop.Request);
        Assert.Contains("cha de hortela", sent);
        Assert.DoesNotContain("segredo", sent);
    }

    private sealed class CaptureLoop : IAegisToolLoop
    {
        private static readonly LlmRequestAuditData Audit = new("fake", "fake", true, 1, "{}", 200, "{}", null, null);
        public ModelRequest? Request;

        public Task<ModelToolResponse> RunAsync(ModelRequest request, ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new ModelToolResponse("Certo.", "fake", "fake", ModelPurpose.Chat, [], [], null, null, Audit));
        }

        public async IAsyncEnumerable<ModelStreamChunk> StreamAsync(ModelRequest request, ToolExecutionContext context,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Request = request;
            yield return new("Certo.", false);
            yield return new(null, true, "fake", "fake", ModelPurpose.Chat, AuditData: Audit);
        }
    }

    private sealed class Runtime : IRuntimeContextProvider
    {
        public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default) => Task.FromResult("Horário atual");
    }
}
