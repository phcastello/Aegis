// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Domain;

namespace Aegis.Domain.Entities;

public sealed class ChatMessage : AuditableEntity
{
    private ChatMessage()
    {
    }

    public ChatMessage(Guid conversationId, string role, string content, DateTimeOffset? now = null)
    {
        if (!ChatRoles.IsKnown(role))
        {
            throw new ArgumentException($"Unsupported chat role '{role}'.", nameof(role));
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException("Message content cannot be empty.", nameof(content));
        }

        InitializeAudit(now);
        ConversationId = conversationId;
        Role = role;
        Content = content.Trim();
    }

    public Guid ConversationId { get; private set; }

    public string Role { get; private set; } = string.Empty;

    public string Content { get; private set; } = string.Empty;

    public bool IsProactive { get; private set; }
    public long? ProactiveSequence { get; private set; }
    public void MarkProactive(long sequence) { if (Role != "assistant" || sequence <= 0) throw new InvalidOperationException(); IsProactive = true; ProactiveSequence = sequence; }

    public string? Model { get; private set; }

    public string? PromptSnapshot { get; private set; }

    public string? RuntimeContextSnapshot { get; private set; }

    public string? MetadataJson { get; private set; }

    // Set by an accepted edit: the message stays in storage but is hidden from every default read.
    public DateTimeOffset? SupersededAt { get; private set; }
    public void Supersede(DateTimeOffset now)
    {
        SupersededAt ??= now;
        Touch(now);
    }

    public Conversation? Conversation { get; private set; }

    public void UpdateContent(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException("Message content cannot be empty.", nameof(content));
        }

        Content = content.Trim();
        Touch();
    }

    public void AttachAuditData(
        string? model,
        string? promptSnapshot,
        string? runtimeContextSnapshot,
        string? metadataJson)
    {
        Model = model;
        PromptSnapshot = promptSnapshot;
        RuntimeContextSnapshot = runtimeContextSnapshot;
        MetadataJson = metadataJson;
        Touch();
    }
}
