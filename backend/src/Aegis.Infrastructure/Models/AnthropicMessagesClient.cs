// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Models;

internal sealed class AnthropicMessagesClient(HttpClient http, IOptions<AnthropicOptions> options,
    AegisMetrics metrics, IWebSearchUsageRecorder? webSearchUsage = null,
    ILogger<AnthropicMessagesClient>? logger = null, TimeProvider? clock = null, IModelUsageLedger? ledger = null) : IAegisModelClient, IModelCacheWarmer
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private const string Provider = AiProviderOptions.Anthropic;
    private const int MaxContinuations = 4;
    // Text keeps the memory extraction's budget; voice waits less, since the owner is listening to silence.
    internal static TimeSpan RefusalReplyTimeoutFor(bool voice) => TimeSpan.FromSeconds(voice ? 8 : 30);
    private static readonly JsonSerializerOptions WithoutNulls = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private const string RefusalRules =
        "Você recebe um pedido do proprietário que foi recusado pelo modelo que o recebeu; você diz essa recusa no lugar dele. " +
        "Nesta resposta você não tem ferramentas. Fale na primeira pessoa, como se você tivesse recebido o pedido e o recusado, " +
        "com a personalidade habitual da Aegis, no idioma do proprietário. " +
        "Use uma ou duas frases curtas, com o motivo em palavras do dia a dia, usando somente a categoria e a explicação informadas. " +
        "Não tente responder ao pedido, não ofereça formas de contorná-lo e não invente outro motivo. " +
        "Se houve texto mostrado antes, não o repita: diga só a recusa. Não mencione provedores, sistemas de segurança nem nomes de modelos. " +
        "Responda só com o texto da recusa, sem marcações.";

    internal static HttpRequestMessage CreateRequest(string json, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("ANTHROPIC_API_KEY is not configured.");
        var request = new HttpRequestMessage(HttpMethod.Post, "v1/messages")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-api-key", apiKey);
        request.Headers.Add("anthropic-version", "2026-10-21");
        return request;
    }

    public async Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
    {
        // With a research limit the response is read as a stream, so it can be stopped while it is being read.
        var limited = request.ResearchStopsAt.HasValue;
        var text = new StringBuilder();
        await foreach (var chunk in SendAsync(request, limited, cancellationToken))
        {
            if (!chunk.IsDone)
            {
                text.Append(chunk.Content);
                continue;
            }
            return new ModelToolResponse(limited ? Joined(text.ToString(), chunk.Refusal?.Reply)! : chunk.Content!, Provider, chunk.Model!,
                request.Request.Purpose, chunk.ToolCalls, chunk.OutputItems, chunk.ResponseId, chunk.MetadataJson, chunk.AuditData!,
                ResearchStopped: chunk.ResearchStopped);
        }
        throw AnthropicMessage.Invalid();
    }

    public IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(ModelToolRequest request,
        CancellationToken cancellationToken = default) => SendAsync(request, true, cancellationToken);

    // Same payload as a real request, but no output and no top-level cache entry: only the cache breakpoint on the system block is written.
    public async Task WarmAsync(ModelToolRequest request, CancellationToken cancellationToken)
    {
        // Built like the streamed request so the tool definitions (eager input streaming) hash to the same cache prefix.
        var payload = JsonSerializer.SerializeToNode(AnthropicPayload.Create(request, options.Value, stream: true))!.AsObject();
        payload["stream"] = false;
        payload["max_tokens"] = JsonValue.Create(0);
        payload.Remove("cache_control");
        using var message = CreateRequest(payload.ToJsonString(), options.Value.ApiKey!);
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger?.LogWarning("voice cache warm failed: HTTP {Status}", (int)response.StatusCode);
            return;
        }
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        long Tokens(string name) =>
            doc.RootElement.TryGetProperty("usage", out var usage) && usage.TryGetProperty(name, out var value) && value.TryGetInt64(out var count)
                ? count : 0;
        if (doc.RootElement.TryGetProperty("usage", out _))
            ledger?.Record(new("voice_warm", Provider, AnthropicMessage.String(doc.RootElement, "model") ?? "", Tokens("input_tokens"),
                Tokens("cache_read_input_tokens"), Tokens("cache_creation_input_tokens"), Tokens("output_tokens")));
        logger?.LogInformation("voice cache warm: wrote {Written}, read {Read}",
            Tokens("cache_creation_input_tokens"), Tokens("cache_read_input_tokens"));
    }

    private async IAsyncEnumerable<ModelToolStreamChunk> SendAsync(ModelToolRequest request, bool stream,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        var model = AnthropicPayload.Target(request.Request, options.Value).Model;
        var safeRequest = JsonSerializer.Serialize(AnthropicPayload.Create(request, options.Value, stream, audit: true));
        int? status = null;
        var resumed = false;
        // Keep failures at the same boundary for regular HTTP, interrupted streams and continuations.
        // Never store raw Messages blocks (private inputs, signed thinking, encrypted web evidence).
        await using var iterator = RunAsync(ct).GetAsyncEnumerator(ct);
        while (true)
        {
            try
            {
                if (!await iterator.MoveNextAsync()) yield break;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                var failure = ProviderErrors.Describe(error);
                throw new LlmRequestException(failure.Message,
                    new LlmRequestAuditData(Provider, model, false, timer.ElapsedMilliseconds, safeRequest, status,
                        null, failure.Reason, failure.ErrorType), error) { PreventFallback = resumed };
            }
            yield return iterator.Current;
        }

        async IAsyncEnumerable<ModelToolStreamChunk> RunAsync([EnumeratorCancellation] CancellationToken token)
        {
            var payload = JsonSerializer.SerializeToNode(AnthropicPayload.Create(request, options.Value, stream))!.AsObject();
            var prefix = AnthropicPayload.Prefix(payload);
            var collector = new WebSearchUsageCollector(webSearchUsage);
            var prior = new List<JsonElement>();
            var usage = new UsageTotals();
            for (int part = 0; ; part++)
            {
                token.ThrowIfCancellationRequested();
                var body = payload.ToJsonString();
                using var message = CreateRequest(body, options.Value.ApiKey!);
                TurnLatencyProfile.Mark("model.request_characters", body.Length);
                TurnLatencyProfile.Mark("model.request_start");
                metrics.LlmModelCalls.Add(1);
                status = null;
                JsonElement response;
                var stopped = false;
                AnthropicStream? parser = null;
                var counted = false;
                // A call that ends before its last frame (stop by the owner, timeout, stream error) was still charged for what the provider
                // had already counted: message_start carries the input and cache counts. Write that, or an empty failed row.
                try
                {
                    using var httpResponse = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
                    status = (int)httpResponse.StatusCode;
                    if (!httpResponse.IsSuccessStatusCode)
                    {
                        ledger?.Record(new(request.Request.UsePurpose, Provider, payload["model"]?.GetValue<string>() ?? "", Succeeded: false));
                        counted = true;
                        throw new ProviderHttpException(status.Value, await httpResponse.Content.ReadAsStringAsync(token));
                    }
                    await using var input = await httpResponse.Content.ReadAsStreamAsync(token);
                    if (stream)
                    {
                        parser = new AnthropicStream(request);
                        using var reader = new StreamReader(input);
                        while (true)
                        {
                            var next = reader.ReadLineAsync(token).AsTask();
                            if (request.ResearchStopsAt is { } limit && parser.CanCut && !await ArrivesBeforeAsync(next, limit, token))
                            {
                                // The abandoned read ends with the response; its failure is not news.
                                _ = next.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
                                stopped = true;
                                break;
                            }
                            if (await next is not { } line) break;
                            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                            using var frame = JsonDocument.Parse(line.AsMemory(5));
                            var chunks = parser.Accept(frame.RootElement);
                            if (parser.WebObservation is { } observation)
                                await collector.ObserveResponseAsync(observation);
                            foreach (var chunk in chunks) yield return chunk;
                            if (parser.Completed.HasValue) break;
                        }
                        response = stopped ? parser.Interrupted() : parser.Completed ?? throw AnthropicMessage.Invalid();
                    }
                    else
                    {
                        using var doc = await JsonDocument.ParseAsync(input, cancellationToken: token);
                        response = doc.RootElement.Clone();
                    }
                    TurnLatencyProfile.Mark("model.response_complete");
                    usage.Add(response, metrics, ledger, request.Request.UsePurpose, payload["model"]?.GetValue<string>());
                    counted = true;
                }
                finally
                {
                    if (!counted) AbandonRound(usage, parser, request.Request.UsePurpose, payload["model"]?.GetValue<string>() ?? "");
                }
                await collector.ObserveResponseAsync(AnthropicMessage.Project(response));
                var stop = AnthropicMessage.Required(response, "stop_reason");
                // A pause after the limit is not continued: what is finished is kept.
                if (stop == "pause_turn" && request.ResearchStopsAt is { } stopsAt && time.GetUtcNow() >= stopsAt)
                {
                    response = AnthropicMessage.Trim(response);
                    stop = "end_turn";
                    stopped = true;
                }
                if (stop == "pause_turn")
                {
                    // A failed continuation must not replay searches on another provider.
                    resumed = true;
                    if (part >= MaxContinuations) throw new InvalidOperationException("Claude continuation limit exceeded.");
                    var blocks = response.GetProperty("content");
                    prior.AddRange(blocks.EnumerateArray());
                    payload["messages"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { role = "assistant", content = blocks }));
                    if (response.TryGetProperty("container", out var container) &&
                        AnthropicMessage.String(container, "id") is { } containerId) payload["container"] = containerId;
                    continue;
                }
                if (prior.Count > 0)
                {
                    // Restore the full turn for citation offsets and deduplication of paused tool IDs.
                    prior.AddRange(response.GetProperty("content").EnumerateArray());
                    var combined = JsonNode.Parse(response.GetRawText())!.AsObject();
                    combined["content"] = JsonSerializer.SerializeToNode(prior);
                    response = JsonSerializer.SerializeToElement(combined);
                }

                var responseModel = AnthropicMessage.String(response, "model") ?? model;
                var (refusalCategory, refusalExplanation) = AnthropicMessage.RefusalDetails(response);
                var metadata = JsonSerializer.Serialize(new
                {
                    provider = Provider, purpose = request.Request.Purpose.ToString(), requestMetadata = request.Request.Metadata,
                    responseId = AnthropicMessage.String(response, "id"), status = stop is "end_turn" or "tool_use" or "stop_sequence" ? "completed" : stop,
                    usage = usage.Summary
                });
                var audit = new LlmRequestAuditData(Provider, responseModel, true, timer.ElapsedMilliseconds, safeRequest,
                    status, JsonSerializer.Serialize(new { stop_reason = stop, stop_category = refusalCategory, usage = usage.Summary }, WithoutNulls), null, null);
                var result = AnthropicMessage.Parse(response, audit, metadata, prefix);
                // An assistant message with no block cannot be replayed.
                if (stopped && response.GetProperty("content").GetArrayLength() == 0)
                    result = result with { OutputItems = result.OutputItems.Skip(1).ToList() };
                // Only owner-facing turns and owner's research get the refusal in words; other background work keeps the partial answer.
                var refusal = stop == "refusal" && request.Request.AnswerRefusals
                    ? await AnswerRefusalAsync(request, model, response, result.Content, refusalCategory, refusalExplanation, usage, token)
                    : null;
                yield return new ModelToolStreamChunk(stream ? null : Joined(result.Content, refusal?.Reply), true, result.ToolCalls,
                    result.OutputItems, result.ResponseId, result.Provider, result.Model, result.Purpose, result.MetadataJson, audit,
                    Refusal: stream ? refusal : null, ResearchStopped: stopped);
                yield break;
            }
        }
    }

    // The round ended without a complete message: keep what the provider had already counted (message_start), else an empty failed row.
    private void AbandonRound(UsageTotals usage, AnthropicStream? parser, string purpose, string model)
    {
        JsonElement? received = null;
        try { received = parser?.Interrupted(); }
        catch (Exception) { /* a half-built message has no usable count: the empty row below still stands for the call */ }
        if (received is { } partial && usage.Add(partial, metrics, ledger, purpose, model, succeeded: false)) return;
        ledger?.Record(new(purpose, Provider, model, Succeeded: false));
    }

    // True when the read finishes before the limit. After the limit it is false at once, also while the provider is silent (a search runs).
    private async Task<bool> ArrivesBeforeAsync(Task read, DateTimeOffset limit, CancellationToken token)
    {
        var left = limit - time.GetUtcNow();
        if (left <= TimeSpan.Zero) return false;
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timer = Task.Delay(left, time, wake.Token);
        var first = await Task.WhenAny(read, timer);
        wake.Cancel();
        return first == read;
    }

    // One tool-free call. Its request is the original text, the category and the explanation the API gave, and what was already shown.
    private async Task<ModelRefusal> AnswerRefusalAsync(ModelToolRequest request, string requested, JsonElement response, string shown,
        string? category, string? explanation, UsageTotals usage, CancellationToken ct)
    {
        var voice = options.Value.VoiceModel;
        // A dated or aliased name of the voice model is the voice model too: never ask the refusing model again.
        bool IsVoice(string name) => name == voice || name.StartsWith(voice + "-", StringComparison.Ordinal);
        var refusing = AnthropicMessage.String(response, "model") ?? requested;
        var model = IsVoice(refusing) || IsVoice(requested) ? options.Value.ChatModel : voice;
        var input = $"Pedido do proprietário:\n<pedido>\n{request.Request.Input}\n</pedido>\n" +
            $"Categoria informada pela API: {category ?? "nenhuma"}\nExplicação informada pela API: {explanation ?? "nenhuma"}\n" +
            $"Texto já mostrado antes da recusa: {(shown.Length > 0 ? shown : "nenhum")}";
        var ask = new ModelToolRequest(new ModelRequest($"{request.Request.Instructions}\n\n{RefusalRules}", input,
            Model: model, ReasoningEffort: "low") { Use = "refusal" }, [], MaxIterations: 1);
        string? reply = null;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(RefusalReplyTimeoutFor(request.Request.Voice));
            reply = await SendRefusalReplyAsync(ask, usage, deadline.Token);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            // Only the type is logged: never the request or the refusal text.
            logger?.LogWarning("Refusal reply unavailable: {Error}", error.GetType().Name);
        }
        return new ModelRefusal(category, reply ?? RefusalLastResort(category));
    }

    private async Task<string?> SendRefusalReplyAsync(ModelToolRequest ask, UsageTotals usage, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(AnthropicPayload.Create(ask, options.Value, stream: false));
        using var message = CreateRequest(payload, options.Value.ApiKey!);
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        // Counted like every other Claude call; the audit row was already written, so it keeps the first call's usage only.
        usage.Add(root, metrics, ledger, ask.Request.UsePurpose, ask.Request.Model);
        if (AnthropicMessage.String(root, "stop_reason") != "end_turn") return null;
        var text = string.Concat(root.GetProperty("content").EnumerateArray()
            .Where(block => AnthropicMessage.String(block, "type") == "text")
            .Select(block => AnthropicMessage.String(block, "text")));
        return text.Trim() is { Length: > 0 } reply ? reply : null;
    }

    // The only text the owner sees when the second model refuses too, or fails, or answers nothing.
    private static string RefusalLastResort(string? category) =>
        $"Não consigo atender a este pedido. Recusa de segurança{(category is { Length: > 0 } name ? $" (categoria: {name})" : "")}. " +
        "Se quiser, reformule ou peça outra coisa.";

    private static string? Joined(string? shown, string? reply) =>
        reply is null ? shown : string.IsNullOrEmpty(shown) ? reply : shown + "\n\n" + reply;

    private sealed class UsageTotals
    {
        private long input, output, read, write, searches, fetches;
        public object Summary => new
        {
            input_tokens = input, output_tokens = output, cache_read_input_tokens = read, cache_creation_input_tokens = write,
            server_tool_use = new { web_search_requests = searches, web_fetch_requests = fetches }
        };

        public bool Add(JsonElement response, AegisMetrics counters, IModelUsageLedger? ledger = null, string purpose = "other", string? requested = null,
            bool succeeded = true)
        {
            if (!response.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return false;
            static long Count(JsonElement value, string key) =>
                value.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out var count) ? count : 0;
            var fresh = Count(usage, "input_tokens");
            var cached = Count(usage, "cache_read_input_tokens");
            var written = Count(usage, "cache_creation_input_tokens");
            var generated = Count(usage, "output_tokens");
            // Anthropic reports three disjoint input categories. The shared Aegis metric counts all of them.
            counters.LlmInputTokens.Add(fresh + cached + written);
            counters.LlmCachedInputTokens.Add(cached);
            counters.LlmCacheWriteTokens.Add(written);
            counters.LlmOutputTokens.Add(generated);
            if (ledger is not null)
            {
                ledger.Record(new(purpose, Provider, AnthropicMessage.String(response, "model") ?? requested ?? "", fresh, cached, written, generated,
                    usage.TryGetProperty("server_tool_use", out var used) && used.ValueKind == JsonValueKind.Object ? (int)Count(used, "web_search_requests") : 0, succeeded));
            }
            input += fresh;
            output += generated;
            read += cached;
            write += written;
            if (usage.TryGetProperty("server_tool_use", out var tools) && tools.ValueKind == JsonValueKind.Object)
            {
                searches += Count(tools, "web_search_requests");
                fetches += Count(tools, "web_fetch_requests");
            }
            return true;
        }
    }
}
