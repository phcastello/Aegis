// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Models;
using Aegis.Application.Prompts;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Aegis.Api.Controllers;

[ApiController]
[Route("api/nodes/settings/custom-instructions")]
[Authorize(Policy = "NodeManagement")]
[RequestSizeLimit(16384)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class OwnerInstructionsController(IOwnerInstructions settings, IChatModelSettings chatModels,
    IOptions<AnthropicOptions> anthropic) : ControllerBase
{
    public sealed record SaveResult(bool Applied, InstructionSettings Settings);
    public sealed record ChatModelRequest(string? Model, string? ReasoningEffort, Guid Revision);
    // Model and effort are the values a new text turn will use: the owner's choice, else the configured defaults.
    public sealed record ChatModelView(string Model, string ReasoningEffort, bool Saved, Guid Revision,
        IReadOnlyList<ChatModelOption> Models, IReadOnlyList<ChatModelOption> Efforts);
    public sealed record ChatModelSaveResult(bool Applied, ChatModelView Settings);

    [HttpGet]
    public Task<InstructionSettings> Get(CancellationToken ct) => settings.ReadAsync(ct);

    [HttpPut]
    public async Task<ActionResult<SaveResult>> Put(InstructionSettings request, CancellationToken ct)
    {
        if (request.Text is null || request.Text.Length > OwnerPreferences.MaximumInstructionsLength || request.Text.Contains('\0'))
            return BadRequest(new { error = "Informe instruções válidas de até 2.000 caracteres." });
        var updated = await settings.UpdateAsync(request.Text, request.Revision, ct);
        return Ok(new SaveResult(updated is not null, updated ?? await settings.ReadAsync(ct)));
    }

    [HttpGet("~/api/nodes/settings/chat-model")]
    public async Task<ChatModelView> GetChatModel(CancellationToken ct) => View(await chatModels.ReadAsync(ct));

    [HttpPut("~/api/nodes/settings/chat-model")]
    public async Task<ActionResult<ChatModelSaveResult>> PutChatModel(ChatModelRequest request, CancellationToken ct)
    {
        if (!ChatModelCatalog.IsValid(request.Model, request.ReasoningEffort))
            return BadRequest(new { error = "Escolha um modelo e um esforço da lista." });
        var updated = await chatModels.UpdateAsync(request.Model!, request.ReasoningEffort!, request.Revision, ct);
        return Ok(new ChatModelSaveResult(updated is not null, View(updated ?? await chatModels.ReadAsync(ct))));
    }

    private ChatModelView View(ChatModelChoice choice) => new(
        choice.Model ?? anthropic.Value.ChatModel, choice.ReasoningEffort ?? anthropic.Value.ChatReasoningEffort,
        choice.Model is not null, choice.Revision, ChatModelCatalog.Models, ChatModelCatalog.Efforts);
}
