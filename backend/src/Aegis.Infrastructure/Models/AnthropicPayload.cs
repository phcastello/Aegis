// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Application.Chat;
using Aegis.Application.Models;
using Aegis.Application.Tools;
using Aegis.Application.Voice;

namespace Aegis.Infrastructure.Models;

/// <summary>Translates the existing turn contract into a stateless Messages request.</summary>
internal static class AnthropicPayload
{
    /// <summary>Model and effort for a request: its own choice, else the voice pair, else the background pair.
    /// Owner chat turns always set their choice explicitly, so the chat picker never reaches background work.</summary>
    internal static (string Model, string Effort) Target(ModelRequest request, AnthropicOptions options)
    {
        var model = request.Model ?? (request.Voice ? options.VoiceModel : options.BackgroundModel);
        var effort = request.ReasoningEffort ?? (request.Voice ? options.VoiceReasoningEffort : options.BackgroundReasoningEffort);
        if (!ChatModelCatalog.Efforts.Any(option => option.Id == effort))
            throw new InvalidOperationException("Claude reasoning effort is not supported.");
        return (model, effort);
    }

    internal static object Create(ModelToolRequest request, AnthropicOptions options, bool stream, bool audit = false)
    {
        var (model, effort) = Target(request.Request, options);
        var input = request.InputItems is { Count: > 0 } ? request.InputItems : request.Request.InputItems;
        // Native replay can contain signed thinking, private tool arguments and attachment bytes.
        // The loop's redactor only knows about projected calls, so never serialize replay in an audit.
        if (audit) return new { model, stream, inputItems = input?.Count ?? 1, tools = request.Tools.Count };
        if (!string.IsNullOrWhiteSpace(request.PreviousResponseId))
            throw new InvalidOperationException("Claude requires the complete turn history.");

        var instructions = new List<string>();
        var messages = new List<object>();
        var priorSearches = 0;
        var replay = new List<(string? Prefix, List<JsonElement> Blocks)>();
        List<object>? results = null;
        var promptItems = request.Request.InputItems?.Count ?? 0;
        var stable = request.Request.StableInputCount is { } count && count > 0 && count <= promptItems && SystemMessages(model) ? count : (int?)null;
        var turnContext = new List<string>();
        string? lastRole = null;

