// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Chat;
using Aegis.Application.Models;
using Aegis.Application.Prompts;
using Aegis.Application.Tools;

namespace Aegis.Application.Voice;

/// <summary>Builds the request a plain direct voice turn sends first and asks the loop to write its cache.</summary>
public sealed class VoiceTurnWarmer(IPromptBuilder promptBuilder, IAegisToolLoop toolLoop, IResearchDelegationQueue? researchQueue = null)
{
    public async Task WarmAsync(CancellationToken cancellationToken)
    {
        var prompt = await promptBuilder.BuildPromptAsync([], ".", null, cancellationToken, null);
        var request = new ModelRequest(prompt.Prompt, ".", ModelPurpose.Chat, null, prompt.InputItems, prompt.AuditInputItems,
            ReplyStyleInstructions: prompt.ReplyStyleInstructions, Voice: true)
        { StableInputCount = prompt.StableInputCount };
        // Mirrors ChatService for a voice turn without attachments: same origin, segments, delegation flags and judge outcome.
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), ".", HandsFreeReply.Origin, Guid.NewGuid(),
            VoiceSegments: true, AllowResearchDelegation: researchQueue is not null, AllowPythonDelegation: researchQueue is not null)
        { DirectVoiceReply = true, VoiceDirection = Task.FromResult(VoiceDirectionOutcome.Directed) };
        await toolLoop.WarmVoiceAsync(request, context, cancellationToken);
    }
}
