// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Chat;
using Aegis.Domain.Entities;

namespace Aegis.Application.Common;

public interface IAegisDbContext
{
    IQueryable<Conversation> Conversations { get; }

    IQueryable<ChatMessage> ChatMessages { get; }

    IQueryable<MessageFeedback> MessageFeedback { get; }

    IQueryable<LlmRequestAudit> LlmRequestAudits { get; }

    IQueryable<EmailAccountConnection> EmailAccountConnections { get; }

    IQueryable<PendingCalendarAction> PendingCalendarActions { get; }

    IQueryable<CalendarActionAudit> CalendarActionAudits { get; }

    IQueryable<PendingEmailAction> PendingEmailActions { get; }

    IQueryable<EmailActionAudit> EmailActionAudits { get; }

    Task<GmailSenderRule?> GetGmailSenderRuleAsync(string address, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GmailSenderRule>> GetGmailSenderRulesAsync(CancellationToken cancellationToken = default);

    void AddGmailSenderRule(GmailSenderRule rule);

    void RemoveGmailSenderRule(GmailSenderRule rule);

    // Sentinel notices already sent for a Gmail message, used to mute the sender after a spam mark.
    Task<IReadOnlyList<SentinelDecision>> GetNotifiedGmailDecisionsAsync(string gmailMessageId, CancellationToken cancellationToken = default);

    // Up to two decisions linked to a chat message; a Gmail digest links several.
    Task<IReadOnlyList<SentinelDecision>> GetSentinelDecisionsForMessageAsync(Guid chatMessageId, CancellationToken cancellationToken = default);

    IQueryable<ToolContextEntry> ToolContextEntries { get; }

    void AddConversation(Conversation conversation);

    void AddChatMessage(ChatMessage message);

    void AddChatAttachments(IReadOnlyList<ChatAttachment> attachments);

    Task<ILookup<Guid, ChatAttachmentResponse>> GetAttachmentIndexAsync(Guid conversationId, CancellationToken ct);

    Task<List<ChatAttachment>> GetMessageAttachmentsAsync(Guid messageId, CancellationToken ct);

    Task<ChatAttachment?> GetAttachmentAsync(Guid messageId, Guid attachmentId, CancellationToken ct);

    Task<List<ChatAttachment>> ResolveChatUploadsAsync(Guid messageId, IReadOnlyList<Guid> uploadIds, CancellationToken ct);

    Task SetAttachmentImageSizeAsync(Guid attachmentId, int width, int height, CancellationToken ct);

    Task<Stream> OpenAttachmentContentAsync(ChatAttachment attachment, CancellationToken ct);

    void AddMemoryExtractionJob(MemoryExtractionJob job);

    /// <summary>Makes the conversation's held extraction jobs claimable; saved with the caller's next SaveChanges.</summary>
    Task ReleaseHeldMemoryExtractionJobsAsync(Guid conversationId, DateTimeOffset now, CancellationToken cancellationToken = default);

    void AddMessageFeedback(MessageFeedback feedback);

    void AddLlmRequestAudit(LlmRequestAudit audit);

    void AddEmailAccountConnection(EmailAccountConnection connection);

    void AddPendingCalendarAction(PendingCalendarAction action);

    void AddCalendarActionAudit(CalendarActionAudit audit);

    void AddPendingEmailAction(PendingEmailAction action);

    void AddEmailActionAudit(EmailActionAudit audit);

    void AddToolContextEntry(ToolContextEntry entry);

    // The user message of the turn served by this context: what the turn saves after an edit replaced it stays hidden.
    Guid? TurnUserMessageId { get; set; }

    Task<ChatMessage?> GetChatMessageAsync(
        Guid messageId,
        CancellationToken cancellationToken = default);

    // For readers of memory evidence and audits, which must still see edited-away messages.
    Task<ChatMessage?> GetChatMessageIncludingSupersededAsync(
        Guid messageId,
        CancellationToken cancellationToken = default);

    // Opens the transaction of an accepted edit: hides the replaced message and its later non-proactive
    // messages, moves its files to the replacement, and cancels their pending jobs. Commit only after the
    // replacement is saved; a replaced message that was already edited away fails with ArgumentException.
    Task<IChatEditScope> BeginMessageEditAsync(
        ChatMessage replaced,
        Guid replacementId,
        int replacementFileCount,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<ChatMessage?> GetPreviousUserMessageAsync(
        Guid conversationId,
        DateTimeOffset before,
        CancellationToken cancellationToken = default);

    Task<MessageFeedback?> GetMessageFeedbackWithMessageAsync(
        Guid feedbackId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MessageFeedback>> GetRecentMessageFeedbackAsync(
        int limit,
        CancellationToken cancellationToken = default);

    Task<Conversation?> GetConversationWithMessagesAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChatMessage>> GetRecentMessagesAsync(
        Guid conversationId,
        int limit,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ConversationSummaryData>> GetRecentConversationSummariesAsync(
        int limit,
        ConversationCursor? cursor = null,
        CancellationToken cancellationToken = default);

    Task<PendingCalendarAction?> GetLatestOpenPendingCalendarActionAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<PendingEmailAction?> GetLatestOpenPendingEmailActionAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PendingCalendarAction>> GetUnresolvedPendingCalendarActionsAsync(
        Guid conversationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PendingEmailAction>> GetUnresolvedPendingEmailActionsAsync(
        Guid conversationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ToolContextEntry>> GetActiveToolContextEntriesAsync(
        Guid conversationId,
        string scope,
        string? entryType = null,
        string? key = null,
        CancellationToken cancellationToken = default);

    Task<bool> HasRecentToolContextEntriesAsync(
        Guid conversationId,
        string scope,
        DateTimeOffset since,
        CancellationToken cancellationToken = default);

    Task ReplaceActiveToolContextEntriesAsync(
        Guid conversationId,
        string scope,
        string entryType,
        string key,
        CancellationToken cancellationToken = default);

    async Task<bool> SetGeneratedTitleIfEligibleAsync(Guid id, string title, string? raw, CancellationToken ct) {
        var conversation = await GetConversationWithMessagesAsync(id, ct);
        if (conversation is null || !conversation.CanGenerateAutomaticTitle) return false;
        conversation.SetGeneratedTitle(title, raw); await SaveChangesAsync(ct); return true;
    }

    // Saves only this message's metadata, never other pending rows (e.g. an unsent reply of a cancelled turn).
    async Task SaveMessageMetadataAsync(ChatMessage message, CancellationToken ct) => await SaveChangesAsync(ct);

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IChatEditScope : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken = default);
}
