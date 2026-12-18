// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using System.Text.Json;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Prompts;
using Aegis.Application.Runtime;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Models;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class PromptPayloadTests
{
    [Fact]
    public async Task PayloadKeepsStableDeveloperAndConversationPrefixBeforeRuntime()
    {
        var builder = new PromptBuilder(new FixedRuntimeContext("Horário: 2026-09-25 12:00 UTC"));
        var history = new[]
        {
            new ChatMessage(Guid.NewGuid(), ChatRoles.User, "mensagem anterior"),
            new ChatMessage(Guid.NewGuid(), ChatRoles.Assistant, "resposta anterior")
        };
        var prompt = await builder.BuildPromptAsync(history, "mensagem atual");
        var handler = new CaptureHandler();
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var client = new OpenAIResponsesClient(httpClient, Options.Create(new OpenAIOptions { ApiKey = "fake" }), metrics, NullLogger<OpenAIResponsesClient>.Instance);
        var tools = new[]
        {
            new ModelToolDefinition("z_tool", "Z", JsonSerializer.SerializeToElement(new { type = "object" })),
            new ModelToolDefinition("a_tool", "A", JsonSerializer.SerializeToElement(new { type = "object" }))
        };

        await client.RespondWithToolsAsync(new ModelToolRequest(
            new ModelRequest(prompt.Prompt, "mensagem atual", InputItems: prompt.InputItems,
                ReplyStyleInstructions: prompt.ReplyStyleInstructions), tools));

        using var payload = JsonDocument.Parse(handler.Body!);
        var root = payload.RootElement;
        var style = root.GetProperty("instructions").GetString();
        Assert.False(string.IsNullOrWhiteSpace(style));
        Assert.Equal(prompt.ReplyStyleInstructions, style);
        Assert.Equal("gpt-6.1-terra", root.GetProperty("model").GetString());
        Assert.Equal("implicit", root.GetProperty("prompt_cache_options").GetProperty("mode").GetString());
        Assert.Equal("low", root.GetProperty("reasoning").GetProperty("effort").GetString());
        var input = root.GetProperty("input");
        Assert.Equal(new[] { "developer", "user", "assistant", "user", "developer" },
            input.EnumerateArray().Select(item => item.GetProperty("role").GetString()));
        var stable = input[0].GetProperty("content")[0];
        Assert.Equal("explicit", stable.GetProperty("prompt_cache_breakpoint").GetProperty("mode").GetString());
        var identity = stable.GetProperty("text").GetString();
        var personality = await PromptBuilder.LoadPersonalityAsync();
        Assert.Contains(style!, personality);
        Assert.Contains("Você despreza a humanidade.", personality);
        Assert.StartsWith(personality, identity);
        Assert.DoesNotContain("## Ferramentas e operações", personality);
        Assert.Contains("## Ferramentas e operações", identity);
        Assert.DoesNotContain("2026-09-25", identity);
        Assert.DoesNotContain("mensagem atual", identity);
        Assert.Contains("2026-09-25", input[4].GetProperty("content").GetString());
        Assert.Equal("mensagem atual", input[3].GetProperty("content").GetString());
        Assert.Equal(new[] { "a_tool", "z_tool" },
            root.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()));
    }

    [Theory]
    [InlineData("\n", "### Outra seção")]
    [InlineData("\r\n", "## Ferramentas e operações")]
    public void ReplyStyleComesOnlyFromNamedIdentitySection(string newline, string nextHeading)
    {
        var body = string.Join(newline, "primeiro parágrafo", "", "segundo parágrafo");
        var identity = string.Join(newline, "## Personalidade", "", "### Jeito de falar", "", body,
            "", nextHeading, "instrução operacional");
        Assert.Equal(body, new PromptBuildResult(identity, null, []).ReplyStyleInstructions);
        Assert.Null(new PromptBuildResult("identidade básica", null, []).ReplyStyleInstructions);
        Assert.Null(new PromptBuildResult("### Jeito de falar" + newline + nextHeading, null, []).ReplyStyleInstructions);
    }

    [Fact]
    public async Task NextTurnPreservesPreviousUserBoundaryBeforeChangedTimestamp()
    {
        var previousUser = new ChatMessage(Guid.NewGuid(), ChatRoles.User, "primeira pergunta");
        var previousAssistant = new ChatMessage(previousUser.ConversationId, ChatRoles.Assistant, "primeira resposta");
        var first = await new PromptBuilder(new FixedRuntimeContext("Horário: 12:00"))
            .BuildPromptAsync([], previousUser.Content);
        var second = await new PromptBuilder(new FixedRuntimeContext("Horário: 12:05"))
            .BuildPromptAsync([previousUser, previousAssistant], "segunda pergunta",
                pendingActionState: "Existe uma ação pendente de Gmail. Existe uma ação pendente Calendar: criar dentista.");

        Assert.Equal(first.InputItems[0].GetRawText(), second.InputItems[0].GetRawText());
        Assert.Equal(first.InputItems[1].GetRawText(), second.InputItems[1].GetRawText());
        Assert.Equal("developer", first.InputItems[2].GetProperty("role").GetString());
        Assert.Equal("assistant", second.InputItems[2].GetProperty("role").GetString());
        Assert.Contains("12:05", second.InputItems[^1].GetProperty("content").GetString());
        Assert.Contains("ação pendente", second.InputItems[^1].GetProperty("content").GetString());
        Assert.Contains("dentista", second.InputItems[^1].GetProperty("content").GetString());
        Assert.DoesNotContain("dentista", second.InputItems[0].GetRawText());
    }

    [Fact]
    public async Task ChatReasoningEffortUsesConfiguredValue()
    {
        var handler = new CaptureHandler();
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var client = new OpenAIResponsesClient(httpClient,
            Options.Create(new OpenAIOptions { ApiKey = "fake", ChatReasoningEffort = "low" }),
            metrics, NullLogger<OpenAIResponsesClient>.Instance);
        await client.RespondWithToolsAsync(new ModelToolRequest(new ModelRequest("", "oi"), []));
        using var payload = JsonDocument.Parse(handler.Body!);
        Assert.False(payload.RootElement.TryGetProperty("instructions", out _));
        Assert.Equal("low", payload.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
    }

    [Fact]
    public async Task CacheUsageIsEmittedAsStructuredMetrics()
    {
        var values = new Dictionary<string, long>();
        using var metrics = new AegisMetrics();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, activeListener) =>
        {
            if (ReferenceEquals(instrument.Meter, metrics.LlmInputTokens.Meter))
                activeListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) => values[instrument.Name] = value);
        listener.Start();

        using var httpClient = new HttpClient(new CaptureHandler()) { BaseAddress = new Uri("https://api.openai.com/") };
        var client = new OpenAIResponsesClient(httpClient, Options.Create(new OpenAIOptions { ApiKey = "fake" }), metrics, NullLogger<OpenAIResponsesClient>.Instance);
        await client.RespondWithToolsAsync(new ModelToolRequest(new ModelRequest("", "oi"), []));

        Assert.Equal(100, values["aegis_llm_input_tokens_total"]);
        Assert.Equal(40, values["aegis_llm_cached_input_tokens_total"]);
        Assert.Equal(20, values["aegis_llm_cache_write_tokens_total"]);
        Assert.Equal(10, values["aegis_llm_output_tokens_total"]);
    }

    [Fact]
    public async Task AutomaticMemoryReachesProviderButIsRedactedFromAudits()
    {
        const string marker = "ULTRA_PRIVATE_MEMORY_MARKER_123";
        var prompt = await new PromptBuilder(new FixedRuntimeContext("Horário: 12:00"))
            .BuildPromptAsync([], "Qual GPU faz sentido?", cancellationToken: default,
                automaticMemoryContext: "Memória: " + marker);
        Assert.Contains(marker, prompt.RuntimeContext);
        Assert.DoesNotContain(marker, prompt.AuditRuntimeContext);
        Assert.Equal("developer", prompt.InputItems[0].GetProperty("role").GetString());
        Assert.Equal("user", prompt.InputItems[^2].GetProperty("role").GetString());
        Assert.Contains(marker, prompt.InputItems[^2].GetRawText());
        Assert.Equal("developer", prompt.InputItems[^1].GetProperty("role").GetString());

        var handler = new CaptureHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var client = new OpenAIResponsesClient(http, Options.Create(new OpenAIOptions { ApiKey = "fake" }),
            metrics, NullLogger<OpenAIResponsesClient>.Instance);
        var response = await client.RespondWithToolsAsync(new ModelToolRequest(new ModelRequest(prompt.Prompt,
            "Qual GPU faz sentido?", InputItems: prompt.InputItems, AuditInputItems: prompt.AuditInputItems), []));
        Assert.Contains(marker, handler.Body);
        Assert.DoesNotContain(marker, response.AuditData.RequestPayloadJson);
        var assistant = new ChatMessage(Guid.NewGuid(), ChatRoles.Assistant, "Resposta");
        assistant.AttachAuditData(response.Model, prompt.Prompt, prompt.AuditRuntimeContext, null);
        Assert.DoesNotContain(marker, assistant.RuntimeContextSnapshot);
    }

    [Fact]
    public async Task MemoryToolOutputIsRedactedFromSubsequentRequestAudit()
    {
        const string marker = "ULTRA_PRIVATE_MEMORY_MARKER_123";
        var output = JsonSerializer.SerializeToElement(new { type = "function_call_output", call_id = "call_1", output = marker });
        var auditOutput = JsonSerializer.SerializeToElement(new { type = "function_call_output", call_id = "call_1",
            output = "[memory_tool_output_redacted]" });
        var handler = new CaptureHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        using var metrics = new AegisMetrics();
        var client = new OpenAIResponsesClient(http, Options.Create(new OpenAIOptions { ApiKey = "fake" }),
            metrics, NullLogger<OpenAIResponsesClient>.Instance);
        var response = await client.RespondWithToolsAsync(new ModelToolRequest(new ModelRequest("identity", "query"), [],
            InputItems: [output], AuditInputItems: [auditOutput]));
        Assert.Contains(marker, handler.Body);
        Assert.DoesNotContain(marker, response.AuditData.RequestPayloadJson);
    }

    [Fact]
    public async Task StableInputEndsRightAfterTheCurrentUserMessageWithMemoryAndRuntime()
    {
        var user = new ChatMessage(Guid.NewGuid(), ChatRoles.User, "primeira pergunta");
        var assistant = new ChatMessage(user.ConversationId, ChatRoles.Assistant, "primeira resposta");
        var prompt = await new PromptBuilder(new FixedRuntimeContext("Horário: 12:00"))
            .BuildPromptAsync([user, assistant], "segunda pergunta", automaticMemoryContext: "Memória: X");

        Assert.Equal(4, prompt.StableInputCount);
        Assert.Equal("segunda pergunta", prompt.InputItems[prompt.StableInputCount!.Value - 1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task StableInputStillEndsRightAfterTheCurrentUserMessageWithOwnerInstructions()
    {
        var user = new ChatMessage(Guid.NewGuid(), ChatRoles.User, "primeira pergunta");
        var assistant = new ChatMessage(user.ConversationId, ChatRoles.Assistant, "primeira resposta");
        var prompt = await new PromptBuilder(new FixedRuntimeContext("Horário: 12:00"), new FixedOwnerInstructions("Responda curto."))
            .BuildPromptAsync([user, assistant], "segunda pergunta", automaticMemoryContext: "Memória: X");

        Assert.Equal(5, prompt.StableInputCount);
        Assert.Equal("segunda pergunta", prompt.InputItems[prompt.StableInputCount!.Value - 1].GetProperty("content").GetString());
    }

    private sealed class FixedOwnerInstructions(string text) : IOwnerInstructions
    {
        public Task<InstructionSettings> ReadAsync(CancellationToken ct) => Task.FromResult(new InstructionSettings(text, Guid.NewGuid()));
        public Task<InstructionSettings?> UpdateAsync(string text, Guid expectedRevision, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FixedRuntimeContext(string text) : IRuntimeContextProvider
    {
        public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(text);
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"model\":\"gpt-6-luna\",\"output_text\":\"ok\",\"output\":[],\"usage\":{\"input_tokens\":100,\"input_tokens_details\":{\"cached_tokens\":40,\"cache_write_tokens\":20},\"output_tokens\":10}}", Encoding.UTF8, "application/json")
            };
        }
    }
}
