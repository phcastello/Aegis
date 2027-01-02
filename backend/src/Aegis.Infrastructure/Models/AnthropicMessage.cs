// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Llm;
using Aegis.Application.Models;

namespace Aegis.Infrastructure.Models;

/// <summary>Keep signed Claude blocks for replay, separate from the public evidence used by Aegis.</summary>
internal static class AnthropicMessage
{
    internal static ModelToolResponse Parse(JsonElement response, LlmRequestAuditData audit, string? metadataJson,
        string? prefix = null)
    {
        var stopReason = String(response, "stop_reason");
        if (stopReason is "max_tokens" or "model_context_window_exceeded")
            throw new InvalidOperationException("Incomplete Claude message.");
        // A refused message keeps its text and drops its tool calls: they are never run and never replayed.
        var refused = stopReason == "refusal";

        var content = Content(response);
        var text = new System.Text.StringBuilder();
        var calls = new List<ModelToolCall>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var joint = new TextJoint();
        foreach (var block in content.EnumerateArray())
        {
            var type = Required(block, "type");
            if (type != "text") joint.Break();
            switch (type)
            {
                case "text":
                    var value = String(block, "text") ?? throw Invalid();
                    text.Append(joint.Before(value)).Append(value);
                    break;
                case "tool_use":
                    var id = Required(block, "id");
                    if (!ids.Add(id) || !block.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Object)
                        throw Invalid();
                    calls.Add(new ModelToolCall(id, Required(block, "name"), input.Clone()));
                    break;
            }
        }
        if (refused) calls.Clear();
        else if (stopReason is not null && (stopReason == "tool_use") != (calls.Count > 0))
            throw Invalid();

        var items = Project(response).GetProperty("output").EnumerateArray().ToList();
        if (refused) items.RemoveAll(item => String(item, "type") == "function_call");
        var answer = text.ToString().Trim();
        metadataJson = WebResearchMetadata.Merge(metadataJson, items, answer, calls.Count == 0);
        // Only this envelope is replayable. Never send projections back alongside it.
        object replay = refused ? content.EnumerateArray().Where(block => String(block, "type") != "tool_use").ToList() : content;
        items.Insert(0, JsonSerializer.SerializeToElement(new { type = "anthropic_message", role = "assistant", content = replay, prefix }));
        return new ModelToolResponse(answer, "anthropic", String(response, "model") ?? audit.Model,
            ModelPurpose.Chat, calls, items, String(response, "id"), metadataJson, audit);
    }

    /// <summary>A response cut by the research limit: searches and fetches without their result and client tool calls are dropped, so nothing is left waiting for an answer.</summary>
    internal static JsonElement Trim(JsonElement response)
    {
        var blocks = Content(response).EnumerateArray().ToList();
        var done = blocks.Where(block => String(block, "tool_use_id") is not null).Select(block => String(block, "tool_use_id")!).ToHashSet(StringComparer.Ordinal);
        var kept = blocks.Where(block => String(block, "type") switch
        {
            "server_tool_use" => done.Contains(String(block, "id") ?? ""),
            "tool_use" => false,
            _ => true
        }).ToList();
        var trimmed = System.Text.Json.Nodes.JsonNode.Parse(response.GetRawText())!.AsObject();
        trimmed["content"] = JsonSerializer.SerializeToNode(kept);
        trimmed["stop_reason"] = "end_turn";
        return JsonSerializer.SerializeToElement(trimmed);
    }

    /// <summary>The safety category and the explanation the API gives for a refusal; both are null when absent.</summary>
    internal static (string? Category, string? Explanation) RefusalDetails(JsonElement response) =>
        response.TryGetProperty("stop_details", out var details) && details.ValueKind == JsonValueKind.Object
            ? (String(details, "category"), String(details, "explanation"))
            : (null, null);

