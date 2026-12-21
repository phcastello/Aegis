// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Models;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Persistence;

public sealed class OwnerChatModelStore(AegisDbContext db, IOptions<AnthropicOptions> anthropic) : IChatModelSettings
{
    public Task<ChatModelChoice> ReadAsync(CancellationToken ct) =>
        db.OwnerPreferences.Where(p => p.Id == OwnerPreferences.SingletonId)
            .Select(p => new ChatModelChoice(p.ChatModel, p.ChatReasoningEffort, p.Revision)).SingleAsync(ct);

    public async Task<ChatModelChoice> ReadEffectiveAsync(CancellationToken ct)
    {
        var choice = await ReadAsync(ct);
        return choice with
        {
            Model = choice.Model ?? anthropic.Value.ChatModel,
            ReasoningEffort = choice.ReasoningEffort ?? anthropic.Value.ChatReasoningEffort
        };
    }

    public async Task<ChatModelChoice?> UpdateAsync(string model, string reasoningEffort, Guid expectedRevision, CancellationToken ct)
    {
        var preferences = await db.OwnerPreferences.SingleAsync(p => p.Id == OwnerPreferences.SingletonId, ct);
        if (preferences.ChatModel == model && preferences.ChatReasoningEffort == reasoningEffort)
            return new(model, reasoningEffort, preferences.Revision);
        if (preferences.Revision != expectedRevision) return null;
        preferences.UpdateChat(model, reasoningEffort);
        try
        {
            await db.SaveChangesAsync(ct);
            return new(model, reasoningEffort, preferences.Revision);
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }
    }
}
