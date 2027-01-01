// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Models;

internal sealed record AuxiliaryPrompt(string Instructions, string Input, int MaxTokens, string OpenAiModel,
    string OpenAiEffort, string? SchemaName = null, object? Schema = null, bool CacheInstructions = false,
    bool RequireCompletedStatus = false, bool Careful = false, string Purpose = "other");

internal sealed record AuxiliaryResult(string? Text, long InputTokens = 0, long OutputTokens = 0,
    long CachedTokens = 0, long CacheWriteTokens = 0, string? Model = null);

// Titles, memory extraction and notification previews are single, tool-free requests.
// Each caller keeps its OpenAI endpoint/key, deadline and validation of the final answer.
public sealed class AuxiliaryModelClient
{
    private readonly HttpClient? anthropic;
    private readonly AnthropicOptions? options;
    private readonly string primary = AiProviderOptions.OpenAI;
    private readonly string? fallback;
    private readonly ProviderCreditState? credit;
    private readonly IModelUsageLedger? ledger;

    // Keep direct construction of the legacy OpenAI adapters (e.g. for provider-specific tests).
    internal static AuxiliaryModelClient OpenAiOnly { get; } = new();
    private AuxiliaryModelClient() { }

    public AuxiliaryModelClient(HttpClient anthropic, IOptions<AiProviderOptions> providers,
        IOptions<AnthropicOptions> options, ProviderCreditState? credit = null, IModelUsageLedger? ledger = null)
    {
        this.anthropic = anthropic;
        this.options = options.Value;
        primary = providers.Value.DefaultProvider;
        fallback = providers.Value.FallbackProvider;
        this.credit = credit;
        this.ledger = ledger;
    }