        void Instruct(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text) && !instructions.Contains(text)) instructions.Add(text);
        }

        void Add(string role, object content)
        {
            messages.Add(new { role, content });
            lastRole = role;
        }

        void Defer(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text)) turnContext.Add(text);
        }

        void FlushTurnContext()
        {
            if (turnContext.Count == 0) return;
            // The API accepts a system message only right after a user message; otherwise keep the text in the system prompt.
            if (lastRole == "user")
            {
                Add("system", string.Join("\n\n", turnContext));
                results = null;
            }
            else foreach (var text in turnContext) Instruct(text);
            turnContext.Clear();
        }

        void Result(string id, object content)
        {
            if (replay.Count == 0) throw new InvalidOperationException("Tool result without a Claude message.");
            if (results is null)
            {
                results = [];
                Add("user", results);
            }
            results.Add(new { type = "tool_result", tool_use_id = id, content });
        }

        Instruct(request.Request.Instructions);
        if (request.Request.ReplyStyleInstructions is { } style && !request.Request.Instructions.Contains(style, StringComparison.Ordinal))
            Instruct(style);

        if (input is not { Count: > 0 })
            Add("user", UserText(request.Request.Input));

        var position = -1;
        foreach (var item in input ?? [])
        {
            var i = ++position;
            if (i == promptItems) FlushTurnContext();
            var type = AnthropicMessage.String(item, "type");
            if (type == "anthropic_message")
            {
                var blocks = item.GetProperty("content").EnumerateArray().ToList();
                priorSearches += blocks.Count(block =>
                    AnthropicMessage.String(block, "type") == "server_tool_use" &&
                    AnthropicMessage.String(block, "name") == "web_search");
                Add("assistant", blocks);
                replay.Add((AnthropicMessage.String(item, "prefix"), blocks));
                results = null;
                continue;
            }
            // Flattened evidence and calls are for the application only. Replaying them
            // would duplicate text, searches and tool invocations from the native blocks.
            if (replay.Count > 0 && type is "function_call" or "web_search_call" or "message") continue;
            if (type == "function_call_output")
            {
                var output = item.GetProperty("output");
                Result(AnthropicMessage.Required(item, "call_id"),
                    output.ValueKind == JsonValueKind.String ? output.GetString()! : Content(output));
                continue;
            }

            var role = AnthropicMessage.Required(item, "role");
            var content = item.GetProperty("content");
            // A receipt belongs next to the request it describes, so it stays in the messages, not the system prompt.
            if (role == "developer" && content.ValueKind == JsonValueKind.String &&
                content.GetString() is { } receipt && receipt.StartsWith(ToolReceipts.Prefix, StringComparison.Ordinal))
            {
                results = null;
                Add("user", receipt);
                continue;
            }
            if (role is "developer" or "system")
            {
                // Per-turn context after the history keeps the cached prefix identical on the next turn.
                Action<string?> sink = stable is { } stableStart && i >= stableStart && i < promptItems ? Defer : Instruct;
                if (content.ValueKind == JsonValueKind.String) sink(content.GetString());
                else
                    foreach (var block in content.EnumerateArray())
                        sink(block.GetProperty("text").GetString());
                continue;
            }
            if (role is not ("user" or "assistant")) throw new InvalidOperationException("Unsupported message role.");
            results = null;
            var built = Content(content);
            // Marks the current user message as the boundary the next turn reads from cache.
            Add(role, stable - 1 == i ? CacheBoundary(built) : built);
        }
        FlushTurnContext();
        foreach (var output in request.ToolOutputs ?? []) Result(output.CallId, output.Output);
        // A round that follows a cut research (or any text-only assistant turn) must end on a user message.
        if (lastRole == "assistant") Add("user", "Continue.");

        var payload = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = messages,
            ["max_tokens"] = options.MaxOutputTokens,
            ["stream"] = stream,
            ["output_config"] = new { effort }
        };
        // The end-of-request entry only serves a later round or turn. A call that declares a single round never has one,
        // and its write costs 25% more than plain input. The system breakpoint below is independent of it.
        if (request.MaxIterations != 1) payload["cache_control"] = new { type = "ephemeral" };
        if (instructions.Count > 0)
        {
            // Keep the identity and tool catalogue cacheable independently of runtime data. They change only with a release,
            // so an owner turn keeps them one hour (he often waits 5 to 60 minutes between turns); the conversation after them
            // keeps 5 minutes (the API wants longer lifetimes first). Background calls are rarer than hourly: a 1 hour write would not pay.
            object control = request.Request.UsePurpose is "chat" or "voice"
                ? new { type = "ephemeral", ttl = "1h" } : new { type = "ephemeral" };
            var system = new List<object> { new { type = "text", text = instructions[0], cache_control = control } };
            if (instructions.Count > 1) system.Add(new { type = "text", text = string.Join("\n\n", instructions.Skip(1)) });
            payload["system"] = system;
        }

        if (effort is "low" or "medium" or "high")
        {
            if (model.StartsWith("claude-sonnet-5-5", StringComparison.Ordinal))
                payload["thinking"] = new { type = "between_tools" };
            else if (model.StartsWith("claude-haiku-5-5", StringComparison.Ordinal))
                payload["thinking"] = new { type = "disabled" };
        }

        var tools = request.Tools.OrderBy(tool => tool.Name, StringComparer.Ordinal)
            .Select(tool => ClientTool(tool, stream)).ToList();
        var nativeTools = request.NativeSearchActionBudget.HasValue &&
            !request.Tools.Any(tool => tool.Name == HandsFreeDirection.IgnoreToolName);
        // Without the server tools in the request, what they found goes as plain text: the API does not clearly accept their blocks alone.
        if (!nativeTools)
            foreach (var (_, blocks) in replay) PlainResearch(blocks);
        if (nativeTools && request.NativeSearchActionBudget is { } remaining)
        {
            // Direct searches from earlier requests in this turn count toward max_uses.
            // Aegis passes a remaining budget, whereas Claude expects the original ceiling.
            if (remaining > 0)
                tools.Add(new { type = "web_search_20260318", name = "web_search",
                    max_uses = remaining + priorSearches, allowed_callers = new[] { "direct" } });
            tools.Add(new { type = "web_fetch_20260318", name = "web_fetch",
                citations = new { enabled = true }, allowed_callers = new[] { "direct" },
                url_sources = new { client_tool_results = new { type = "none" } } });
        }
        if (tools.Count > 0)
        {
            payload["tools"] = tools;
            payload["tool_choice"] = new { type = "auto", disable_parallel_tool_use = true };
        }
        if (replay.Count > 0)
        {
            // Local tool rounds can change system guidance or available tools (voice
            // acceptance, search gate). Claude binds thinking to that prefix. Keep
            // only the unbroken suffix from this configuration, never restoring
            // older signatures if it changes back. pause_turn bypasses this adapter.
            var prefix = Prefix(payload.GetValueOrDefault("system"), payload.GetValueOrDefault("tools"));
            var changed = false;
            for (var i = replay.Count - 1; i >= 0; i--)
            {
                changed |= replay[i].Prefix != prefix;
                if (changed) replay[i].Blocks.RemoveAll(block =>
                    AnthropicMessage.String(block, "type") is "thinking" or "redacted_thinking");
            }
        }
        return payload;
    }

    private const int PlainExcerpt = 1500;

    /// <summary>Replaces searches, fetches and their results by one text block with the titles, addresses and excerpts, and drops citations.</summary>
    internal static void PlainResearch(List<JsonElement> blocks)
    {
        if (!blocks.Any(block => AnthropicMessage.String(block, "type") is "server_tool_use" or "web_search_tool_result" or "web_fetch_tool_result")) return;
        var found = new List<string>();
        var result = new List<JsonElement>();
        void Flush()
        {
            if (found.Count == 0) return;
            result.Add(JsonSerializer.SerializeToElement(new { type = "text", text = "Pesquisa já feita (contexto, não repita estas buscas):\n" + string.Join("\n", found) }));
            found.Clear();
        }
        foreach (var block in blocks)
        {
            switch (AnthropicMessage.String(block, "type"))
            {
                case "server_tool_use":
                    if (block.TryGetProperty("input", out var input))
                        found.Add("- Busca: " + (AnthropicMessage.String(input, "query") ?? AnthropicMessage.String(input, "url") ?? ""));
                    break;
                case "web_search_tool_result" when block.TryGetProperty("content", out var hits) && hits.ValueKind == JsonValueKind.Array:
                    foreach (var hit in hits.EnumerateArray())
                        found.Add($"  {AnthropicMessage.String(hit, "title")} ({AnthropicMessage.String(hit, "url")})");
                    break;
                case "web_fetch_tool_result" when block.TryGetProperty("content", out var page) && page.ValueKind == JsonValueKind.Object:
                    var data = page.TryGetProperty("content", out var doc) && doc.TryGetProperty("source", out var source) ? AnthropicMessage.String(source, "data") : null;
                    found.Add($"  Página {AnthropicMessage.String(page, "url")}" + (data is null ? "" : ": " + (data.Length > PlainExcerpt ? data[..PlainExcerpt] : data)));
                    break;
                case "text":
                    Flush();
                    var plain = JsonNode.Parse(block.GetRawText())!.AsObject();
                    plain.Remove("citations");
                    result.Add(JsonSerializer.SerializeToElement(plain));
                    break;
                default:
                    Flush();
                    result.Add(block);
                    break;
            }
        }
        Flush();
        blocks.Clear();
        blocks.AddRange(result);
    }

    internal static string Prefix(JsonObject payload) => Prefix(payload["system"], payload["tools"]);

    private static string Prefix(object? system, object? tools) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { system, tools })));

    private static readonly string[] TopLevelUnions = ["oneOf", "anyOf", "allOf"];
    // claude-sonnet-5 rejects role "system" inside messages, so it keeps the context in the system prompt.
    private static readonly string[] SystemMessageModels = ["claude-sonnet-5-6", "claude-sonnet-5-5", "claude-haiku-5-5", "claude-opus-5", "claude-opus-4-8", "claude-fable-5", "claude-mythos-5"];

    private static bool SystemMessages(string model) =>
        SystemMessageModels.Any(prefix => model.StartsWith(prefix, StringComparison.Ordinal));

    private static object CacheBoundary(object content)
    {
        var blocks = JsonSerializer.SerializeToNode(content is string text ? new[] { new { type = "text", text } } : content)!.AsArray();
        blocks[blocks.Count - 1]!.AsObject()["cache_control"] = new JsonObject { ["type"] = "ephemeral" };
        return blocks;
    }

    private static object ClientTool(ModelToolDefinition tool, bool stream)
    {
        var result = new Dictionary<string, object>
        {
            ["name"] = tool.Name, ["description"] = tool.Description, ["input_schema"] = tool.ParametersSchema
        };
        // Messages rejects a union at the top level of input_schema. The calendar tools use one to
        // say "a batch or one event" and check that choice themselves when they run.
        if (tool.ParametersSchema.ValueKind == JsonValueKind.Object &&
            TopLevelUnions.Any(union => tool.ParametersSchema.TryGetProperty(union, out _)))
        {
            var plain = JsonNode.Parse(tool.ParametersSchema.GetRawText())!.AsObject();
            foreach (var union in TopLevelUnions) plain.Remove(union);
            result["input_schema"] = plain;
        }
        if (tool.Name is FinalSpeechSegments.ToolName or HandsFreeDirection.IgnoreToolName)
            result["strict"] = true;
        // Without eager streaming the provider buffers the arguments, and the announcement waits for the brief.
        if (stream && ResearchIntentReader.IsDelegationTool(tool.Name)) result["eager_input_streaming"] = true;
        if (tool.Name == FinalSpeechSegments.ToolName)
        {
            // Claude strict schemas don't accept these bounds. FinalSpeechSegments
            // validates lengths and item count locally before committing speech.
            var schema = JsonNode.Parse(tool.ParametersSchema.GetRawText())!;
            var segments = schema["properties"]!["segments"]!.AsObject();
            segments.Remove("maxItems");
            segments["items"]!.AsObject().Remove("minLength");
            segments["items"]!.AsObject().Remove("maxLength");
            result["input_schema"] = schema;
            if (stream) result["eager_input_streaming"] = true;
        }
        return result;
    }

    // A wake word with no remaining transcript is valid input for hands_free_ignore.
    private static string UserText(string value) => string.IsNullOrWhiteSpace(value) ? "[Transcrição vazia]" : value;

    private static object Content(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) return UserText(value.GetString()!);
        return value.EnumerateArray().Select(part => AnthropicMessage.String(part, "type") switch
        {
            "input_text" or "output_text" => new { type = "text", text = UserText(part.GetProperty("text").GetString()!) },
            "input_image" => Media(part.GetProperty("image_url").GetString()!, image: true),
            "input_file" => Media(part.GetProperty("file_data").GetString()!, image: false),
            _ => throw new InvalidOperationException("Unsupported Claude content block.")
        }).ToArray();
    }

    private static object Media(string uri, bool image)
    {
        const string delimiter = ";base64,";
        var split = uri.IndexOf(delimiter, StringComparison.Ordinal);
        if (split <= 5 || !uri.StartsWith("data:", StringComparison.Ordinal))
            throw new InvalidOperationException("Expected an inline attachment.");
        var mime = uri[5..split];
        // ChatAttachmentContent always indexes Office files and supplies read_attachment
        // with their IDs. Messages only supports PDF or plain text as inline documents.
        if (!image && mime.StartsWith("application/vnd.openxmlformats-officedocument.", StringComparison.Ordinal))
            return new { type = "text", text = "Para ler o texto deste documento do Office, use read_attachment com o ID acima." };
        if (image ? mime is not ("image/png" or "image/jpeg" or "image/gif" or "image/webp") : mime != "application/pdf")
            throw new InvalidOperationException("Unsupported Claude attachment.");
        return new
        {
            type = image ? "image" : "document",
            source = new { type = "base64", media_type = mime, data = uri[(split + delimiter.Length)..] }
        };
    }
}
