// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Memory;
using Aegis.Application.Models;
using Aegis.Application.Observability;

namespace Aegis.Application.Chat;

public sealed record ChatStreamEvent(
    string Type,
    Guid? TurnId = null,
    Guid? ConversationId = null,
    string? Content = null,
    Guid? MessageId = null,
    Guid? AssistantMessageId = null,
    string? ConversationTitle = null,
    string? TitleSource = null,
    string? Category = null,
    string? State = null,
    string? Message = null,
    MemoryActivitySnapshot? MemoryActivity = null,
    string? VoiceContinuation = null,
    Guid? SegmentId = null,
    int? Sequence = null,
    WebResearchEvidence? WebResearch = null,
    IReadOnlyList<WebResearchSourceCount>? Sources = null,
    Guid? ResearchJobId = null,
    IReadOnlyList<ChatAttachmentResponse>? Attachments = null,
    TurnLatencySnapshot? Latency = null,
    Guid? UserMessageId = null)
{
    public static ChatStreamEvent Ignored(Guid turnId) => new("ignored", turnId);

    // The only acceptance signal: the user message is saved before the model is called.
    public static ChatStreamEvent Conversation(Guid turnId, Guid conversationId, Guid userMessageId) =>
        new("conversation", turnId, ConversationId: conversationId, UserMessageId: userMessageId);

    public static ChatStreamEvent Token(Guid turnId, string content) =>
        new("token", turnId, Content: content);

    public static ChatStreamEvent FinalSegment(Guid turnId, Guid conversationId, Guid messageId, Guid segmentId, int sequence, string content) =>
        new("final_segment", turnId, conversationId, Content: content, AssistantMessageId: messageId, SegmentId: segmentId, Sequence: sequence);

    public static ChatStreamEvent Announcement(Guid turnId, Guid conversationId, Guid messageId, string content) =>
        new("announcement", turnId, conversationId, Content: content, AssistantMessageId: messageId);

    public static ChatStreamEvent ToolStatus(Guid turnId, string category, string state, string message) =>
        new("tool_status", turnId, Category: category, State: state, Message: message);

    public static ChatStreamEvent WebResearchSources(Guid turnId, Guid conversationId, IReadOnlyList<WebResearchSourceCount> sources) =>
        new("web_research_sources", turnId, conversationId, Sources: sources);

    public static ChatStreamEvent Done(
        Guid turnId,
        Guid conversationId,
        Guid messageId,
        string? conversationTitle,
        string? titleSource,
        MemoryActivitySnapshot? memoryActivity = null,
        string? voiceContinuation = null,
        WebResearchEvidence? webResearch = null,
        Guid? researchJobId = null,
        IReadOnlyList<ChatAttachmentResponse>? attachments = null) =>
        new(
            "done",
            turnId,
            conversationId,
            MessageId: messageId,
            AssistantMessageId: messageId,
            ConversationTitle: conversationTitle,
            TitleSource: titleSource,
            MemoryActivity: memoryActivity,
            VoiceContinuation: voiceContinuation,
            WebResearch: webResearch,
            ResearchJobId: researchJobId,
            Attachments: attachments);
}