    internal async Task<AuxiliaryResult> SendAsync(HttpClient openAi, string? openAiKey, AuxiliaryPrompt prompt,
        CancellationToken ct)
    {
        try
        {
            var result = await SendOnceAsync(primary);
            credit?.MainAnswered();
            return result;
        }
        catch (Exception error) when (!string.IsNullOrWhiteSpace(fallback) &&
            !string.Equals(primary, fallback, StringComparison.OrdinalIgnoreCase) && ProviderFailure.IsTransient(error, ct))
        {
            credit?.Switched(error);
            return await SendOnceAsync(fallback!);
        }

        async Task<AuxiliaryResult> SendOnceAsync(string provider)
        {
            ct.ThrowIfCancellationRequested();
            var useAnthropic = provider.Equals(AiProviderOptions.Anthropic, StringComparison.OrdinalIgnoreCase);
            if (!useAnthropic && !provider.Equals(AiProviderOptions.OpenAI, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unsupported auxiliary model provider.");
            var key = useAnthropic ? options?.ApiKey : openAiKey;
            if (string.IsNullOrWhiteSpace(key)) throw new MissingAuxiliaryKeyException();

            var call = new ModelUsageCall(ledger, prompt.Purpose, provider.ToLowerInvariant(), useAnthropic ? options!.UtilityModel : prompt.OpenAiModel);
            try
            {
                using var request = useAnthropic
                    ? CreateAnthropicRequest(prompt, key, options!.UtilityModel)
                    : CreateOpenAiRequest(prompt, key);
                using var response = await (useAnthropic ? anthropic! : openAi).SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                {
                    throw new ProviderHttpException((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
                }
                using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var root = body.RootElement;
                var text = useAnthropic ? ReadAnthropic(root) : ReadOpenAi(root, prompt.RequireCompletedStatus);
                if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
                {
                    call.Finish();
                    return new(text);
                }

                usage.TryGetProperty("input_tokens_details", out var details);
                var cached = useAnthropic ? Count(usage, "cache_read_input_tokens") : Count(details, "cached_tokens");
                var written = useAnthropic ? Count(usage, "cache_creation_input_tokens") : Count(details, "cache_write_tokens");
                // Aegis metrics include both cache reads and writes in total input.
                var input = Count(usage, "input_tokens") + (useAnthropic ? cached + written : 0);
                var responseModel = root.TryGetProperty("model", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
                call.Record(new(prompt.Purpose, provider.ToLowerInvariant(), responseModel ?? "",
                    useAnthropic ? Count(usage, "input_tokens") : Math.Max(0, Count(usage, "input_tokens") - cached - written), cached, written,
                    Count(usage, "output_tokens")));
                return new(text, input, Count(usage, "output_tokens"), cached, written,
                    root.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String ? model.GetString() : null);
            }
            finally
            {
                // A non-2xx answer, a stop, a timeout or a transport error: still one row, empty and failed.
                call.Abandon();
            }
        }
    }

    private static long Count(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var count) ? count : 0;

    // Messages answers 400 to array bounds other than minItems 0 or 1, and to an enum declared with a list of types.
    // Each caller checks its own limits on the answer.
    private static JsonNode ForAnthropic(object schema)
    {
        var root = JsonSerializer.SerializeToNode(schema)!;
        Strip(root);
        return root;

        static void Strip(JsonNode? node)
        {
            if (node is JsonArray items) { foreach (var item in items) Strip(item); return; }
            if (node is not JsonObject part) return;
            // Only the bound of a schema is a number; a property that happens to have this name is an object.
            if (part["maxItems"] is JsonValue) part.Remove("maxItems");
            if (part["minItems"] is JsonValue least && least.TryGetValue<int>(out var count) && count > 1) part.Remove("minItems");
            // The values already say which types are allowed.
            if (part["enum"] is JsonArray && part["type"] is JsonArray) part.Remove("type");
            foreach (var (_, child) in part) Strip(child);
        }
    }

    private static HttpRequestMessage CreateAnthropicRequest(AuxiliaryPrompt prompt, string key, string model)
    {
        var config = new Dictionary<string, object> { ["effort"] = prompt.Careful ? "medium" : "low" };
        if (prompt.Schema is not null)
            config["format"] = new { type = "json_schema", schema = ForAnthropic(prompt.Schema) };
        var payload = new Dictionary<string, object>
        {
            ["model"] = model,
            ["max_tokens"] = prompt.MaxTokens,
            ["system"] = prompt.CacheInstructions
                ? new[] { new { type = "text", text = prompt.Instructions, cache_control = new { type = "ephemeral" } } }
                : prompt.Instructions,
            ["messages"] = new[] { new { role = "user", content = prompt.Input } },
            ["output_config"] = config
        };
        // Keep small title/preview budgets available for output. Other models can require thinking.
        if (!prompt.Careful && model.StartsWith("claude-haiku-5-5", StringComparison.Ordinal))
            payload["thinking"] = new { type = "disabled" };
        return AnthropicMessagesClient.CreateRequest(JsonSerializer.Serialize(payload), key);
    }

    private static HttpRequestMessage CreateOpenAiRequest(AuxiliaryPrompt prompt, string key)
    {
        object developer = prompt.CacheInstructions
            ? new[] { new { type = "input_text", text = prompt.Instructions, prompt_cache_breakpoint = new { mode = "explicit" } } }
            : prompt.Instructions;
        var payload = new Dictionary<string, object>
        {
            ["model"] = prompt.OpenAiModel,
            ["reasoning"] = new { effort = prompt.Careful ? "medium" : prompt.OpenAiEffort },
            ["input"] = new object[] { new { role = "developer", content = developer }, new { role = "user", content = prompt.Input } },
            ["max_output_tokens"] = prompt.MaxTokens,
            ["store"] = false
        };
        if (prompt.CacheInstructions) payload["prompt_cache_options"] = new { mode = "implicit" };
        if (prompt.Schema is not null)
            payload["text"] = new { format = new { type = "json_schema", name = prompt.SchemaName, strict = true, schema = prompt.Schema } };
        var request = new HttpRequestMessage(HttpMethod.Post, "v1/responses") { Content = JsonContent.Create(payload) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    private static string? ReadOpenAi(JsonElement root, bool requireStatus)
    {
        if (root.TryGetProperty("status", out var status) ? status.GetString() != "completed" : requireStatus)
            return null;
        return OpenAIResponsesClient.ExtractOutputText(root);
    }

    private static string? ReadAnthropic(JsonElement root)
    {
        if (!root.TryGetProperty("stop_reason", out var reason) || reason.GetString() != "end_turn" ||
            !root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            return null;
        return string.Concat(content.EnumerateArray()
            .Where(block => block.TryGetProperty("type", out var type) && type.GetString() == "text")
            .Select(block => block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString() : throw new JsonException()));
    }
}

internal sealed class MissingAuxiliaryKeyException() : InvalidOperationException("Missing auxiliary model API key.");
