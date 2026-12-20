// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Infrastructure.Models;

public sealed class OpenAIOptions
{
    public const string SectionName = "Aegis";
    public const string DefaultBaseUrl = "https://api.openai.com";
    public const string DefaultChatModel = "gpt-6.1-terra";

    public string? ApiKey { get; set; }

    public string BaseUrl { get; set; } = DefaultBaseUrl;

    public string ChatModel { get; set; } = DefaultChatModel;

    public string ChatReasoningEffort { get; set; } = "low";

    public bool StoreResponses { get; set; }

    public string ServiceTier { get; set; } = "auto";

    public int MaxOutputTokens { get; set; } = 15000;

}
