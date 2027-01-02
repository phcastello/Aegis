// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Application.Chat;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Voice;
using static Aegis.Infrastructure.Models.AnthropicMessage;

namespace Aegis.Infrastructure.Models;

/// <summary>Reassembles one Messages SSE stream without exposing thinking or tool arguments as text.</summary>
internal sealed class AnthropicStream(ModelToolRequest request)
{
    private readonly bool trackWeb = request.NativeSearchActionBudget.HasValue &&
        !request.Tools.Any(tool => tool.Name == HandsFreeDirection.IgnoreToolName);
    private readonly bool segmented = request.Tools.Any(tool => tool.Name == FinalSpeechSegments.ToolName);
    private readonly WebResearchStreamEvidence evidence = new();
    private readonly StringBuilder fragments = new();
    private readonly JsonArray content = [];
    private JsonObject? message;
    private JsonObject? block;
    private string? kind;
    private string? id;
    private FinalSpeechSegmentParser? speech;
    private ResearchIntentReader? intent;
    private int clientCalls;
    private bool firstText;
    private bool firstArguments;
    private readonly TextJoint joint = new();
    private bool malformedInput;

    internal JsonElement? Completed { get; private set; }
    internal JsonElement? WebObservation { get; private set; }

    // The research limit may cut the response unless the model is writing text or a client tool call (those finish by themselves).
    internal bool CanCut => kind is not ("text" or "tool_use");

    /// <summary>The message as far as it came: closed blocks only, no unfinished search, ended as a normal turn.</summary>
    internal JsonElement Interrupted()
    {
        var snapshot = message is null ? new JsonObject { ["content"] = new JsonArray() } : JsonNode.Parse(message.ToJsonString())!.AsObject();
        return Trim(JsonSerializer.SerializeToElement(snapshot));
    }

