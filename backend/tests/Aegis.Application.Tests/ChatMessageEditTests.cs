// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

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
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ChatMessageEditTests
{
    [Fact]
    public async Task EditOfLastMessageWithoutAnswerSendsOnlyTheHistoryBeforeIt()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "PRIMEIRA"), ("assistant", "RESPOSTA-1"), ("user", "MENSAGEM-ANTIGA-2"));

        var response = await h.Chat.SendMessageAsync(h.Edit(conversationId, messages[2].Id, "NOVA-2"));
        Assert.NotNull(response);

        var sent = JsonSerializer.Serialize(h.Loop.Request);
        Assert.Contains("PRIMEIRA", sent);
        Assert.Contains("RESPOSTA-1", sent);
        Assert.Contains("NOVA-2", sent);
        Assert.DoesNotContain("MENSAGEM-ANTIGA-2", sent);
        Assert.Equal(new[] { messages[0].Id, messages[1].Id }, (await h.VisibleAsync(conversationId)).Take(2).Select(m => m.Id));
        var visible = await h.VisibleAsync(conversationId);
        Assert.Equal(4, visible.Count);
        Assert.Equal("NOVA-2", visible[2].Content);
        Assert.Equal("Certo.", visible[3].Content);
        Assert.NotNull(await h.Db.ChatMessages.IgnoreQueryFilters().SingleOrDefaultAsync(m => m.Id == messages[2].Id && m.SupersededAt != null));
    }

    [Fact]
    public async Task EditKeepsTheFilesOfTheReplacedMessageAndSendsThemToTheModel()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "PRIMEIRA"), ("assistant", "RESPOSTA-1"), ("user", "MENSAGEM-ANTIGA-2"));
        h.Db.ChatAttachments.Add(new ChatAttachment(messages[2].Id, 0, "nota.txt", "text/plain", "ANEXO-MANTIDO"u8.ToArray()));
        await h.Db.SaveChangesAsync();

        await h.Chat.SendMessageAsync(h.Edit(conversationId, messages[2].Id, "NOVA-2"));

        Assert.Contains("ANEXO-MANTIDO", JsonSerializer.Serialize(h.Loop.Request));
        var moved = await h.Db.ChatAttachments.SingleAsync();
        Assert.NotEqual(messages[2].Id, moved.MessageId);
    }

    [Fact]
    public async Task EditKeepsAnImageAndTheModelSeesItInTheSameTurn()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "MENSAGEM-ANTIGA"));
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
        h.Db.ChatAttachments.Add(new ChatAttachment(messages[0].Id, 0, "foto.png", "image/png", png));
        await h.Db.SaveChangesAsync();

        await h.Chat.SendMessageAsync(h.Edit(conversationId, messages[0].Id, "NOVA"));

        Assert.Contains("input_image", JsonSerializer.Serialize(h.Loop.Request));
        Assert.NotEqual(messages[0].Id, (await h.Db.ChatAttachments.SingleAsync()).MessageId);
    }

    [Fact]
    public async Task EditOfASpokenMessageHidesItsSpokenAnswerAndKeepsTheRest()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "PRIMEIRA"), ("assistant", "RESPOSTA-1"), ("user", "DITO-EM-VOZ"), ("assistant", "RESPOSTA-FALADA"));
        messages[3].AttachAuditData(null, null, null, "{\"voiceSegments\":{\"version\":1,\"state\":\"complete\",\"segments\":[]}}");
        await h.Db.SaveChangesAsync();

        await h.Chat.SendMessageAsync(h.Edit(conversationId, messages[2].Id, "DIGITADO"));

        var sent = JsonSerializer.Serialize(h.Loop.Request);
        Assert.Contains("RESPOSTA-1", sent);
        Assert.Contains("DIGITADO", sent);
        Assert.DoesNotContain("DITO-EM-VOZ", sent);
        Assert.DoesNotContain("RESPOSTA-FALADA", sent);
        Assert.Equal(new[] { "PRIMEIRA", "RESPOSTA-1", "DIGITADO", "Certo." }, (await h.VisibleAsync(conversationId)).Select(m => m.Content));
    }

    [Fact]
    public async Task EditInTheMiddleHidesLaterAnswersButKeepsTheProactiveNotice()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(
            ("user", "A1"), ("assistant", "RA1"), ("user", "MENSAGEM-ANTIGA-2"), ("assistant", "RA2-SUBSTITUIDA"),
            ("assistant", "AVISO-PROATIVO"), ("user", "MENSAGEM-ANTIGA-3"), ("assistant", "RA3-SUBSTITUIDA"));
        messages[4].MarkProactive(1);
        await h.Db.SaveChangesAsync();

        await h.Chat.SendMessageAsync(h.Edit(conversationId, messages[2].Id, "NOVA-2"));

        var sent = JsonSerializer.Serialize(h.Loop.Request);
        Assert.Contains("RA1", sent);
        Assert.Contains("NOVA-2", sent);
        foreach (var hidden in new[] { "MENSAGEM-ANTIGA-2", "RA2-SUBSTITUIDA", "MENSAGEM-ANTIGA-3", "RA3-SUBSTITUIDA" })
            Assert.DoesNotContain(hidden, sent);
        var visible = await h.VisibleAsync(conversationId);
        Assert.Equal(new[] { messages[0].Id, messages[1].Id, messages[4].Id }, visible.Take(3).Select(m => m.Id));
        Assert.Equal("NOVA-2", visible[3].Content);
        Assert.Equal(5, visible.Count);
    }

    [Fact]
    public async Task EditOfTheFirstMessageGeneratesTheTitleFromTheNewText()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "MENSAGEM-ANTIGA-1"), ("assistant", "RESPOSTA-ANTIGA-1"));

        await h.Chat.SendMessageAsync(h.Edit(conversationId, messages[0].Id, "NOVA-1"));

        var job = Assert.Single(h.Titles);
        Assert.Equal("NOVA-1", job.UserContent);
        Assert.Equal("Certo.", job.AssistantContent);
    }

    [Fact]
    public async Task RefusedEditsChangeNothing()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "U1"), ("assistant", "A1"), ("user", "U2"), ("assistant", "A2"));
        var (otherId, otherMessages) = await h.SeedAsync(("user", "ESTRANHA"));
        var proactive = await h.SeedProactiveAsync(conversationId, "AVISO");
        var before = (await h.VisibleAsync(conversationId)).Select(m => m.Id).ToArray();

        await AssertRefusedAsync(h, h.Edit(conversationId, otherMessages[0].Id, "X"));
        await AssertRefusedAsync(h, h.Edit(conversationId, messages[1].Id, "X"));
        await AssertRefusedAsync(h, h.Edit(conversationId, proactive, "X"));
        await AssertRefusedAsync(h, h.Edit(conversationId, Guid.NewGuid(), "X"));
        await AssertRefusedAsync(h, h.Edit(conversationId, messages[2].Id, "X", handsFree: true));
        await AssertRefusedAsync(h, h.Edit(conversationId, messages[2].Id, "X", researchJobId: Guid.NewGuid()));
        await AssertRefusedAsync(h, h.Edit(conversationId, Guid.Empty, "X"));

        Assert.Equal(before, (await h.VisibleAsync(conversationId)).Select(m => m.Id));
        Assert.Empty(h.Loop.Requests);

        await h.Chat.SendMessageAsync(h.Edit(conversationId, messages[2].Id, "NOVA-2"));
        await AssertRefusedAsync(h, h.Edit(conversationId, messages[2].Id, "DE-NOVO"));
        Assert.Contains((await h.VisibleAsync(conversationId)), m => m.Content == "NOVA-2");
    }

    [Fact]
    public async Task ReusedTurnIdIsRefusedAndLeavesTheMessageAsItWas()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "U1"), ("assistant", "A1"), ("user", "U2"));
        var request = h.Edit(conversationId, messages[2].Id, "NOVA-2");
        h.Registry.Register(request.TurnId!.Value, Guid.NewGuid());

        var error = await Assert.ThrowsAnyAsync<Exception>(() => h.Chat.SendMessageAsync(request));

        Assert.True(error is TurnAlreadyUsedException || error.InnerException is TurnAlreadyUsedException, error.GetType().Name);
        var visible = await h.VisibleAsync(conversationId);
        Assert.Equal(3, visible.Count);
        Assert.Equal("U2", visible[2].Content);
    }

    [Fact]
    public async Task ModelFailureAfterAcceptanceKeepsTheEditAndStoresTheAudit()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "U1"), ("assistant", "A1"), ("user", "U2"), ("assistant", "A2"));
        h.Loop.Failure = new LlmRequestException("falha simulada", ChatEditHarness.FailedAudit);
        var request = h.Edit(conversationId, messages[2].Id, "NOVA-2");

        await Assert.ThrowsAsync<LlmRequestException>(() => h.Chat.SendMessageAsync(request));

        var visible = await h.VisibleAsync(conversationId);
        Assert.Equal(new[] { messages[0].Id, messages[1].Id }, visible.Take(2).Select(m => m.Id));
        Assert.Equal("NOVA-2", visible[2].Content);
        var audit = await h.Db.LlmRequestAudits.SingleAsync(a => a.UserMessageId == visible[2].Id);
        Assert.False(audit.Success);
    }

    [Fact]
    public async Task StreamAnnouncesTheUserMessageBeforeAFailedModelCallAndStoresItsAudit()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "U1"), ("assistant", "A1"), ("user", "U2"));
        h.Loop.Failure = new LlmRequestException("falha simulada", ChatEditHarness.FailedAudit);
        var request = h.Edit(conversationId, messages[2].Id, "NOVA-2");
        var events = new List<ChatStreamEvent>();

        await Assert.ThrowsAsync<LlmRequestException>(async () =>
        {
            await foreach (var streamEvent in h.Chat.StreamMessageAsync(request)) events.Add(streamEvent);
        });

        var announced = Assert.Single(events);
        Assert.Equal("conversation", announced.Type);
        var visible = await h.VisibleAsync(conversationId);
        Assert.Equal(announced.UserMessageId, visible[2].Id);
        Assert.False((await h.Db.LlmRequestAudits.SingleAsync(a => a.UserMessageId == visible[2].Id)).Success);
    }

    private static async Task AssertRefusedAsync(ChatEditHarness h, SendMessageRequest request)
    {
        var error = await Assert.ThrowsAsync<ArgumentException>(() => h.Chat.SendMessageAsync(request));
        Assert.Equal(nameof(SendMessageRequest.ReplaceMessageId), error.ParamName);
        Assert.StartsWith(ChatMessageEdit.InvalidText, error.Message);
    }
}

