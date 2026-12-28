// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Diagnostics.Metrics;
using Aegis.Api.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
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
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Chat;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class FinalSpeechSegmentTests
{
    [Fact]
    public void ParserEmitsOnlyClosedUnitsAcrossEveryCharacterIncludingEscapes()
    {
        var parser = new FinalSpeechSegmentParser();
        const string first = "Claro, o Dr. Ávila chega às 15:30, por R$ 2,50.";
        var json = JsonSerializer.Serialize(new { segments = new[] { first, "Ele disse \"não\"." }, continuation = "close" });
        var emitted = new List<string>();
        foreach (var ch in json) emitted.AddRange(parser.Append(ch.ToString()));
        Assert.Equal(new[] { first, "Ele disse \"não\"." }, emitted);
        var partial = new FinalSpeechSegmentParser();
        Assert.Empty(partial.Append("{\"segments\":[\"Isso ainda não terminou"));
        Assert.Equal(new[] { "Isso ainda não terminou." }, partial.Append(".\",\"Segundo"));
    }

    [Theory]
    [InlineData("{\"segments\":[123]")]
    [InlineData("{\"segments\":[{\"content\":\"oi\"}")]
    [InlineData("{\"segments\":[\" \"")]
    public void ParserRejectsInvalidCommittedValues(string json) =>
        Assert.ThrowsAny<Exception>(() => new FinalSpeechSegmentParser().Append(json));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnnouncesDelegatedResearchBeforeTheWorkerCanClaimIt(bool handsFree)
    {
        using var fixture = new Fixture();
        var queue = new ResearchJobStore(fixture.Db, TimeProvider.System);
        var chat = fixture.CreateChat(webSearch: new WebSearchOptions(), researchQueue: queue);
        const string intent = "Vou comparar as fontes oficiais e trazer um resumo.";
        const string brief = "Compare os relatórios públicos sobre mobilidade de São Paulo e Recife.";
        fixture.Model.ResearchDelegation = new("research", "delegate_web_research",
            JsonSerializer.SerializeToElement(new { intent, brief }));
        var request = new SendMessageRequest
        {
            Content = "Compare os relatórios das duas cidades.",
            TurnId = Guid.NewGuid(),
            Origin = handsFree ? "hands_free" : null,
            VoiceSessionId = handsFree ? Guid.NewGuid() : null,
            VoiceSegments = handsFree,
            AllowSilentIgnore = handsFree
        };
        await using var events = chat.StreamMessageAsync(request).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal("conversation", events.Current.Type);
        Assert.True(await events.MoveNextAsync());
        var announcement = events.Current;
        Assert.Equal(handsFree ? "final_segment" : "token", announcement.Type);
        Assert.Equal(intent, announcement.Content);
        Assert.Empty(await fixture.Db.ResearchJobs.ToListAsync());
        if (handsFree)
        {
            await using var pcm = await fixture.Voice.StartSegmentSpeechAsync(new(announcement.TurnId!.Value,
                Guid.NewGuid(), announcement.AssistantMessageId!.Value, announcement.SegmentId!.Value, 0));
            Assert.Equal(intent, Assert.Single(fixture.Speech.Requests).Text);
            fixture.Voice.CompleteSpeech(pcm.SpeechRequestId);
        }

        Assert.True(await events.MoveNextAsync());
        Assert.Equal("done", events.Current.Type);
        var messages = await fixture.Db.ChatMessages.ToListAsync();
        var user = Assert.Single(messages, message => message.Role == "user");
        Assert.Equal(handsFree ? user.Id : (Guid?)null, events.Current.ResearchJobId);
        Assert.Equal(intent, Assert.Single(messages, message => message.Role == "assistant").Content);
        Assert.Equal(user.Id, (await fixture.Db.ResearchJobs.SingleAsync()).UserMessageId);
        Assert.Equal(brief, (await queue.ClaimAsync(default))?.Content);
        Assert.Null(Assert.Single(fixture.Model.Requests).NativeSearchActionBudget);
        Assert.False(await events.MoveNextAsync());
    }

    [Fact]
    public async Task FirstPersistedSegmentCanBeSynthesizedWhileModelIsStillGenerating()
    {
        using var fixture = new Fixture();
        await using var events = fixture.Chat.StreamMessageAsync(fixture.Request()).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal("conversation", events.Current.Type);
        Assert.True(await events.MoveNextAsync());
        var first = events.Current;
        Assert.Equal("final_segment", first.Type);
        Assert.Equal(0, first.Sequence);
        Assert.False(fixture.Model.Finished);
        Assert.False(fixture.Voice.TryCompleteTurnWithoutSpeech(first.TurnId!.Value));
        var persisted = await fixture.Db.ChatMessages.SingleAsync(x => x.Id == first.AssistantMessageId);
        Assert.Equal("Ora, tudo certo.", persisted.Content);
        Assert.Contains("generating", persisted.MetadataJson);
        await using var pcm = await fixture.Voice.StartSegmentSpeechAsync(new(first.TurnId!.Value, Guid.NewGuid(), persisted.Id, first.SegmentId!.Value, 0));
        Assert.Equal("Ora, tudo certo.", Assert.Single(fixture.Speech.Requests).Text);
        fixture.Voice.CompleteSpeech(pcm.SpeechRequestId);
        fixture.Model.Release.TrySetResult();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal("final_segment", events.Current.Type);
        Assert.Equal(1, events.Current.Sequence);
        var second = events.Current;
        Assert.True(await events.MoveNextAsync());
        Assert.Equal("done", events.Current.Type);
        Assert.Equal("continue", events.Current.VoiceContinuation);
        Assert.False(await events.MoveNextAsync());
        Assert.Equal("Ora, tudo certo. Quer conferir mais alguma coisa?", persisted.Content);
        Assert.Contains("complete", persisted.MetadataJson);
        Assert.Single(await fixture.Db.ChatMessages.Where(x => x.Role == "assistant").ToListAsync());
        var modelRequest = Assert.Single(fixture.Model.Requests);
        Assert.Contains(modelRequest.Request.InputItems!, item =>
            item.GetProperty("role").GetString() == "developer" &&
            item.GetProperty("content").ValueKind == JsonValueKind.String &&
            item.GetProperty("content").GetString()!.Contains(HandsFreeReply.DeliveryGuidance, StringComparison.Ordinal));
        Assert.False(fixture.Voice.TryCompleteTurnWithoutSpeech(first.TurnId.Value));
        await using var lastPcm = await fixture.Voice.StartSegmentSpeechAsync(new(second.TurnId!.Value, Guid.NewGuid(), persisted.Id, second.SegmentId!.Value, 1));
        fixture.Voice.CompleteSpeech(lastPcm.SpeechRequestId);
        Assert.True(fixture.Voice.TryCompleteTurnWithoutSpeech(first.TurnId.Value));
        Assert.True(fixture.Voice.TryCompleteTurnWithoutSpeech(first.TurnId.Value));
    }

    [Fact]
    public async Task ParenthesesAreSilentAcrossSegmentsWithoutChangingHistoryOrSequence()
    {
        using var fixture = new Fixture();
        fixture.Model.Segments = [
            "Disponível (fonte",
            "(detalhe de referência)",
            "primária) com entrega amanhã (https://example.org).",
            "Fim （referência sem fechamento"
        ];
        fixture.Model.Release.TrySetResult();
        var events = new List<ChatStreamEvent>();

        await foreach (var item in fixture.Chat.StreamMessageAsync(fixture.Request()))
        {
            events.Add(item);
            if (item.Type != "final_segment") continue;
            await using var pcm = await fixture.Voice.StartSegmentSpeechAsync(new(item.TurnId!.Value, Guid.NewGuid(),
                item.AssistantMessageId!.Value, item.SegmentId!.Value, item.Sequence!.Value));
            fixture.Voice.CompleteSpeech(pcm.SpeechRequestId);
        }

        var segments = events.Where(item => item.Type == "final_segment").ToArray();
        Assert.Equal(fixture.Model.Segments, segments.Select(item => item.Content));
        Assert.Equal(new[] { "Disponível", "", "com entrega amanhã.", "Fim" },
            fixture.Speech.Requests.Select(request => request.Text));
        Assert.True(fixture.Voice.TryCompleteTurnWithoutSpeech(segments[0].TurnId!.Value));
        var persisted = await fixture.Db.ChatMessages.SingleAsync(x => x.Role == "assistant");
        Assert.Equal(string.Join(' ', fixture.Model.Segments), persisted.Content);
        using var metadata = JsonDocument.Parse(persisted.MetadataJson!);
        var saved = metadata.RootElement.GetProperty("voiceSegments").GetProperty("segments");
        Assert.Equal(fixture.Model.Segments[1], saved[1].GetProperty("Content").GetString());
        Assert.Equal("", saved[1].GetProperty("SpokenContent").GetString());
    }

    [Fact]
    public async Task ReplayingAWholeAnswerOmitsParentheticalTextOnlyFromSpeech()
    {
        using var fixture = new Fixture();
        const string answer = "Use no sábado (apenas se houver sol (fonte local)). A opção （extra） funciona.";
        fixture.Model.Answer = answer;
        var reply = Assert.IsType<SendMessageResponse>(await fixture.Chat.SendMessageAsync(
            new SendMessageRequest { Content = "Qual opção funciona?" }));
        await using var pcm = await fixture.Voice.StartSpeechAsync(new(Guid.NewGuid(), Guid.NewGuid(), reply.Message.Id));

        Assert.Equal("Use no sábado. A opção funciona.", Assert.Single(fixture.Speech.Requests).Text);
        Assert.Equal(answer, reply.Message.Content);
        Assert.Equal(answer, (await fixture.Db.ChatMessages.SingleAsync(x => x.Role == "assistant")).Content);
    }

    [Fact]
    public async Task ReplayingAProactiveMessageUsesItsConversationAndAllowsADictatedReply()
    {
        using var fixture = new Fixture();
        var conversation = new Conversation("Aegis");
        var notice = conversation.AddProactiveMessage("O prazo agora é amanhã às 17h.", DateTimeOffset.UtcNow);
        fixture.Db.Conversations.Add(conversation);
        await fixture.Db.SaveChangesAsync();
        var turnId = Guid.NewGuid();
        var speechRequestId = Guid.NewGuid();

        Assert.Null(fixture.Registry.Find(turnId));
        await using var audio = await fixture.Voice.StartSpeechAsync(new(turnId, speechRequestId, notice.Id));

        var speech = Assert.Single(fixture.Speech.Requests);
        Assert.Equal(turnId, speech.TurnId);
        Assert.Equal(conversation.Id, speech.ConversationId);
        Assert.Equal(notice.Content, speech.Text);
        Assert.Equal(notice.Id, fixture.Registry.Find(turnId)?.AssistantMessageId);
        Assert.True((await fixture.Db.ChatMessages.SingleAsync()).IsProactive);

        fixture.Voice.CompleteSpeech(speechRequestId);
        var reply = await fixture.Chat.SendMessageAsync(new SendMessageRequest { ConversationId = conversation.Id,
            ReplyToMessageId = notice.Id, Content = "Qual é o horário?" });
        Assert.Equal(conversation.Id, reply?.ConversationId);
        Assert.Contains(Assert.Single(fixture.Model.Requests).Request.InputItems!, item =>
            item.GetProperty("role").GetString() == "user" && item.GetProperty("content").ToString().Contains("avisoRespondido"));
    }

    [Theory]
    [InlineData(true, true, "Pega o livro antes de sair.")]
    [InlineData(true, false, "Lembrete: Pega o livro antes de sair.")]
    [InlineData(false, true, "Lembrete: Pega o livro antes de sair.")]
    public async Task SpeechSkipsTheFixedHeadingOnlyForSpokenReminders(bool proactive, bool reminderMetadata,
        string expectedSpeech)
    {
        using var fixture = new Fixture();
        const string savedText = "Lembrete: Pega o livro antes de sair.";
        var conversation = new Conversation("Aegis");
        var message = proactive
            ? conversation.AddProactiveMessage(savedText, DateTimeOffset.UtcNow)
            : conversation.AddMessage("assistant", savedText);
        if (reminderMetadata)
            message.AttachAuditData(null, null, null, JsonSerializer.Serialize(new
            {
                spokenReminder = new { reminderId = Guid.NewGuid(), Generation = 1, nodeId = Guid.NewGuid() }
            }));
        fixture.Db.Conversations.Add(conversation);
        await fixture.Db.SaveChangesAsync();

        await using var audio = await fixture.Voice.StartSpeechAsync(new(Guid.NewGuid(), Guid.NewGuid(), message.Id));

        Assert.Equal(expectedSpeech, Assert.Single(fixture.Speech.Requests).Text);
        Assert.Equal(savedText, (await fixture.Db.ChatMessages.SingleAsync()).Content);
    }

    [Fact]
    public async Task ReplayingSavedMessageKeepsTheAnswerInProgressAndCancelsOnlyItsOwnSpeech()
    {
        using var fixture = new Fixture();
        var conversation = new Conversation("Aegis");
        var saved = conversation.AddMessage("assistant", "Mensagem salva.");
        fixture.Db.Conversations.Add(conversation);
        await fixture.Db.SaveChangesAsync();
        var answer = fixture.Registry.Register(Guid.NewGuid(), conversation.Id);
        var speechRequestId = Guid.NewGuid();

        await using var audio = await fixture.Voice.StartSpeechAsync(new(Guid.NewGuid(), speechRequestId, saved.Id));
        Assert.True(fixture.Registry.IsCurrent(conversation.Id, answer.TurnId));
        Assert.False(answer.Cancellation.IsCancellationRequested);

        await fixture.Voice.CancelSpeechAsync(speechRequestId);
        Assert.True(fixture.Registry.IsCurrent(conversation.Id, answer.TurnId));
        Assert.False(answer.Cancellation.IsCancellationRequested);
    }

    [Fact]
    public async Task ReplyToNoticeRejectsMissingDestinationOrdinaryMessagesAndInvalidConversationsBeforeSending()
    {
        using var fixture = new Fixture();
        var source = new Conversation("Aegis");
        var other = new Conversation("Outra conversa");
        var deleted = new Conversation("Conversa excluída");
        var notice = source.AddProactiveMessage("O prazo mudou.", DateTimeOffset.UtcNow);
        var reply = source.AddMessage("assistant", "Uma resposta comum.");
        var hiddenNotice = deleted.AddProactiveMessage("Aviso anterior.", DateTimeOffset.UtcNow);
        deleted.Delete();
        fixture.Db.Conversations.AddRange(source, other, deleted);
        await fixture.Db.SaveChangesAsync();

        foreach (var invalid in new[] { (ConversationId: (Guid?)null, MessageId: notice.Id),
            (ConversationId: (Guid?)other.Id, MessageId: notice.Id), (ConversationId: (Guid?)source.Id, MessageId: reply.Id),
            (ConversationId: (Guid?)deleted.Id, MessageId: hiddenNotice.Id) })
        {
            var request = new SendMessageRequest { TurnId = Guid.NewGuid(), ConversationId = invalid.ConversationId,
                ReplyToMessageId = invalid.MessageId, Content = "Quando?" };
            var controller = new ChatController(fixture.Chat, fixture.Voice, NullLogger<ChatController>.Instance)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
            await using var body = new MemoryStream();
            controller.Response.Body = body;
            await controller.StreamMessage(request, default);
            Assert.Equal(StatusCodes.Status400BadRequest, controller.Response.StatusCode);
            Assert.Contains("invalid_message_reply", System.Text.Encoding.UTF8.GetString(body.ToArray()));
            Assert.IsType<BadRequestObjectResult>((await controller.SendMessage(request, default)).Result);
        }
        Assert.Empty(fixture.Model.Requests);
        Assert.Equal(3, await fixture.Db.ChatMessages.CountAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ResearchEvidenceSurvivesTheResponseAndConversationHistory(bool segmented, bool includeProgress)
    {
        using var fixture = new Fixture();
        using var output = JsonDocument.Parse("""
            [
              {"type":"web_search_call","status":"completed","action":{"type":"search","sources":[
                {"type":"url","url":"https://example.org/source"}
              ]}},
              {"type":"message","phase":"final_answer","content":[
                {"type":"output_text","text":"Resposta natural.","annotations":[
                  {"type":"url_citation","url":"https://example.org/source","title":"Fonte","start_index":0,"end_index":8}
                ]}
              ]}
            ]
            """);
        fixture.Model.ResearchOutputs = output.RootElement.EnumerateArray().Select(item => item.Clone()).ToArray();
        var chat = fixture.CreateChat(webSearch: new WebSearchOptions());

        Guid conversationId;
        WebResearchEvidence? evidence;
        string answer;
        if (segmented)
        {
            fixture.Model.Release.TrySetResult();
            var events = new List<ChatStreamEvent>();
            var request = fixture.Request(includeProgress);
            await foreach (var item in chat.StreamMessageAsync(request)) events.Add(item);
            var done = Assert.Single(events.Where(item => item.Type == "done"));
            conversationId = done.ConversationId!.Value;
            evidence = done.WebResearch;
            answer = string.Join(" ", events.Where(item => item.Type == "final_segment").Select(item => item.Content));
            var progress = events.Where(item => item.Type == "web_research_sources").ToArray();
            if (includeProgress)
            {
                var item = Assert.Single(progress);
                Assert.Equal(conversationId, item.ConversationId);
                Assert.Equal(request.TurnId, item.TurnId);
                Assert.Equal(new WebResearchSourceCount("https://example.org/source", 1), Assert.Single(item.Sources!));
                Assert.Equal("conversation", events[0].Type);
            }
            else Assert.Empty(progress);
        }
        else
        {
            var reply = Assert.IsType<SendMessageResponse>(await chat.SendMessageAsync(
                new SendMessageRequest { Content = "Pesquise a fonte." }));
            conversationId = reply.ConversationId;
            evidence = reply.Message.WebResearch;
            answer = reply.Message.Content;
        }

        Assert.NotNull(evidence);
        Assert.Equal("https://example.org/source", Assert.Single(evidence!.Sources).Url);
        Assert.Equal("Resposta natural.", answer);
        Assert.Equal(8, Assert.Single(evidence.Citations).EndIndex);
        Assert.Equal(segmented ? 2 : 1, fixture.Model.Requests.Count);
        if (segmented) Assert.Null(fixture.Model.Requests[0].NativeSearchActionBudget);
        Assert.True(fixture.Model.Requests[^1].NativeSearchActionBudget > 0);

        var conversation = Assert.IsType<ConversationResponse>(await chat.GetConversationAsync(conversationId));
        var message = Assert.Single(conversation.Messages.Where(item => item.Role == "assistant"));
        Assert.Equal(answer, message.Content);
        Assert.NotNull(message.WebResearch);
        Assert.Equal(evidence.Sources.ToArray(), message.WebResearch!.Sources.ToArray());
        Assert.Equal(evidence.Citations.ToArray(), message.WebResearch.Citations.ToArray());
        Assert.Null(Assert.Single(conversation.Messages.Where(item => item.Role == "user")).WebResearch);
    }

    [Fact]
    public async Task AnswerHeldAtZeroVolumeIsDescribedToTheModelAsNotHeard()
    {
        using var fixture = new Fixture();
        fixture.Model.Release.TrySetResult();
        var initial = new List<ChatStreamEvent>();
        await foreach (var item in fixture.Chat.StreamMessageAsync(fixture.Request())) initial.Add(item);
        var first = initial.Single(x => x.Type == "final_segment" && x.Sequence == 0);
        var pointer = new VoicePlaybackInterruption(first.TurnId!.Value, first.AssistantMessageId!.Value,
            first.SegmentId!.Value, 0, 0, null);
        var request = new SendMessageRequest
        {
            TurnId = Guid.NewGuid(), ConversationId = first.ConversationId, Origin = "hands_free",
            VoiceSessionId = Guid.NewGuid(), VoiceSegments = true, Content = "O que você falou?",
            InterruptedPlayback = pointer
        };
        await foreach (var _ in fixture.Chat.StreamMessageAsync(request)) { }
        var context = fixture.Model.Requests[1].Request.InputItems!
            .Select(x => x.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                ? content.GetString() : null).Single(x => x?.Contains("milissegundosOuvidosNoTrecho") == true)!;
        Assert.Contains("\"unidadesIntegralmenteOuvidas\":0", context);
        Assert.Contains("\"milissegundosOuvidosNoTrecho\":0", context);
        Assert.Contains("\"trechoIntegralmenteOuvido\":false", context);
    }

    [Fact]
    public async Task UnheardAnswerRecordedInItsConversationReachesTheModelOnTheOrdinaryPath()
    {
        using var fixture = new Fixture();
        fixture.Model.Release.TrySetResult();
        var initial = new List<ChatStreamEvent>();
        await foreach (var item in fixture.Chat.StreamMessageAsync(fixture.Request())) initial.Add(item);
        var first = initial.Single(x => x.Type == "final_segment" && x.Sequence == 0);
        var pointer = new VoicePlaybackInterruption(first.TurnId!.Value, first.AssistantMessageId!.Value,
            first.SegmentId!.Value, 0, 0, null);
        // Another conversation, or a message that is not part of the answer, never records anything.
        Assert.False(await fixture.Chat.RecordUnheardPlaybackAsync(Guid.NewGuid(), pointer));
        Assert.False(await fixture.Chat.RecordUnheardPlaybackAsync(first.ConversationId!.Value,
            pointer with { AssistantMessageId = Guid.NewGuid() }));
        Assert.True(await fixture.Chat.RecordUnheardPlaybackAsync(first.ConversationId!.Value, pointer));
        // The next ordinary turn of that conversation carries no pointer at all.
        var request = new SendMessageRequest
        {
            TurnId = Guid.NewGuid(), ConversationId = first.ConversationId, Origin = "hands_free",
            VoiceSessionId = Guid.NewGuid(), VoiceSegments = true, Content = "O que você falou?"
        };
        await foreach (var _ in fixture.Chat.StreamMessageAsync(request)) { }
        var context = fixture.Model.Requests[1].Request.InputItems!
            .Select(x => x.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                ? content.GetString() : null).Single(x => x?.Contains("milissegundosOuvidosNoTrecho") == true)!;
        Assert.Contains("\"unidadesIntegralmenteOuvidas\":0", context);
        Assert.Contains("\"trechoIntegralmenteOuvido\":false", context);
        Assert.Contains("volume zerado", context);
    }

    [Fact]
    public async Task InterruptedPlaybackSurvivesAnInterveningQuestionInModelContext()
    {
        using var fixture = new Fixture();
        fixture.Model.Release.TrySetResult();
        var initial = new List<ChatStreamEvent>();
        await foreach (var item in fixture.Chat.StreamMessageAsync(fixture.Request())) initial.Add(item);
        var first = initial.Single(x => x.Type == "final_segment" && x.Sequence == 0);
        var second = initial.Single(x => x.Type == "final_segment" && x.Sequence == 1);
        var pointer = new VoicePlaybackInterruption(first.TurnId!.Value, first.AssistantMessageId!.Value,
            second.SegmentId!.Value, 1, 12000, 48000);
        var request = new SendMessageRequest
        {
            TurnId = Guid.NewGuid(), ConversationId = first.ConversationId, Origin = "hands_free",
            VoiceSessionId = Guid.NewGuid(), VoiceSegments = true, Content = "Pera, sobre o que era?",
            InterruptedPlayback = pointer
        };
        await foreach (var _ in fixture.Chat.StreamMessageAsync(request)) { }
        var interruptingMessage = await fixture.Db.ChatMessages.SingleAsync(x => x.Content == request.Content);
        Assert.Contains("voicePlayback", interruptingMessage.MetadataJson);
        Assert.Equal(request.Content, interruptingMessage.Content);
        var interruptContext = fixture.Model.Requests[1].Request.InputItems!
            .Select(x => x.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                ? content.GetString() : null).Single(x => x?.Contains("milissegundosOuvidosNoTrecho") == true)!;
        Assert.Contains("Ora, tudo certo.", interruptContext);
        Assert.Contains("Quer conferir mais alguma coisa?", interruptContext);
        Assert.Contains("\"milissegundosOuvidosNoTrecho\":500", interruptContext);
        Assert.Contains("\"unidadesIntegralmenteOuvidas\":1", interruptContext);
        Assert.Contains("\"trechoIntegralmenteOuvido\":false", interruptContext);

        await fixture.Chat.SendMessageAsync(new SendMessageRequest { ConversationId = first.ConversationId, Content = "Pode continuar, então." });
        var nextContext = fixture.Model.Requests.Last().Request.InputItems!
            .Select(x => x.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                ? content.GetString() : null).Single(x => x?.Contains("milissegundosOuvidosNoTrecho") == true)!;
        Assert.Contains("Pera, sobre o que era?", nextContext);
        Assert.Contains(fixture.Model.Requests.Last().Request.InputItems!, x =>
            x.GetProperty("role").GetString() == "developer" && x.GetProperty("content").ValueKind == JsonValueKind.String &&
            x.GetProperty("content").GetString()!.Contains("trecho parcialmente ouvido"));
        Assert.Contains(fixture.Model.Requests.Last().Request.InputItems!, x =>
            x.GetProperty("role").GetString() == "user" && x.GetProperty("content").ValueKind == JsonValueKind.String &&
            x.GetProperty("content").GetString()!.Contains("milissegundosOuvidosNoTrecho"));
    }

    [Fact]
    public async Task InvalidPlaybackReferenceDoesNotBecomeModelContextOrDiscardTheRequest()
    {
        using var fixture = new Fixture();
        fixture.Model.Release.TrySetResult();
        var initial = new List<ChatStreamEvent>();
        await foreach (var item in fixture.Chat.StreamMessageAsync(fixture.Request())) initial.Add(item);
        var first = initial.Single(x => x.Type == "final_segment" && x.Sequence == 0);
        var request = new SendMessageRequest
        {
            TurnId = Guid.NewGuid(), ConversationId = first.ConversationId, Origin = "hands_free",
            VoiceSessionId = Guid.NewGuid(), VoiceSegments = true, Content = "Outra pergunta",
            InterruptedPlayback = new VoicePlaybackInterruption(first.TurnId!.Value, first.AssistantMessageId!.Value,
                Guid.NewGuid(), 0, 12000, 48000)
        };
        await foreach (var _ in fixture.Chat.StreamMessageAsync(request)) { }
        var userMessage = await fixture.Db.ChatMessages.SingleAsync(x => x.Content == request.Content);
        Assert.Null(userMessage.MetadataJson);
        Assert.DoesNotContain(fixture.Model.Requests.Last().Request.InputItems!, x => x.GetRawText().Contains("milissegundosOuvidosNoTrecho"));
    }

    [Fact]
    public async Task PartialFailurePreservesSpokenPrefixAndCancelsAllUpstreamSegments()
    {
        using var fixture = new Fixture();
        fixture.Model.FailAfterFirst = true;
        await using var events = fixture.Chat.StreamMessageAsync(fixture.Request()).GetAsyncEnumerator();
        await events.MoveNextAsync();
        await events.MoveNextAsync();
        var first = events.Current;
        await using var pcm = await fixture.Voice.StartSegmentSpeechAsync(new(first.TurnId!.Value, Guid.NewGuid(), first.AssistantMessageId!.Value, first.SegmentId!.Value, 0));
        fixture.Voice.CompleteSpeech(pcm.SpeechRequestId);
        fixture.Model.Release.TrySetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await events.MoveNextAsync());
        var message = await fixture.Db.ChatMessages.SingleAsync(x => x.Role == "assistant");
        Assert.Equal(first.Content, message.Content);
        Assert.Contains("interrupted", message.MetadataJson);
        Assert.True(pcm.TurnCancellationToken.IsCancellationRequested);
        Assert.Contains(fixture.Speech.Requests[0].NativeRequestId, fixture.Speech.Cancelled);
        Assert.Null(fixture.Registry.FindSpeechSegment(first.TurnId.Value, first.SegmentId.Value));
    }

    [Fact]
    public async Task RejectedDuplicateSpeechRequestCannotCancelItsOriginalOwner()
    {
        using var fixture = new Fixture();
        await using var events = fixture.Chat.StreamMessageAsync(fixture.Request()).GetAsyncEnumerator();
        await events.MoveNextAsync();
        await events.MoveNextAsync();
        var segment = events.Current;
        var request = new StartSegmentSpeechRequest(segment.TurnId!.Value, Guid.NewGuid(), segment.AssistantMessageId!.Value, segment.SegmentId!.Value, 0);
        await using var pcm = await fixture.Voice.StartSegmentSpeechAsync(request);
        var controller = new VoiceSegmentsController(fixture.Voice)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await controller.Speech(request, CancellationToken.None);
        Assert.Equal(409, controller.Response.StatusCode);
        Assert.False(pcm.TurnCancellationToken.IsCancellationRequested);
        Assert.Empty(fixture.Speech.Cancelled);
        Assert.True(fixture.Registry.IsCurrent(segment.ConversationId!.Value, segment.TurnId.Value));
    }

    [Fact]
    public async Task RequestCancellationDuringTtsAcquisitionCancelsTheTurnAndNativeUnit()
    {
        using var fixture = new Fixture();
        fixture.Speech.HoldAcquisition = true;
        await using var events = fixture.Chat.StreamMessageAsync(fixture.Request()).GetAsyncEnumerator();
        await events.MoveNextAsync();
        await events.MoveNextAsync();
        var segment = events.Current;
        using var cancellation = new CancellationTokenSource();
        var pending = fixture.Voice.StartSegmentSpeechAsync(new(segment.TurnId!.Value, Guid.NewGuid(), segment.AssistantMessageId!.Value, segment.SegmentId!.Value, 0), cancellation.Token);
        await fixture.Speech.AcquisitionStarted.Task;
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(fixture.Registry.Find(segment.TurnId.Value)!.Cancellation.IsCancellationRequested);
        Assert.Contains(fixture.Speech.Requests[0].NativeRequestId, fixture.Speech.Cancelled);
    }

    [Fact]
    public void SegmentOwnershipOrderingReplayAndCapacityAreBounded()
    {
        using var metrics = new AegisMetrics();
        using var registry = new ActiveTurnRegistry(metrics);
        var turn = registry.Register(Guid.NewGuid(), Guid.NewGuid());
        registry.TryTransition(turn.TurnId, TurnStatus.Created, TurnStatus.GeneratingText);
        var message = Guid.NewGuid();
        var segments = Enumerable.Range(0, 4).Select(i => new FinalSpeechSegment(Guid.NewGuid(), i, message, $"Frase {i}.")).ToArray();
        Assert.False(registry.TryAuthorizeSpeechSegment(turn.TurnId, segments[1]));
        foreach (var segment in segments) Assert.True(registry.TryAuthorizeSpeechSegment(turn.TurnId, segment));
        Assert.False(registry.TryAuthorizeSpeechSegment(turn.TurnId, segments[0]));
        Assert.False(registry.TryBeginSegmentSpeech(turn.TurnId, segments[1].Id, Guid.NewGuid(), "out-of-order"));
        var request = Guid.NewGuid();
        Assert.True(registry.TryBeginSegmentSpeech(turn.TurnId, segments[0].Id, request, "first"));
        Assert.False(registry.TryBeginSegmentSpeech(turn.TurnId, segments[0].Id, Guid.NewGuid(), "replay"));
        Assert.True(registry.TryBeginSegmentSpeech(turn.TurnId, segments[1].Id, Guid.NewGuid(), "second"));
        Assert.False(registry.TryBeginSegmentSpeech(turn.TurnId, segments[2].Id, Guid.NewGuid(), "capacity"));
        registry.CompleteSegmentSpeech(request);
        Assert.True(registry.TryBeginSegmentSpeech(turn.TurnId, segments[2].Id, Guid.NewGuid(), "third"));
        Assert.False(registry.TryBeginSpeech(turn.TurnId, Guid.NewGuid(), "legacy-full-replay"));
        var cancellation = registry.CancelAndGetInfo(turn.TurnId, "test");
        Assert.Equal(new[] { "first", "second", "third" }, cancellation.SegmentNativeSpeechRequestIds);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task HandsFreeSkipsMandatorySemanticPrefetchButTextKeepsPolicy(bool handsFree, int expected)
    {
        using var fixture = new Fixture();
        var count = 0L;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, active) => { if (ReferenceEquals(instrument, fixture.Metrics.MemoryAutoContextRequests)) active.EnableMeasurementEvents(instrument); };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => count += value);
        listener.Start();
        var hybrid = new MemoryHybridRetriever(null!, null!, null!, new MemoryGraphOptions(), new MemorySemanticOptions(), new MemoryAutoContextOptions(), TimeProvider.System, fixture.Metrics);
        var chat = fixture.CreateChat(hybrid, new MemoryAutomaticOptions { Enabled = true });
        var request = new SendMessageRequest { Content = "Pergunta simples inédita.", Origin = handsFree ? "hands_free" : null, VoiceSessionId = Guid.NewGuid() };
        await chat.SendMessageAsync(request);
        Assert.Equal(expected, count);
        Assert.Single(await fixture.Db.MemoryExtractionJobs.ToListAsync());
        if (handsFree) Assert.Contains("memory_search", fixture.Model.Requests[0].Request.InputItems!.Last().GetRawText());
    }

    [Fact]
    public async Task LatencyDetailAddsStageTimingsOnlyToTheDoneEvent()
    {
        using var fixture = new Fixture();
        fixture.Model.Release.TrySetResult();
        var text = await StreamOverHttp(fixture.Chat, fixture.Voice, fixture.Request(), "1");
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines, line => line.Contains("\"type\":\"done\""));
        using var done = JsonDocument.Parse(lines[^1]);
        Assert.Equal("done", done.RootElement.GetProperty("type").GetString());
        var stages = LatencyStages(done.RootElement);
        Assert.InRange(stages.Count, 1, 64);
        Assert.All(stages, stage => Assert.Matches("^[a-z][a-z_.]{0,47}$", stage.Name));
        Assert.Equal(stages.Count, stages.Select(stage => stage.Name).Distinct().Count());
        var ordered = new[] { "chat.enter", "chat.prepare", "model.request_start", "chat.final_segment" }
            .Select(name => stages.Single(stage => stage.Name == name)).ToList();
        Assert.All(ordered, stage => Assert.True(stage.N >= 1));
        for (var i = 1; i < ordered.Count; i++) Assert.True(ordered[i - 1].EndMs <= ordered[i].EndMs);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task TypedAnnouncementIsSavedAndSpokenBeforeTheToolsAndTheEndSpeaksOnlyTheRest(bool speakAnnouncement, bool announcementWasSpoken)
    {
        using var fixture = new Fixture();
        var tool = new ProbeTool();
        var chat = fixture.CreateChat(tool: tool);
        fixture.Model.TypedAnnouncement = "Vou conferir isso agora.";
        fixture.Model.ToolCall = new("probe-1", tool.Name, JsonSerializer.SerializeToElement(new { }));
        var request = new SendMessageRequest { TurnId = Guid.NewGuid(), Content = "Confira.", SpeakAnnouncement = speakAnnouncement };
        var events = new List<ChatStreamEvent>();
        await foreach (var item in chat.StreamMessageAsync(request))
        {
            events.Add(item);
            if (item.Type != "announcement") continue;
            // The announcement is a saved message of its own at this point, while the tool has not answered yet.
            Assert.Equal(1, fixture.Model.Requests.Count);
            Assert.Equal("Vou conferir isso agora.", (await fixture.Db.GetChatMessageAsync(item.AssistantMessageId!.Value, CancellationToken.None))!.Content);
            if (announcementWasSpoken)
            {
                await using var playback = await fixture.Voice.StartSpeechAsync(new(Guid.NewGuid(), Guid.NewGuid(), item.AssistantMessageId!.Value));
                Assert.Equal("Vou conferir isso agora.", fixture.Speech.Requests[^1].Text.Trim());
            }
        }

        Assert.Equal(speakAnnouncement, events.Any(e => e.Type == "announcement"));
        var done = events.Single(e => e.Type == "done");
        var saved = (await fixture.Db.GetChatMessageAsync(done.AssistantMessageId!.Value, CancellationToken.None))!;
        Assert.Equal("Vou conferir isso agora.\n\nResultado final.", saved.Content);
        if (speakAnnouncement) Assert.Equal(saved.Id, events.Single(e => e.Type == "announcement").AssistantMessageId);
        Assert.Equal(1, fixture.Db.ChatMessages.Count(m => m.Role == "assistant"));

        await using var end = await fixture.Voice.StartSpeechAsync(new(request.TurnId!.Value, Guid.NewGuid(), saved.Id));
        var endText = fixture.Speech.Requests[^1].Text;
        if (announcementWasSpoken) { Assert.Equal("Resultado final.", endText.Trim()); }
        else Assert.Contains("Vou conferir isso agora.", endText);
    }

    [Fact]
    public async Task ToolNamesStayOutOfTheLatencyReport()
    {
        using var fixture = new Fixture();
        var tool = new ProbeTool();
        var chat = fixture.CreateChat(tool: tool);
        fixture.Model.ToolCall = new("probe-1", tool.Name, JsonSerializer.SerializeToElement(new { }));
        fixture.Model.Release.TrySetResult();
        var text = await StreamOverHttp(chat, fixture.Voice, fixture.Request(), "1");
        Assert.Equal(2, fixture.Model.Requests.Count);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using var done = JsonDocument.Parse(lines[^1]);
        Assert.Equal("done", done.RootElement.GetProperty("type").GetString());
        Assert.DoesNotContain(tool.Name, done.RootElement.GetProperty("latency").GetRawText());
        var tools = LatencyStages(done.RootElement).Where(stage => stage.Name == "tool").ToList();
        Assert.Single(tools);
        Assert.True(tools[0].N >= 1);
    }

    [Fact]
    public async Task WithoutTheDetailHeaderTheStreamIsUnchanged()
    {
        var plain = await RunScriptedVoiceTurn(null);
        var other = await RunScriptedVoiceTurn("0");
        Assert.DoesNotContain("latency", plain);
        Assert.DoesNotContain("latency", other);
        // Only the generated turn, message and conversation ids differ between runs.
        Assert.Equal(
            Regex.Replace(plain, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "<guid>"),
            Regex.Replace(other, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "<guid>"));
    }

    private static async Task<string> RunScriptedVoiceTurn(string? latencyDetail)
    {
        using var fixture = new Fixture();
        fixture.Model.Release.TrySetResult();
        return await StreamOverHttp(fixture.Chat, fixture.Voice, fixture.Request(), latencyDetail);
    }

    private static async Task<string> StreamOverHttp(ChatService chat, VoiceService voice, SendMessageRequest request, string? latencyDetail)
    {
        var controller = new ChatController(chat, voice, NullLogger<ChatController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        if (latencyDetail is not null) controller.Request.Headers["X-Aegis-Latency-Detail"] = latencyDetail;
        await using var body = new MemoryStream();
        controller.Response.Body = body;
        await controller.StreamMessage(request, default);
        return System.Text.Encoding.UTF8.GetString(body.ToArray());
    }

    private static List<(string Name, int EndMs, int N)> LatencyStages(JsonElement done) =>
        done.GetProperty("latency").GetProperty("stages").EnumerateArray()
            .Select(stage => (Name: stage.GetProperty("stage").GetString()!, EndMs: stage.GetProperty("endMs").GetInt32(),
                N: stage.GetProperty("n").GetInt32()))
            .ToList();

    private sealed class ProbeTool : IAegisTool
    {
        public string Name => "zz_latency_probe_tool";
        public string Description => "Leitura sintética";
        public JsonElement ParametersSchema => JsonSerializer.SerializeToElement(new { type = "object" });
        public Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AegisToolResult(true, "{}"));
    }

    private sealed class Fixture : IDisposable
    {
        public AegisDbContext Db { get; } = new(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public AegisMetrics Metrics { get; } = new();
        public ActiveTurnRegistry Registry { get; }
        public SpeechClient Speech { get; } = new();
        public SegmentModel Model { get; } = new();
        public VoiceService Voice { get; }
        public ChatService Chat { get; }
        private readonly IConversationTitleJobQueue titles;
        public Fixture()
        {
            Registry = new ActiveTurnRegistry(Metrics);
            Voice = new VoiceService(Db, Registry, Speech, new VoiceStatusCache(Speech));
            titles = DispatchProxy.Create<IConversationTitleJobQueue, HandsFreeVoiceTests.Proxy>();
            ((HandsFreeVoiceTests.Proxy)(object)titles).Call = (_, _) => ValueTask.CompletedTask;
            Chat = CreateChat();
        }
        public ChatService CreateChat(MemoryHybridRetriever? hybrid = null, MemoryAutomaticOptions? automatic = null,
            WebSearchOptions? webSearch = null, IResearchDelegationQueue? researchQueue = null, IAegisTool? tool = null) => new(Db, new PromptBuilder(new Runtime()),
            new AegisToolLoop(Model, new AegisToolRegistry(tool is null ? new IAegisTool[] { } : new[] { tool }), NullLogger<AegisToolLoop>.Instance, Metrics, webSearch), titles, Registry, Voice,
            hybrid: hybrid, automaticMemory: automatic, researchQueue: researchQueue);
        public SendMessageRequest Request(bool includeProgress = false) => new() { TurnId = Guid.NewGuid(), Content = "Como vai?", Origin = "hands_free", VoiceSessionId = Guid.NewGuid(), VoiceSegments = true, IncludeWebResearchSources = includeProgress };
        public void Dispose() { Db.Dispose(); Registry.Dispose(); Metrics.Dispose(); }
    }
    private sealed class Runtime : IRuntimeContextProvider
    {
        public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default) => Task.FromResult("Horário atual: 2026-10-31 12:00.");
    }
    private sealed class SpeechClient : IAegisSpeechClient
    {
        public List<SpeechRequest> Requests { get; } = [];
        public List<string> Cancelled { get; } = [];
        public bool HoldAcquisition;
        public TaskCompletionSource AcquisitionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<SpeechStreamResponse> StreamSpeechAsync(SpeechRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            AcquisitionStarted.TrySetResult();
            if (HoldAcquisition) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new SpeechStreamResponse(new MemoryStream([0, 1, 0, 2]), new("pcm_s16le", 24000, 1, "test"));
        }
        public Task CancelAsync(string nativeSpeechRequestId, CancellationToken cancellationToken = default) { Cancelled.Add(nativeSpeechRequestId); return Task.CompletedTask; }
        public Task<SpeechServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(new SpeechServiceStatus(true, true, "test", 24000, 1));
    }
    private sealed class SegmentModel : IAegisModelClient
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Finished, FailAfterFirst;
        public string[] Segments { get; set; } = ["Ora, tudo certo.", "Quer conferir mais alguma coisa?"];
        public string Answer { get; set; } = "Resposta natural.";
        public List<ModelToolRequest> Requests { get; } = [];
        public IReadOnlyList<JsonElement> ResearchOutputs { get; set; } = [];
        public ModelToolCall? ResearchDelegation { get; set; }
        private static readonly LlmRequestAuditData Audit = new("test", "test", true, 1, "{}", 200, "{}", null, null);
        public ModelToolCall? ToolCall { get; set; }
        public string? TypedAnnouncement { get; set; }
        public Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
        { Requests.Add(request); return Task.FromResult(new ModelToolResponse(Answer, "test", "test", ModelPurpose.Chat, [], ResearchOutputs, null, null, Audit)); }
        public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            // Stands in for the provider client, which writes this mark when its request starts.
            TurnLatencyProfile.Mark("model.request_start");
            if (TypedAnnouncement is { } typed)
            {
                // Typed answer: some text, then a tool, then the rest.
                if (Requests.Count == 1)
                {
                    yield return new(typed, false, [], []);
                    yield return new(null, true, [ToolCall!], [], Provider: "test", Model: "test", Purpose: ModelPurpose.Chat, AuditData: Audit);
                }
                else
                {
                    yield return new("Resultado final.", false, [], []);
                    yield return new(null, true, [], [], Provider: "test", Model: "test", Purpose: ModelPurpose.Chat, AuditData: Audit);
                }
                yield break;
            }
            if (ToolCall is { } call && Requests.Count == 1)
            {
                yield return new(null, true, [call], [], Provider: "test", Model: "test", Purpose: ModelPurpose.Chat, AuditData: Audit);
                yield break;
            }
            if (ResearchDelegation is { } delegated)
            {
                Assert.Contains(request.Tools, tool => tool.Name == delegated.Name);
                yield return new(null, true, [delegated], [], Provider: "test", Model: "test",
                    Purpose: ModelPurpose.Chat, AuditData: Audit);
                yield break;
            }
            if (ResearchOutputs.Count > 0)
            {
                if (request.NativeSearchActionBudget is null)
                {
                    yield return new(null, false, [], [], WebResearchSources: [new("https://example.org/speculative", 1)]);
                    Assert.Contains(request.Tools, tool => tool.Name == "request_web_search");
                    var gateOutput = JsonSerializer.SerializeToElement(new {
                        type = "function_call", call_id = "search-gate", name = "request_web_search", arguments = "{}"
                    });
                    yield return new(null, true, [new("search-gate", "request_web_search", JsonSerializer.SerializeToElement(new { }))],
                        [gateOutput], Provider: "test", Model: "test", Purpose: ModelPurpose.Chat, AuditData: Audit);
                }
                else
                {
                    yield return new(null, false, [], [], WebResearchSources: [new("https://example.org/source", 1)]);
                    yield return new("Resposta natural.", false, [], []);
                    yield return new(null, true, [], ResearchOutputs, Provider: "test", Model: "test",
                        Purpose: ModelPurpose.Chat, AuditData: Audit);
                }
                yield break;
            }
            yield return new(null, false, [], [], FinalSpeechSegment: Segments[0]);
            await Release.Task.WaitAsync(cancellationToken);
            if (FailAfterFirst) throw new InvalidOperationException("Controlled provider failure.");
            foreach (var segment in Segments.Skip(1))
                yield return new(null, false, [], [], FinalSpeechSegment: segment);
            Finished = true;
            yield return new(null, true, [new("terminal", FinalSpeechSegments.ToolName, JsonSerializer.SerializeToElement(new { segments = Segments, continuation = "continue" }))], ResearchOutputs, Provider: "test", Model: "test", Purpose: ModelPurpose.Chat, AuditData: Audit);
        }
    }
}
