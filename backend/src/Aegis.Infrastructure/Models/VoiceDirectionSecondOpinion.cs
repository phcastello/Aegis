// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Voice;
using Aegis.Infrastructure.Titles;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Models;

// Same wiring as OpenAiTitleGenerator: the shared client keeps its provider fallback; the OpenAI route uses the title model.
public sealed class VoiceDirectionSecondOpinion(
    HttpClient httpClient,
    IOptions<TitleOptions> titleOptions,
    IOptions<OpenAIOptions> openAiOptions,
    AuxiliaryModelClient? auxiliary = null) : IVoiceDirectionSecondOpinion
{
    public async Task<bool?> AttendAsync(string instructions, string input, CancellationToken cancellationToken)
    {
        try
        {
            var prompt = new AuxiliaryPrompt(instructions, input, 16, titleOptions.Value.Model, titleOptions.Value.ReasoningEffort);
            var result = await (auxiliary ?? AuxiliaryModelClient.OpenAiOnly)
                .SendAsync(httpClient, openAiOptions.Value.ApiKey, prompt, cancellationToken);
            return Verdict(result.Text);
        }
        catch (Exception)
        {
            // Never log the input: a failed or cancelled opinion simply has no verdict.
            return null;
        }
    }

    internal static bool? Verdict(string? text)
    {
        var reply = text?.Trim() ?? string.Empty;
        if (reply.StartsWith("IGNORAR", StringComparison.OrdinalIgnoreCase)) return false;
        if (reply.StartsWith("ATENDER", StringComparison.OrdinalIgnoreCase)) return true;
        return null;
    }
}
