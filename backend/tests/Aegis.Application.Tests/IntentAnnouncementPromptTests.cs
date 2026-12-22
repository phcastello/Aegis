// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Chat;
using Aegis.Application.Prompts;
using Aegis.Application.Runtime;
using Aegis.Application.Voice;
using Xunit;

namespace Aegis.Application.Tests;

/// <summary>The intent-announcement rule in the shared identity prompt and the voice reply guidance.</summary>
public sealed class IntentAnnouncementPromptTests
{
    [Theory]
    [InlineData("Pesquise o preço do dólar hoje.")]
    [InlineData("Qual foi o placar do jogo de ontem?")]
    [InlineData("Compare três notebooks e me diga qual compensa.")]
    [InlineData("Quanto é 2 mais 2?")]
    public async Task IdentityLimitsTheIntentToOneSentenceOnlyWhenWorkTakesTime(string request)
    {
        var prompt = await new PromptBuilder(new Runtime()).BuildPromptAsync([], request);

        Assert.Contains("Antes de um trabalho que leva tempo", prompt.Prompt, StringComparison.Ordinal);
        Assert.Contains("diga uma vez, em uma frase curta", prompt.Prompt, StringComparison.Ordinal);
        Assert.Contains("Em pedidos simples, responda direto", prompt.Prompt, StringComparison.Ordinal);
        Assert.Contains("Não repita o anúncio entre as ferramentas", prompt.Prompt, StringComparison.Ordinal);
        Assert.Contains("em voz, essa frase vai dentro de <fala>", prompt.Prompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Pesquise o preço do dólar hoje.")]
    [InlineData("Qual foi o placar do jogo de ontem?")]
    [InlineData("Quanto é 2 mais 2?")]
    public async Task VoiceReplyGuidanceAllowsOneIntentSentenceInsideFala(string request)
    {
        var prompt = await new PromptBuilder(new Runtime()).BuildPromptAsync([], request);
        var voice = new Aegis.Application.Chat.SendMessageRequest
        {
            Origin = HandsFreeReply.Origin, VoiceSegments = true, VoiceSessionId = Guid.NewGuid(), Content = request
        };
        var result = HandsFreeReply.AddOperationalContext(prompt, voice, directReply: true);

        Assert.Contains("também para a única frase de intenção antes de um trabalho demorado", result.RuntimeContext, StringComparison.Ordinal);
        Assert.DoesNotContain("somente para a resposta final", result.RuntimeContext, StringComparison.Ordinal);
    }

    private sealed class Runtime : IRuntimeContextProvider
    {
        public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default) => Task.FromResult("Horário atual");
    }
}