// Shared by the in-memory and PostgreSQL edit tests: one ChatService with a scripted model.
public sealed class ChatEditHarness : IAsyncDisposable
{
    public static readonly LlmRequestAuditData FailedAudit = new("fake", "fake", false, 1, "{}", 500, "{}", null, null);

    private readonly AegisMetrics metrics = new();
    private static readonly DateTimeOffset Start = DateTimeOffset.UtcNow.AddDays(-1);

    private ChatEditHarness(AegisDbContext db)
    {
        Db = db;
        Registry = new ActiveTurnRegistry(metrics);
        var voice = DispatchProxy.Create<IVoiceService, HandsFreeVoiceTests.Proxy>();
        ((HandsFreeVoiceTests.Proxy)(object)voice).Call = (method, args) => method.Name switch
        {
            nameof(IVoiceService.RegisterTurnAsync) => Task.FromResult(Registry.Register((Guid)args![0]!, (Guid)args[1]!)),
            nameof(IVoiceService.CancelTurnAsync) => Task.FromResult(Registry.CancelAndGetInfo((Guid)args![0]!, (string)args[1]!).Result),
            _ => throw new NotSupportedException(method.Name)
        };
        var titles = DispatchProxy.Create<IConversationTitleJobQueue, HandsFreeVoiceTests.Proxy>();
        ((HandsFreeVoiceTests.Proxy)(object)titles).Call = (method, args) =>
        {
            if (method.Name == nameof(IConversationTitleJobQueue.EnqueueAsync)) Titles.Add((ConversationTitleJob)args![0]!);
            return ValueTask.CompletedTask;
        };
        Chat = new ChatService(db, new PromptBuilder(new Runtime()), Loop, titles, Registry, voice);
    }

