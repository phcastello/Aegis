// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Prompts;
using System.Text.Json.Serialization;

namespace Aegis.Infrastructure.Chat;

public sealed record CreateResearchJobRequest(Guid JobId, Guid? ConversationId, string? Content);

public sealed record ResearchJobSnapshot(
    Guid Id, Guid ConversationId, Guid UserMessageId, string State, string? Phase,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, Guid? ResultMessageId,
    string? ErrorCode, IReadOnlyList<WebResearchSourceCount> Sources,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null);

internal sealed record ResearchJobInput(
    Guid JobId, Guid ConversationId, Guid UserMessageId, string Content, DateTimeOffset DeadlineAt,
    bool IsHandsFree, bool IsPython = false, bool IsVideo = false, InstructionSettings? Instructions = null);

internal sealed record ResearchJobResult(
    string Content, string Model, string? MetadataJson, LlmRequestAuditData Audit);

public sealed record ResearchVoiceResult(Guid ConversationId, string? Text);
