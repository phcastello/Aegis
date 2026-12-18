// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Application.Common;
using Aegis.Application.Email;
using Aegis.Application.Email.Tools;
using Aegis.Application.Feedback;
using Aegis.Application.Tools;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class GmailSenderRuleTests
{
    [Theory]
    [InlineData("Maria <Maria@Escola.ES>", "maria@escola.es")]
    [InlineData("  ana@exemplo.com ", "ana@exemplo.com")]
    [InlineData("<bob@x.org>", "bob@x.org")]
    [InlineData("sem-arroba", null)]
    [InlineData("a@b@c.com", null)]
    [InlineData("Dominio <@x.com>", null)]
    [InlineData(null, null)]
    public void ParseKeepsOnlyTheExactLowercaseAddress(string? from, string? expected) =>
        Assert.Equal(expected, GmailSenderAddress.Parse(from));

    [Fact]
    public async Task BlockIsStoredOnlyAfterTheOwnerConfirmsInALaterTurn()
    {
        using var db = CreateDb();
        var conversation = await CreateConversationAsync(db);
        var store = new GmailSenderRuleStore(db);

        var proposal = await new EmailBlockSenderTool(db).ExecuteAsync(
            Args(new { senderAddress = "Spam@Example.com" }), await NewTurnAsync(db, conversation, "Bloqueia"));
        Assert.True(proposal.Success);
        var pending = db.PendingEmailActions.Single();
        Assert.Equal(EmailActionTypes.BlockSender, pending.ActionType);
        Assert.Equal("spam@example.com", pending.SenderAddress);
        Assert.Null(await store.GetModeAsync("spam@example.com"));

        var confirmation = await ConfirmAsync(db, await NewTurnAsync(db, conversation, "Pode"));
        Assert.True(confirmation.Success);
        Assert.Equal(GmailSenderRuleModes.Block, await store.GetModeAsync("spam@example.com"));
    }

    [Fact]
    public async Task UnblockRemovesAMuteAfterConfirmation()
    {
        using var db = CreateDb();
        var conversation = await CreateConversationAsync(db);
        var store = new GmailSenderRuleStore(db);
        await store.MuteAsync("ana@exemplo.com");
        await db.SaveChangesAsync();

        var proposal = await new EmailUnblockSenderTool(db).ExecuteAsync(
            Args(new { senderAddress = "ana@exemplo.com" }), await NewTurnAsync(db, conversation, "Desbloqueia"));
        Assert.True(proposal.Success);
        Assert.NotNull(await store.GetModeAsync("ana@exemplo.com"));

        Assert.True((await ConfirmAsync(db, await NewTurnAsync(db, conversation, "Pode"))).Success);
        Assert.Null(await store.GetModeAsync("ana@exemplo.com"));
    }

    [Fact]
    public async Task MuteNeverWeakensAnExistingBlock()
    {
        using var db = CreateDb();
        var store = new GmailSenderRuleStore(db);
        await store.SetModeAsync("ana@exemplo.com", GmailSenderRuleModes.Block);
        await store.MuteAsync("ana@exemplo.com");
        await db.SaveChangesAsync();

        Assert.Equal(GmailSenderRuleModes.Block, await store.GetModeAsync("ana@exemplo.com"));
    }

    [Fact]
    public void SpamToolOffersToBlockTheSenderInTheDescription()
    {
        using var db = CreateDb();
        var tool = new EmailMarkSpamTool(db, new EmailToolContextService(db));
        // Fails if the offer is removed from the tool description.
        Assert.Contains("bloquear o remetente", tool.Description);
        Assert.Equal("email_mark_spam", tool.Name);
    }

    [Fact]
    public async Task SpamConfirmationMarksSpamOnceAndCancellationDoesNotCallGmail()
    {
        using var db = CreateDb();
        var conversation = await CreateConversationAsync(db);
        var service = new SpamRecordingEmailService();
        var confirmed = AddSpamProposal(db, conversation);
        Assert.True((await ConfirmWithServiceAsync(db, service, await NewTurnAsync(db, conversation, "Pode"))).Success);
        Assert.Equal(["m-1"], service.SpamIds);
        Assert.NotNull(confirmed.ExecutedAt);

        var cancelled = AddSpamProposal(db, conversation);
        Assert.True((await new EmailCancelPendingActionTool(db)
            .ExecuteAsync(Args(new { }), await NewTurnAsync(db, conversation, "Cancela"))).Success);
        Assert.NotNull(cancelled.CancelledAt);
        Assert.Equal(["m-1"], service.SpamIds);
    }

    [Fact]
    public async Task ThumbsDownOnSentinelNoticeMutesItsSender()
    {
        using var db = CreateDb();
        var conversation = await CreateConversationAsync(db);
        var notice = await AddNoticeAsync(db, conversation, "ana@exemplo.com");

        await new MessageFeedbackService(db, new GmailSenderRuleStore(db))
            .SubmitFeedbackAsync(notice.Id, new SubmitMessageFeedbackRequest("bad"));

        Assert.Equal(GmailSenderRuleModes.Mute, await new GmailSenderRuleStore(db).GetModeAsync("ana@exemplo.com"));
    }

    [Fact]
    public async Task ThumbsDownOnSentinelNoticeKeepsAnExistingBlock()
    {
        using var db = CreateDb();
        var conversation = await CreateConversationAsync(db);
        var notice = await AddNoticeAsync(db, conversation, "ana@exemplo.com");
        await new GmailSenderRuleStore(db).SetModeAsync("ana@exemplo.com", GmailSenderRuleModes.Block);
        await db.SaveChangesAsync();

        await new MessageFeedbackService(db, new GmailSenderRuleStore(db))
            .SubmitFeedbackAsync(notice.Id, new SubmitMessageFeedbackRequest("bad"));

        Assert.Equal(GmailSenderRuleModes.Block, await new GmailSenderRuleStore(db).GetModeAsync("ana@exemplo.com"));
    }

    [Fact]
    public async Task ThumbsDownOnOrdinaryReplyDoesNotMute()
    {
        using var db = CreateDb();
        var conversation = await CreateConversationAsync(db);
        var reply = new ChatMessage(conversation.Id, ChatRoles.Assistant, "Resposta comum");
        db.ChatMessages.Add(reply);
        await db.SaveChangesAsync();

        await new MessageFeedbackService(db, new GmailSenderRuleStore(db))
            .SubmitFeedbackAsync(reply.Id, new SubmitMessageFeedbackRequest("bad"));

        Assert.Empty(await new GmailSenderRuleStore(db).ListAsync());
    }

    [Fact]
    public async Task MutingTheSameAddressTwiceInOneUnitOfWorkMakesOneRow()
    {
        using var db = CreateDb();
        var store = new GmailSenderRuleStore(db);
        await store.MuteAsync("ana@exemplo.com");
        await store.MuteAsync("ana@exemplo.com");
        await db.SaveChangesAsync();

        Assert.Single(await store.ListAsync());
    }

    [Fact]
    public async Task ThumbsDownOnGmailDigestDoesNotMuteAnySender()
    {
        using var db = CreateDb();
        var conversation = await CreateConversationAsync(db);
        var digest = await AddNoticeAsync(db, conversation, "ana@exemplo.com");
        db.SentinelDecisions.Add(new SentinelDecision
        {
            Id = Guid.NewGuid(), SentinelId = Guid.NewGuid(), SourceKind = "gmail", ObservationId = "acct:msg-2",
            ThreadKey = "acct:thread-2", ObservedAt = DateTimeOffset.UtcNow, DecidedAt = DateTimeOffset.UtcNow,
            Outcome = "notified", SenderAddress = "bob@exemplo.com", MessageId = digest.Id
        });
        await db.SaveChangesAsync();

        await new MessageFeedbackService(db, new GmailSenderRuleStore(db))
            .SubmitFeedbackAsync(digest.Id, new SubmitMessageFeedbackRequest("bad"));

        Assert.Empty(await new GmailSenderRuleStore(db).ListAsync());
    }

    private static AegisDbContext CreateDb() => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);

    private static async Task<Conversation> CreateConversationAsync(AegisDbContext db)
    {
        var conversation = new Conversation();
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        return conversation;
    }

    private static async Task<ToolExecutionContext> NewTurnAsync(AegisDbContext db, Conversation conversation, string content)
    {
        var message = new ChatMessage(conversation.Id, ChatRoles.User, content);
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync();
        return new ToolExecutionContext(conversation.Id, message.Id, content);
    }

    private static PendingEmailAction AddSpamProposal(AegisDbContext db, Conversation conversation)
    {
        var action = new PendingEmailAction(conversation.Id, EmailActionTypes.MarkSpam, "[\"m-1\"]",
            "marcar como spam", DateTimeOffset.UtcNow.AddMinutes(10));
        db.PendingEmailActions.Add(action);
        db.SaveChanges();
        return action;
    }

    private static Task<AegisToolResult> ConfirmWithServiceAsync(AegisDbContext db, IEmailService service, ToolExecutionContext context) =>
        new EmailConfirmPendingActionTool(db, service, new EmailToolContextService(db), new GmailSenderRuleStore(db))
            .ExecuteAsync(Args(new { }), context);

    // The email service is not used by sender rule confirmations.
    private static Task<AegisToolResult> ConfirmAsync(AegisDbContext db, ToolExecutionContext context) =>
        new EmailConfirmPendingActionTool(db, null!, new EmailToolContextService(db), new GmailSenderRuleStore(db))
            .ExecuteAsync(Args(new { }), context);

    private static async Task<ChatMessage> AddNoticeAsync(AegisDbContext db, Conversation conversation, string sender)
    {
        var notice = new ChatMessage(conversation.Id, ChatRoles.Assistant, "Aviso do Gmail");
        db.ChatMessages.Add(notice);
        await db.SaveChangesAsync();
        db.SentinelDecisions.Add(new SentinelDecision
        {
            Id = Guid.NewGuid(), SentinelId = Guid.NewGuid(), SourceKind = "gmail", ObservationId = "acct:msg-1",
            ThreadKey = "acct:thread-1", ObservedAt = DateTimeOffset.UtcNow, DecidedAt = DateTimeOffset.UtcNow,
            Outcome = "notified", SenderAddress = sender, MessageId = notice.Id
        });
        await db.SaveChangesAsync();
        return notice;
    }
}
