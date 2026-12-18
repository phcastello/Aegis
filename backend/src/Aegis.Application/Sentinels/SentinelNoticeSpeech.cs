// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;
using Aegis.Domain.Entities;

namespace Aegis.Application.Sentinels;

public static class SentinelNoticeSpeech
{
    public const string MetadataKind = "aegis.sentinel_push_preview.v1";

    internal static string? Read(ChatMessage message)
    {
        if (!message.IsProactive || message.MetadataJson is not { Length: <= 4096 } metadata)
            return null;
        try
        {
            using var json = JsonDocument.Parse(metadata);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String &&
                kind.GetString() == MetadataKind &&
                root.TryGetProperty("speechText", out var speech) && speech.ValueKind == JsonValueKind.String &&
                speech.GetString() is { Length: >= 3 and <= 400 } text)
                return text;
        }
        catch (JsonException)
        {
            // Older or unreadable metadata leaves the original speech behavior intact.
        }
        return null;
    }
}
