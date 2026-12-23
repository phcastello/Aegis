// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Models;

public sealed record ChatModelOption(string Id, string Label);

/// <summary>The owner's saved chat choice. Null model or effort means the configured defaults apply.</summary>
public sealed record ChatModelChoice(string? Model, string? ReasoningEffort, Guid Revision);

public interface IChatModelSettings
{
    Task<ChatModelChoice> ReadAsync(CancellationToken ct);
    /// <summary>The choice to send: the saved one, or the configured chat defaults. Never null.</summary>
    Task<ChatModelChoice> ReadEffectiveAsync(CancellationToken ct);
    Task<ChatModelChoice?> UpdateAsync(string model, string reasoningEffort, Guid expectedRevision, CancellationToken ct);
}

public static class ChatModelCatalog
{
    public static readonly ChatModelOption[] Models =
    [
        new("claude-opus-5-6", "Opus 5.6"),
        new("claude-sonnet-5-6", "Sonnet 5.6"),
        new("claude-fable-5-2", "Fable 5.2"),
        new("claude-haiku-5-5", "Haiku 5.5")
    ];

    public static readonly ChatModelOption[] Efforts =
    [
        new("low", "Baixo"),
        new("medium", "Médio"),
        new("high", "Alto"),
        new("xhigh", "Muito alto"),
        new("max", "Máximo")
    ];

    public static bool IsValid(string? model, string? effort) =>
        Models.Any(option => option.Id == model) && Efforts.Any(option => option.Id == effort);
}
