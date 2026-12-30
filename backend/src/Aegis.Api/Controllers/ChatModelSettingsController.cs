// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Models;
using Aegis.Infrastructure.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Aegis.Api.Controllers;

// Same auth as ChatController (none beyond the VPN): the chat client sends plain requests, not node credentials.
[ApiController]
[Route("api/chat/model-settings")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(16384)]
public sealed class ChatModelSettingsController(IChatModelSettings chatModels, IOptions<AnthropicOptions> anthropic,
    ProviderCreditState credit) : ControllerBase
{
    public sealed record ChatModelRequest(string? Model, string? ReasoningEffort, Guid Revision);
    // Model and effort are the values a new text turn will use: the owner's choice, else the configured defaults.
    public sealed record ChatModelView(string Model, string ReasoningEffort, bool Saved, Guid Revision,
        IReadOnlyList<ChatModelOption> Models, IReadOnlyList<ChatModelOption> Efforts,
        ProviderCreditNotice? CreditNotice);
    public sealed record ChatModelSaveResult(bool Applied, ChatModelView Settings);

    [HttpGet]
    public async Task<ChatModelView> Get(CancellationToken ct) => View(await chatModels.ReadAsync(ct));

    [HttpPut]
    public async Task<ActionResult<ChatModelSaveResult>> Put(ChatModelRequest request, CancellationToken ct)
    {
        if (!ChatModelCatalog.IsValid(request.Model, request.ReasoningEffort))
            return BadRequest(new { error = "Escolha um modelo e um esforço da lista." });
        var updated = await chatModels.UpdateAsync(request.Model!, request.ReasoningEffort!, request.Revision, ct);
        return Ok(new ChatModelSaveResult(updated is not null, View(updated ?? await chatModels.ReadAsync(ct))));
    }

    private ChatModelView View(ChatModelChoice choice) => new(
        choice.Model ?? anthropic.Value.ChatModel, choice.ReasoningEffort ?? anthropic.Value.ChatReasoningEffort,
        choice.Model is not null, choice.Revision, ChatModelCatalog.Models, ChatModelCatalog.Efforts, credit.Notice);
}
