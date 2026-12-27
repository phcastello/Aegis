// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Infrastructure.Models;

public sealed class AiProviderOptions
{
    public const string OpenAI = "openai";
    public const string Anthropic = "anthropic";

    public string DefaultProvider { get; set; } = OpenAI;
    public string? FallbackProvider { get; set; }
}

public sealed class AnthropicOptions
{
    public string? ApiKey { get; set; }
    public string BaseUrl { get; set; } = "https://api.anthropic.com/";
    public string ChatModel { get; set; } = "claude-opus-5-6";
    public string UtilityModel { get; set; } = "claude-haiku-5-5";
    public string ChatReasoningEffort { get; set; } = "high";
    // Hands-free turns and their prewarm; "low" is the lowest effort Sonnet 5.6 accepts (no "none").
    public string VoiceModel { get; set; } = "claude-sonnet-5-6";
    public string VoiceReasoningEffort { get; set; } = "low";
    // Sentinels, notices, news, scheduled tasks and the own initiative. Compared with Sonnet 5.5 on 2026-12-26: same score (docs/provedores-ia.md).
    public string BackgroundModel { get; set; } = "claude-sonnet-5-6";
    public string BackgroundReasoningEffort { get; set; } = "low";
    public int MaxOutputTokens { get; set; } = 15000;
}
