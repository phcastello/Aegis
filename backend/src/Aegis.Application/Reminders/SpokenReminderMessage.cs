// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Domain.Entities;

namespace Aegis.Application.Reminders;

public static class SpokenReminderMessage
{
    public const string Prefix = "Lembrete: ";

    internal static string TextForSpeech(ChatMessage message)
    {
        if (!message.IsProactive || !message.Content.StartsWith(Prefix, StringComparison.Ordinal) ||
            message.MetadataJson is not { } metadata)
            return message.Content;

        try
        {
            using var json = JsonDocument.Parse(metadata);
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("spokenReminder", out var notice) &&
                notice.ValueKind == JsonValueKind.Object &&
                notice.TryGetProperty("reminderId", out var id) && id.ValueKind == JsonValueKind.String &&
                id.TryGetGuid(out var reminderId) && reminderId != Guid.Empty)
                return message.Content[Prefix.Length..];
        }
        catch (JsonException)
        {
            // Messages with unreadable metadata keep their original speech.
        }

        return message.Content;
    }
}