    internal IEnumerable<ModelToolStreamChunk> Accept(JsonElement evt)
    {
        WebObservation = null;
        var chunks = new List<ModelToolStreamChunk>();
        var type = Required(evt, "type");
        if (Completed.HasValue) throw Invalid();
        if (type == "error") throw new InvalidOperationException("Claude stream failed.");
        if (type == "ping") return chunks;
        if (type == "message_start")
        {
            if (message is not null) throw Invalid();
            var start = evt.GetProperty("message");
            id = Required(start, "id");
            message = ObjectNode(start);
            message["content"] = content;
            return chunks;
        }
        if (message is null) throw Invalid();

        switch (type)
        {
            case "content_block_start":
                if (block is not null || evt.GetProperty("index").GetInt32() != content.Count) throw Invalid();
                var initial = evt.GetProperty("content_block");
                kind = Required(initial, "type");
                block = ObjectNode(initial);
                if (kind != "text") joint.Break();
                if (kind == "tool_use")
                {
                    if (segmented && ++clientCalls > 1) throw Invalid();
                    if (segmented && Required(initial, "name") == FinalSpeechSegments.ToolName)
                        speech = new FinalSpeechSegmentParser();
                    if (ResearchIntentReader.IsDelegationTool(Required(initial, "name")) &&
                        request.Tools.Any(tool => tool.Name == Required(initial, "name")))
                        intent = new ResearchIntentReader();
                }
                if (kind == "text" && String(initial, "text") is { Length: > 0 } text)
                    EmitText(text, chunks);
                if (WebItem(initial) is { } item)
                {
                    if (!trackWeb) throw Invalid();
                    WebObservation = JsonSerializer.SerializeToElement(new { id, output = new[] { item } });
                    var status = Required(item, "status") switch
                    {
                        "in_progress" => new ToolStatus("web_search", "started", "Pesquisando na web…"),
                        "completed" => new ToolStatus("web_search", "completed", "Busca concluída"),
                        _ => new ToolStatus("web_search", "failed", "Não foi possível concluir a busca")
                    };
                    chunks.Add(new ModelToolStreamChunk(null, false, [], [], ToolStatus: status));
                    CollectSources(item, chunks);
                }
                break;

            case "content_block_delta":
                if (block is null || evt.GetProperty("index").GetInt32() != content.Count) throw Invalid();
                var delta = evt.GetProperty("delta");
                var deltaType = Required(delta, "type");
                switch (deltaType)
                {
                    case "text_delta" when kind == "text":
                        var value = String(delta, "text") ?? throw Invalid();
                        fragments.Append(value);
                        EmitText(value, chunks);
                        break;
                    case "citations_delta" when kind == "text":
                        var citation = evt.GetProperty("delta").GetProperty("citation");
                        (block["citations"] ??= new JsonArray()).AsArray().Add(ObjectNode(citation));
                        if (trackWeb && String(citation, "url") is { } url)
                        {
                            var frame = JsonSerializer.SerializeToElement(new { item_id = id, annotation = new { type = "url_citation", url } });
                            foreach (var batch in evidence.Observe(frame, "response.output_text.annotation.added"))
                                chunks.Add(new ModelToolStreamChunk(null, false, [], [], WebResearchSources: batch));
                        }
                        break;
                    case "input_json_delta" when kind is "tool_use" or "server_tool_use":
                        var json = String(delta, "partial_json") ?? throw Invalid();
                        fragments.Append(json);
                        if (kind == "tool_use" && !firstArguments && !string.IsNullOrWhiteSpace(json))
                        {
                            firstArguments = true;
                            TurnLatencyProfile.Mark("model.first_argument_delta");
                        }
                        if (intent?.Append(json) is { } early)
                            chunks.Add(new ModelToolStreamChunk(null, false, [], [], EarlyIntent: early));
                        if (speech is not null)
                        {
                            try
                            {
                                foreach (var segment in speech.Append(json))
                                {
                                    TurnLatencyProfile.Mark("model.final_segment", segment.Length);
                                    chunks.Add(new ModelToolStreamChunk(null, false, [], [], FinalSpeechSegment: segment));
                                }
                            }
                            catch (JsonException) { throw Invalid(); }
                        }
                        break;
                    case "thinking_delta" when kind == "thinking":
                        fragments.Append(String(delta, "thinking") ?? throw Invalid());
                        break;
                    case "signature_delta" when kind == "thinking":
                        block["signature"] = Required(delta, "signature");
                        break;
                    default:
                        throw Invalid();
                }
                break;

            case "content_block_stop":
                if (block is null || evt.GetProperty("index").GetInt32() != content.Count) throw Invalid();
                CloseBlock();
                break;

            case "message_delta":
                // A refusal can end the message while a block is still open: the block is closed with what arrived.
                if (block is not null && String(evt.GetProperty("delta"), "stop_reason") != "refusal") throw Invalid();
                if (block is not null) CloseBlock();
                foreach (var field in evt.GetProperty("delta").EnumerateObject())
                    message[field.Name] = JsonNode.Parse(field.Value.GetRawText());
                if (evt.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    // Counts on message_delta are cumulative, not incremental.
                    var totals = (message["usage"] ??= new JsonObject()).AsObject();
                    foreach (var field in usage.EnumerateObject())
                        totals[field.Name] = JsonNode.Parse(field.Value.GetRawText());
                }
                break;

            case "message_stop":
                if (block is not null || message["stop_reason"] is null) throw Invalid();
                // Malformed tool input is fatal unless a refusal cut it off: a refused message drops its tool calls.
                if (malformedInput && message["stop_reason"]!.GetValue<string>() != "refusal") throw Invalid();
                Completed = JsonSerializer.SerializeToElement(message);
                if (trackWeb)
                    foreach (var entry in Project(Completed.Value).GetProperty("output").EnumerateArray())
                        CollectSources(entry, chunks);
                break;
        }
        return chunks;
    }

    private void CloseBlock()
    {
        if (kind is "text" or "thinking")
            block![kind] = (block[kind]?.GetValue<string>() ?? "") + fragments.ToString();
        else if (kind is "tool_use" or "server_tool_use" && fragments.Length > 0)
        {
            JsonObject? input = null;
            try { input = JsonNode.Parse(fragments.ToString()) as JsonObject; }
            catch (JsonException) { }
            // Kept as an empty object so the block stays well formed; message_stop decides whether that is fatal.
            if (input is null) malformedInput = true;
            block!["input"] = input ?? new JsonObject();
        }
        content.Add(block!);
        fragments.Clear();
        block = null;
        speech = null;
        intent = null;
    }

    private void CollectSources(JsonElement item, List<ModelToolStreamChunk> chunks)
    {
        var frame = JsonSerializer.SerializeToElement(new { item });
        foreach (var batch in evidence.Observe(frame, "response.output_item.done"))
            chunks.Add(new ModelToolStreamChunk(null, false, [], [], WebResearchSources: batch));
    }

    private void EmitText(string text, List<ModelToolStreamChunk> chunks)
    {
        if (text.Length == 0) return;
        // Same joint as the stored answer, so the live text and the saved message match.
        text = joint.Before(text) + text;
        if (!firstText && !string.IsNullOrWhiteSpace(text))
        {
            firstText = true;
            TurnLatencyProfile.Mark("model.first_final_text_delta");
        }
        chunks.Add(new ModelToolStreamChunk(text, false, [], []));
    }

    private static JsonObject ObjectNode(JsonElement element) =>
        JsonNode.Parse(element.GetRawText()) as JsonObject ?? throw Invalid();
}
