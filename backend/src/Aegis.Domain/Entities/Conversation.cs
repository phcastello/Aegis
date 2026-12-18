// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Domain.Entities;

public sealed class Conversation : AuditableEntity
{
    public const int MaxManualTitleLength = 80;
    public const int MaxGeneratedTitleLength = 50;
    public const string DefaultTitle = "Nova conversa";
    public const string DefaultTitleSource = "default";
    public const string GeneratedTitleSource = "generated";
    public const string ManualTitleSource = "manual";

    private readonly List<ChatMessage> _messages = [];

    private Conversation()
    {
    }

    public Conversation(string? title = null)
    {
        InitializeAudit();
        Title = NormalizeTitle(title);
        TitleSource = DefaultTitleSource;
    }

    public long LastProactiveSequence { get; private set; }
    public long ReadProactiveSequence { get; private set; }
    public bool HasUnreadProactive => LastProactiveSequence > ReadProactiveSequence;
    public void MarkProactiveRead(long sequence) => ReadProactiveSequence = Math.Max(ReadProactiveSequence, Math.Min(sequence, LastProactiveSequence));
    public ChatMessage AddProactiveMessage(string content, DateTimeOffset now) {
        var message = AddMessage("assistant", content, now);
        message.MarkProactive(++LastProactiveSequence); return message;
    }

    public string? Title { get; private set; }

    public string? TitleSource { get; private set; }

    public DateTimeOffset? TitleGeneratedAt { get; private set; }

    public string? TitleGenerationRawResponse { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public bool IsPrimary { get; private set; }

    public void MarkPrimary()
    {
        IsPrimary = true;
        if (TitleSource != ManualTitleSource) Rename("Aegis");
    }

    public ICollection<ChatMessage> Messages => _messages;

    public bool CanGenerateAutomaticTitle =>
        DeletedAt is null &&
        TitleGeneratedAt is null &&
        !string.Equals(TitleSource, ManualTitleSource, StringComparison.OrdinalIgnoreCase);

    public void Rename(string title)
    {
        var normalizedTitle = NormalizeTitle(title);
        if (normalizedTitle is null)
        {
            throw new ArgumentException("Title cannot be empty.", nameof(title));
        }

        if (normalizedTitle.Length > MaxManualTitleLength)
        {
            throw new ArgumentException(
                $"Title cannot be longer than {MaxManualTitleLength} characters.",
                nameof(title));
        }

        Title = normalizedTitle;
        TitleSource = ManualTitleSource;
        Touch();
    }

    public void RecordTitleGenerationRawResponse(string? rawResponse, DateTimeOffset? now = null)
    {
        if (!CanGenerateAutomaticTitle)
        {
            return;
        }

        TitleGenerationRawResponse = rawResponse;
        Touch(now);
    }

    public void SetGeneratedTitle(string title, string? rawResponse = null, DateTimeOffset? now = null)
    {
        if (!CanGenerateAutomaticTitle)
        {
            return;
        }

        var normalizedTitle = NormalizeTitle(title);
        if (normalizedTitle is null)
        {
            return;
        }

        var timestamp = now ?? DateTimeOffset.UtcNow;
        Title = normalizedTitle.Length <= MaxGeneratedTitleLength
            ? normalizedTitle
            : normalizedTitle[..MaxGeneratedTitleLength].TrimEnd();
        TitleSource = GeneratedTitleSource;
        TitleGeneratedAt = timestamp;
        TitleGenerationRawResponse = rawResponse;
        Touch(timestamp);
    }

    public void Delete(DateTimeOffset? now = null)
    {
        if (DeletedAt is not null)
        {
            return;
        }

        DeletedAt = now ?? DateTimeOffset.UtcNow;
        Touch(DeletedAt);
    }

    public ChatMessage AddMessage(string role, string content, DateTimeOffset? now = null)
    {
        var message = new ChatMessage(Id, role, content, now);
        AddMessage(message, now);
        return message;
    }

    public void AddMessage(ChatMessage message, DateTimeOffset? now = null)
    {
        if (DeletedAt is not null)
            throw new InvalidOperationException("Cannot add messages to a deleted conversation.");
        if (message.ConversationId != Id)
            throw new ArgumentException("Message belongs to a different conversation.", nameof(message));
        _messages.Add(message);
        Touch(now);
    }

    private static string? NormalizeTitle(string? title)
    {
        return string.IsNullOrWhiteSpace(title)
            ? null
            : title.Trim();
    }

}
