// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Reflection;
using System.Runtime.CompilerServices;
using Aegis.Api.Controllers;
using Aegis.Application.Chat;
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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ChatModelChoiceTests
{
    [Fact]
    public async Task UnsavedTextTurnsSendTheConfiguredChatDefaultExplicitly()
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
        var loop = new CaptureLoop();
        var chat = new ChatService(db, new PromptBuilder(new Runtime()), loop, titles, registry, voice,
            chatModels: new OwnerChatModelStore(db, Options.Create(new AnthropicOptions())));

        await chat.SendMessageAsync(new SendMessageRequest { TurnId = Guid.NewGuid(), Content = "Oi" });
        Assert.Equal("claude-opus-5-6", loop.Request!.Model);
        Assert.Equal("high", loop.Request.ReasoningEffort);
        Assert.False(loop.Request.Voice);
    }

    [Fact]
    public async Task SavedChoiceReachesTextTurnsAndHandsFreeKeepsTheVoiceDefault()
    {
        var database = new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AegisDbContext(database);
        await db.Database.EnsureCreatedAsync();
        var settings = new OwnerChatModelStore(db, Options.Create(new AnthropicOptions()));
        var initial = await settings.ReadAsync(default);
        Assert.Null(initial.Model);
        Assert.NotNull(await settings.UpdateAsync("claude-sonnet-5-6", "xhigh", initial.Revision, default));

        using var metrics = new AegisMetrics();
        using var registry = new ActiveTurnRegistry(metrics);
        var voice = DispatchProxy.Create<IVoiceService, HandsFreeVoiceTests.Proxy>();
        ((HandsFreeVoiceTests.Proxy)(object)voice).Call = (_, args) => Task.FromResult(registry.Register((Guid)args![0]!, (Guid)args[1]!));
        var titles = DispatchProxy.Create<IConversationTitleJobQueue, HandsFreeVoiceTests.Proxy>();
        ((HandsFreeVoiceTests.Proxy)(object)titles).Call = (_, _) => ValueTask.CompletedTask;
        var loop = new CaptureLoop();
        var chat = new ChatService(db, new PromptBuilder(new Runtime()), loop, titles, registry, voice, chatModels: settings);

        await chat.SendMessageAsync(new SendMessageRequest { TurnId = Guid.NewGuid(), Content = "Oi" });
        Assert.Equal("claude-sonnet-5-6", loop.Request!.Model);
        Assert.Equal("xhigh", loop.Request.ReasoningEffort);
        Assert.False(loop.Request.Voice);

        await chat.SendMessageAsync(new SendMessageRequest { TurnId = Guid.NewGuid(), Content = "Oi de novo", Origin = HandsFreeReply.Origin,
            VoiceSessionId = Guid.NewGuid() });
        Assert.Null(loop.Request.Model);
        Assert.Null(loop.Request.ReasoningEffort);
        Assert.True(loop.Request.Voice);
    }

    [Fact]
    public async Task InvalidChoiceIsRejectedByTheApiAndStaleRevisionIsNotApplied()
    {
        var database = new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AegisDbContext(database);
        await db.Database.EnsureCreatedAsync();
        var settings = new OwnerChatModelStore(db, Options.Create(new AnthropicOptions()));
        var credit = new ProviderCreditState(Options.Create(new AiProviderOptions { DefaultProvider = "anthropic", FallbackProvider = "openai" }));
        var controller = new ChatModelSettingsController(settings, Options.Create(new AnthropicOptions()), credit);
        var revision = (await settings.ReadAsync(default)).Revision;

        Assert.IsType<BadRequestObjectResult>((await controller.Put(new("gpt-6.1-terra", "low", revision), default)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.Put(new("claude-opus-5-6", "none", revision), default)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.Put(new(null, "low", revision), default)).Result);

        var applied = Saved(await controller.Put(new("claude-opus-5-6", "high", revision), default));
        Assert.True(applied.Applied);
        Assert.Equal("claude-opus-5-6", applied.Settings.Model);
        var fresh = await controller.Get(default);
        Assert.Equal("high", fresh.ReasoningEffort);
        Assert.True(fresh.Saved);
        Assert.Null(fresh.CreditNotice);
        credit.Switched(new ProviderHttpException(402, "{}"));
        Assert.Equal(new("anthropic", "openai"), (await controller.Get(default)).CreditNotice);

        var stale = Saved(await controller.Put(new("claude-haiku-5-5", "low", revision), default));
        Assert.False(stale.Applied);
        Assert.Equal("claude-opus-5-6", stale.Settings.Model);
    }

    [Fact]
    public void ChatModelSettingsHaveTheChatAuthorityNotTheNodeManagementPolicy()
    {
        // The shared client sends plain requests (no node credential), so the chat model routes must carry no policy.
        Assert.Equal("api/chat/model-settings", typeof(ChatModelSettingsController).GetCustomAttribute<RouteAttribute>()?.Template);
        Assert.Empty(AuthorizeAttributes(typeof(ChatModelSettingsController)));
        Assert.Empty(AuthorizeAttributes(typeof(ChatController)));
        Assert.DoesNotContain(typeof(OwnerInstructionsController).GetMethods(), m => m.GetCustomAttributes<HttpMethodAttribute>().Any(a => a.Template?.Contains("chat-model") == true));
    }

    private static IEnumerable<AuthorizeAttribute> AuthorizeAttributes(Type type) =>
        type.GetCustomAttributes<AuthorizeAttribute>(true).Concat(type.GetMethods().SelectMany(m => m.GetCustomAttributes<AuthorizeAttribute>(true)));

    private static ChatModelSettingsController.ChatModelSaveResult Saved(ActionResult<ChatModelSettingsController.ChatModelSaveResult> result) =>
        Assert.IsType<OkObjectResult>(result.Result).Value as ChatModelSettingsController.ChatModelSaveResult ?? throw new InvalidOperationException();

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