    public AegisDbContext Db { get; }
    public ActiveTurnRegistry Registry { get; }
    public ChatService Chat { get; }
    public ScriptedLoop Loop { get; } = new();
    public List<ConversationTitleJob> Titles { get; } = [];

    public static Task<ChatEditHarness> CreateAsync() => Task.FromResult(Create(new AegisDbContext(
        new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options)));

    public static ChatEditHarness Create(AegisDbContext db) => new(db);

    public async Task<(Guid ConversationId, ChatMessage[] Messages)> SeedAsync(params (string Role, string Content)[] items)
    {
        var conversation = new Conversation("Teste");
        Db.Conversations.Add(conversation);
        var messages = new List<ChatMessage>();
        for (var i = 0; i < items.Length; i++)
        {
            var message = new ChatMessage(conversation.Id, items[i].Role, items[i].Content, Start.AddMinutes(messages.Count + 1));
            Db.ChatMessages.Add(message);
            messages.Add(message);
        }
        await Db.SaveChangesAsync();
        return (conversation.Id, messages.ToArray());
    }

    public async Task<Guid> SeedProactiveAsync(Guid conversationId, string content)
    {
        var message = new ChatMessage(conversationId, "assistant", content, Start.AddMinutes(50));
        message.MarkProactive(1);
        Db.ChatMessages.Add(message);
        await Db.SaveChangesAsync();
        return message.Id;
    }

