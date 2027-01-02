// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Domain.Entities;

namespace Aegis.Application.Prompts;

public interface IPromptBuilder
{
    Task<PromptBuildResult> BuildPromptAsync(
        IReadOnlyList<ChatMessage> recentHistory,
        string currentUserMessage,
        string? pendingActionState = null,
        CancellationToken cancellationToken = default,
        string? automaticMemoryContext = null);
}