    internal static JsonElement Project(JsonElement response)
    {
        var id = String(response, "id");
        var output = new List<JsonElement>();
        var actions = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var parts = new List<JsonElement>();
        var documents = new List<(string? Title, string? Url)>();
        var fetchRequests = new Dictionary<string, string>(StringComparer.Ordinal);
        var joint = new TextJoint();
        foreach (var block in Content(response).EnumerateArray())
        {
            if (String(block, "type") != "text") joint.Break();
            if (String(block, "type") == "server_tool_use" && String(block, "name") == "web_fetch" &&
                block.TryGetProperty("input", out var fetchInput) && String(fetchInput, "url") is { } fetchUrl)
                fetchRequests[Required(block, "id")] = fetchUrl;
            if (WebItem(block, fetchRequests) is { } item)
            {
                actions[Required(item, "id")] = item;
                if (String(block, "type") == "web_fetch_tool_result" && String(item, "status") == "completed")
                {
                    var result = block.GetProperty("content");
                    documents.Add((result.TryGetProperty("content", out var doc) ? String(doc, "title") : null, String(result, "url")));
                }
            }
            else if (String(block, "type") == "text")
            {
                var text = String(block, "text") ?? throw Invalid();
                // A part of its own keeps the citation positions of the blocks around it.
                if (joint.Before(text) is { Length: > 0 } separator)
                    parts.Add(JsonSerializer.SerializeToElement(new { type = "output_text", text = separator, annotations = Array.Empty<object>() }));
                var annotations = new List<object>();
                if (block.TryGetProperty("citations", out var citations) && citations.ValueKind == JsonValueKind.Array)
                {
                    foreach (var citation in citations.EnumerateArray())
                    {
                        var url = String(citation, "url");
                        var title = String(citation, "title");
                        // Document indices refer to the whole conversation, including attachments.
                        // Map only when the index and a unique title both agree.
                        if (url is null && String(citation, "document_title") is { Length: > 0 } name &&
                            citation.TryGetProperty("document_index", out var index) && index.ValueKind == JsonValueKind.Number &&
                            index.TryGetInt32(out var i) && i >= 0 && i < documents.Count &&
                            documents[i].Title == name && documents.Count(d => d.Title == name) == 1)
                            (title, url) = documents[i];
                        if (url is not null)
                            annotations.Add(new { type = "url_citation", url, title, start_index = 0, end_index = text.Length });
                    }
                }
                parts.Add(JsonSerializer.SerializeToElement(new { type = "output_text", text, annotations }));
            }
            else if (String(block, "type") == "tool_use")
            {
                output.Add(JsonSerializer.SerializeToElement(new
                {
                    type = "function_call", call_id = Required(block, "id"), name = Required(block, "name"),
                    arguments = block.GetProperty("input").GetRawText()
                }));
            }
        }
        output.AddRange(actions.Values);
        if (parts.Count > 0)
            output.Add(JsonSerializer.SerializeToElement(new { type = "message", id, role = "assistant", content = parts }));
        return JsonSerializer.SerializeToElement(new { id, output });
    }

    internal static JsonElement? WebItem(JsonElement block, IReadOnlyDictionary<string, string>? fetchRequests = null)
    {
        var kind = String(block, "type");
        var name = kind switch
        {
            "server_tool_use" => String(block, "name"),
            "web_search_tool_result" => "web_search",
            "web_fetch_tool_result" => "web_fetch",
            _ => null
        };
        if (name is not ("web_search" or "web_fetch")) return null;
        var started = kind == "server_tool_use";
        var id = Required(block, started ? "id" : "tool_use_id");
        var status = started ? "in_progress" : "failed";
        string? url = null;
        var sources = new List<object>();
        if (!started && block.TryGetProperty("content", out var data))
        {
            if (name == "web_search" && data.ValueKind == JsonValueKind.Array)
            {
                status = "completed";
                foreach (var result in data.EnumerateArray())
                    if (String(result, "type") == "web_search_result")
                        sources.Add(new { type = "url", url = String(result, "url"), title = String(result, "title") });
            }
            else if (name == "web_fetch" && String(data, "type") == "web_fetch_result")
            {
                url = Required(data, "url");
                status = "completed";
            }
        }
        // A failed fetch carries no URL in its result; the requested URL identifies it for the page reader gate.
        if (!started && status == "failed" && name == "web_fetch" && fetchRequests is not null &&
            fetchRequests.TryGetValue(Required(block, "tool_use_id"), out var requested))
            url = requested;
        return JsonSerializer.SerializeToElement(new
        {
            type = "web_search_call", id, status,
            action = new { type = name == "web_search" ? "search" : "open_page", url, sources }
        });
    }

    private static JsonElement Content(JsonElement response) =>
        response.ValueKind == JsonValueKind.Object && response.TryGetProperty("content", out var content) &&
        content.ValueKind == JsonValueKind.Array ? content : throw Invalid();

    internal static string? String(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static string Required(JsonElement element, string key) =>
        String(element, key) is { Length: > 0 } value ? value : throw Invalid();

    internal static InvalidOperationException Invalid() => new("Invalid Claude response.");
}

/// <summary>
/// Text blocks split by a search, a fetch or a thinking block arrive with no whitespace between them
/// ("…para você.A capital…"). Blocks split only by citations are consecutive and stay joined as sent.
/// </summary>
internal sealed class TextJoint
{
    private bool broken;
    private char? last;

    internal void Break() => broken = true;

    /// <summary>The separator to write before <paramref name="next"/>. Call once per piece of text, in order.</summary>
    internal string Before(string next)
    {
        if (next.Length == 0) return "";
        var separator = broken && last is { } end && !char.IsWhiteSpace(end) && !char.IsWhiteSpace(next[0]) ? "\n\n" : "";
        broken = false;
        last = next[^1];
        return separator;
    }
}