    public async Task<List<ChatMessage>> VisibleAsync(Guid conversationId) =>
        await Db.ChatMessages.Where(m => m.ConversationId == conversationId)
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync();

    public SendMessageRequest Edit(Guid conversationId, Guid messageId, string content, bool handsFree = false, Guid? researchJobId = null) =>
        new()
        {
            TurnId = Guid.NewGuid(),
            ConversationId = conversationId,
            ReplaceMessageId = messageId,
            Content = content,
            Origin = handsFree ? "hands_free" : null,
            ResearchJobId = researchJobId,
        };

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        Registry.Dispose();
        metrics.Dispose();
    }

    public sealed class ScriptedLoop : IAegisToolLoop
    {
        private static readonly LlmRequestAuditData Audit = new("fake", "fake", true, 1, "{}", 200, "{}", null, null);
        public ModelRequest? Request;
        public List<ModelRequest> Requests { get; } = [];
        public Exception? Failure;
        /// <summary>When set, the stream pauses after a partial token until this task completes.</summary>
        public Task? Gate;

        public Task<ModelToolResponse> RunAsync(ModelRequest request, ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            Request = request;
            Requests.Add(request);
            if (Failure is not null) throw Failure;
            return Task.FromResult(new ModelToolResponse("Certo.", "fake", "fake", ModelPurpose.Chat, [], [], null, null, Audit));
        }

        public async IAsyncEnumerable<ModelStreamChunk> StreamAsync(ModelRequest request, ToolExecutionContext context,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Request = request;
            Requests.Add(request);
            if (Failure is not null) throw Failure;
            if (Gate is { } gate)
            {
                // A partial answer that waits until the test releases it, or the turn is cancelled.
                yield return new("Parcial", false);
                await gate.WaitAsync(cancellationToken);
                yield return new(null, true, "fake", "fake", ModelPurpose.Chat, AuditData: Audit);
                yield break;
            }
            yield return new("Certo.", false);
            yield return new(null, true, "fake", "fake", ModelPurpose.Chat, AuditData: Audit);
        }
    }

    private sealed class Runtime : IRuntimeContextProvider
    {
        public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default) => Task.FromResult("Horário atual");
    }
}
