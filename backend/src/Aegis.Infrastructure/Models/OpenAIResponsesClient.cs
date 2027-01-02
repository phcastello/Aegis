// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Llm;
using Aegis.Application.Chat;
using Aegis.Application.Models;
using Aegis.Application.Observability;
using Aegis.Application.Voice;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Aegis.Infrastructure.Models;

public sealed class OpenAIResponsesClient(
    HttpClient httpClient,
    IOptions<OpenAIOptions> options,
    AegisMetrics metrics,
    ILogger<OpenAIResponsesClient> logger,
    IWebSearchUsageRecorder? webSearchUsage = null,
    IModelUsageLedger? ledger = null) : IAegisModelClient
{
    private const string Provider = "openai";
    private const string FinalAnswerPhase = "final_answer";
    private static readonly Regex PythonToolResponse = new(
        @"""name""\s*:\s*""(?:run_python|delegate_python)""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<ModelToolResponse> RespondWithToolsAsync(
        ModelToolRequest request,
        CancellationToken cancellationToken = default)
    {
        var model = ChooseModel();
        var call = new ModelUsageCall(ledger, request.Request.UsePurpose, Provider, model);
        var payload = CreateRequestPayload(
            request.Request with { Purpose = ModelPurpose.Chat },
            model,
            stream: false,
            request.Tools,
            request.PreviousResponseId,
            request.ToolOutputs,
            request.InputItems, request.NativeSearchActionBudget);
        var requestPayloadJson = JsonSerializer.Serialize(payload, JsonOptions);
        var realPayloadJson = requestPayloadJson;
        requestPayloadJson = JsonSerializer.Serialize(CreateRequestPayload(
            request.Request with { Purpose = ModelPurpose.Chat,
                InputItems = request.Request.AuditInputItems ?? request.Request.InputItems },
            model, stream: false, request.Tools, request.PreviousResponseId,
            request.ToolOutputs, request.AuditInputItems ?? request.Request.AuditInputItems, request.NativeSearchActionBudget), JsonOptions);
        TurnLatencyProfile.Mark("model.request_characters", realPayloadJson.Length);
        TurnLatencyProfile.Mark("model.request_start");
        metrics.LlmModelCalls.Add(1);
        var stopwatch = Stopwatch.StartNew();
        int? httpStatusCode = null;
        string? responseBody = null;
        var usageCollector = new WebSearchUsageCollector(webSearchUsage);

        try
        {
            using var requestMessage = CreateHttpRequest(realPayloadJson);
            using var response = await httpClient.SendAsync(requestMessage, cancellationToken);
            httpStatusCode = (int)response.StatusCode;
            responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            TurnLatencyProfile.Mark("model.response_complete");

            if (!response.IsSuccessStatusCode)
            {
                await usageCollector.ObserveFailureBodyAsync(responseBody);
                call.Abandon();
                throw new InvalidOperationException($"Model tool request failed with HTTP {httpStatusCode}.");
            }

            using var document = JsonDocument.Parse(responseBody);
            await usageCollector.ObserveResponseAsync(document.RootElement);
            RecordUsage(document.RootElement, request.Request.UsePurpose, call);
            var content = ExtractOutputText(document.RootElement);
            var toolCalls = ExtractToolCalls(document.RootElement);
            stopwatch.Stop();
            var responseModel = ExtractResponseModel(document.RootElement, model);

            return new ModelToolResponse(
                content.Trim(),
                Provider,
                responseModel,
                ModelPurpose.Chat,
                toolCalls,
                ExtractOutputItems(document.RootElement),
                ExtractResponseId(document.RootElement),
                BuildMetadataJson(ModelPurpose.Chat, request.Request.Metadata, document.RootElement),
                new LlmRequestAuditData(
                    Provider,
                    responseModel,
                    Success: true,
                    stopwatch.ElapsedMilliseconds,
                    requestPayloadJson,
                    httpStatusCode,
                    SafeAuditResponse(requestPayloadJson, responseBody),
                    FailureReason: null,
                    ErrorType: null));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not LlmRequestException)
        {
            stopwatch.Stop();
            throw CreateRequestException(
                exception,
                model,
                ModelPurpose.Chat,
                requestPayloadJson,
                httpStatusCode,
                responseBody,
                stopwatch.ElapsedMilliseconds);
        }
        finally
        {
            // Stop, timeout or transport error after the request left: still one (empty) row.
            call.Abandon();
        }
    }

    public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(
        ModelToolRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var call = new ModelUsageCall(ledger, request.Request.UsePurpose, Provider, ChooseModel());
        try
        {
            await foreach (var chunk in StreamAsync(request, call, cancellationToken)) yield return chunk;
        }
        finally
        {
            call.Abandon();
        }
    }

    private async IAsyncEnumerable<ModelToolStreamChunk> StreamAsync(
        ModelToolRequest request, ModelUsageCall call,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var model = ChooseModel();
        var payload = CreateRequestPayload(
            request.Request with { Purpose = ModelPurpose.Chat },
            model,
            stream: true,
            request.Tools,
            request.PreviousResponseId,
            request.ToolOutputs,
            request.InputItems, request.NativeSearchActionBudget);
        var requestPayloadJson = JsonSerializer.Serialize(payload, JsonOptions);
        var realPayloadJson = requestPayloadJson;
        requestPayloadJson = JsonSerializer.Serialize(CreateRequestPayload(
            request.Request with { Purpose = ModelPurpose.Chat,
                InputItems = request.Request.AuditInputItems ?? request.Request.InputItems },
            model, stream: true, request.Tools, request.PreviousResponseId,
            request.ToolOutputs, request.AuditInputItems ?? request.Request.AuditInputItems, request.NativeSearchActionBudget), JsonOptions);
        TurnLatencyProfile.Mark("model.request_characters", realPayloadJson.Length);
        TurnLatencyProfile.Mark("model.request_start");
        metrics.LlmModelCalls.Add(1);
        var responseBody = new StringBuilder();
        var completedResponseBody = new StringBuilder();
        var emittedContent = new StringBuilder();
        var stopwatch = Stopwatch.StartNew();
        int? httpStatusCode = null;
        HttpResponseMessage? response = null;
        JsonElement? completedResponse = null;
        string responseModel = model;
        var firstText = false;
        var firstArguments = false;
        var segmentParser = request.Tools.Any(t => t.Name == FinalSpeechSegments.ToolName) ? new FinalSpeechSegmentParser() : null;
        string? terminalItemId = null;
        var intentReaders = new Dictionary<string, ResearchIntentReader>(StringComparer.Ordinal);
        var functionItemIds = new HashSet<string>(StringComparer.Ordinal);
        var webSearchStates = new Dictionary<string, string>(StringComparer.Ordinal);
        var usageCollector = new WebSearchUsageCollector(webSearchUsage);
        var trackWebSearch = request.NativeSearchActionBudget.HasValue &&
            !request.Tools.Any(tool => tool.Name == HandsFreeDirection.IgnoreToolName);
        var researchEvidence = trackWebSearch ? new WebResearchStreamEvidence() : null;
        var outputPhasesByIndex = new Dictionary<int, string?>();
        var outputPhasesByItemId = new Dictionary<string, string?>(StringComparer.Ordinal);

        try
        {
            using var requestMessage = CreateHttpRequest(realPayloadJson);
            response = await httpClient.SendAsync(
                requestMessage,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            httpStatusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                responseBody.Append(await response.Content.ReadAsStringAsync(cancellationToken));
                await usageCollector.ObserveFailureBodyAsync(responseBody.ToString());
                call.Abandon();
                throw new InvalidOperationException($"Model tool stream request failed with HTTP {httpStatusCode}.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            response?.Dispose();
            throw;
        }
        catch (Exception exception) when (exception is not LlmRequestException &&
            !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            response?.Dispose();
            throw CreateRequestException(
                exception,
                model,
                ModelPurpose.Chat,
                requestPayloadJson,
                httpStatusCode,
                responseBody.ToString().TrimEnd(),
                stopwatch.ElapsedMilliseconds);
        }

        using (response)
        {
            Stream responseStream;
            try
            {
                responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw CreateRequestException(
                    exception,
                    model,
                    ModelPurpose.Chat,
                    requestPayloadJson,
                    httpStatusCode,
                    responseBody.ToString().TrimEnd(),
                    stopwatch.ElapsedMilliseconds);
            }

            await using (responseStream)
            using (var reader = new StreamReader(responseStream))
            {
                while (true)
                {
                    string? line;
                    try
                    {
                        line = await reader.ReadLineAsync(cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        throw CreateRequestException(
                            exception,
                            model,
                            ModelPurpose.Chat,
                            requestPayloadJson,
                            httpStatusCode,
                            responseBody.ToString().TrimEnd(),
                            stopwatch.ElapsedMilliseconds);
                    }

                    if (line is null)
                    {
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(line) ||
                        !line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var data = line["data:".Length..].Trim();
                    if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
                    {
                        break;
                    }

                    responseBody.AppendLine(data);
                    JsonDocument document;
                    try
                    {
                        document = JsonDocument.Parse(data);
                    }
                    catch (JsonException exception)
                    {
                        throw CreateRequestException(
                            exception,
                            model,
                            ModelPurpose.Chat,
                            requestPayloadJson,
                            httpStatusCode,
                            responseBody.ToString().TrimEnd(),
                            stopwatch.ElapsedMilliseconds);
                    }

                    using (document)
                    {
                        var root = document.RootElement;
                        var eventType = root.TryGetProperty("type", out var typeElement)
                            ? typeElement.GetString()
                            : null;
                        // Persist each provider-observed action before passing any status
                        // or token to the caller, even if the stream is later interrupted.
                        await usageCollector.ObserveEventAsync(root, eventType);

                        if (!firstArguments && eventType == "response.function_call_arguments.delta" &&
                            root.TryGetProperty("delta", out var argumentDelta) && !string.IsNullOrWhiteSpace(argumentDelta.GetString()))
                        {
                            firstArguments = true;
                            // Arguments are not speech. This mark only bounds the potential
                            // overlap; the terminal call still requires full validation.
                            TurnLatencyProfile.Mark("model.first_argument_delta");
                        }
                        if (eventType == "response.output_item.added" && root.TryGetProperty("item", out var calledItem) &&
                            calledItem.TryGetProperty("type", out var calledType) && calledType.GetString() == "function_call" &&
                            ResearchIntentReader.IsDelegationTool(calledItem.GetProperty("name").GetString()) &&
                            request.Tools.Any(t => t.Name == calledItem.GetProperty("name").GetString()))
                            intentReaders[calledItem.GetProperty("id").GetString()!] = new ResearchIntentReader();
                        if (eventType == "response.function_call_arguments.delta" && intentReaders.Count > 0 &&
                            root.TryGetProperty("item_id", out var intentItem) && intentItem.GetString() is { } intentItemId &&
                            intentReaders.TryGetValue(intentItemId, out var intentReader) &&
                            intentReader.Append(root.GetProperty("delta").GetString() ?? "") is { } earlyIntent)
                            yield return new ModelToolStreamChunk(null, false, [], [], EarlyIntent: earlyIntent);
                        if (segmentParser is not null && eventType == "response.output_item.added" &&
                            root.TryGetProperty("item", out var outputItem) &&
                            outputItem.TryGetProperty("type", out var outputType) && outputType.GetString() == "function_call")
                        {
                            var itemId = outputItem.GetProperty("id").GetString()!;
                            functionItemIds.Add(itemId);
                            if (functionItemIds.Count > 1) throw new InvalidOperationException("Parallel calls are forbidden for final speech.");
                            if (outputItem.GetProperty("name").GetString() == FinalSpeechSegments.ToolName) terminalItemId = itemId;
                        }
                        if (segmentParser is not null && terminalItemId is not null && eventType == "response.function_call_arguments.delta" &&
                            root.TryGetProperty("item_id", out var argumentItem) && argumentItem.GetString() == terminalItemId)
                        {
                            foreach (var segment in segmentParser.Append(root.GetProperty("delta").GetString() ?? ""))
                            {
                                TurnLatencyProfile.Mark("model.final_segment", segment.Length);
                                yield return new ModelToolStreamChunk(null, false, [], [], FinalSpeechSegment: segment);
                            }
                        }
                        if (trackWebSearch &&
                            ReadWebSearchStatus(root, eventType, webSearchStates) is { } searchStatus)
                        {
                            yield return new ModelToolStreamChunk(null, false, [], [], ToolStatus: searchStatus);
                        }
                        if (researchEvidence is not null)
                            foreach (var sources in researchEvidence.Observe(root, eventType))
                                yield return new ModelToolStreamChunk(null, false, [], [], WebResearchSources: sources);
                        TrackOutputItemPhase(root, outputPhasesByIndex, outputPhasesByItemId);

                        if (string.Equals(eventType, "response.output_text.delta", StringComparison.Ordinal) &&
                            root.TryGetProperty("delta", out var deltaElement))
                        {
                            var delta = deltaElement.GetString();
                            if (!string.IsNullOrEmpty(delta) &&
                                IsFinalAnswerTextDelta(root, outputPhasesByIndex, outputPhasesByItemId))
                            {
                                if (!firstText && !string.IsNullOrWhiteSpace(delta))
                                {
                                    firstText = true;
                                    TurnLatencyProfile.Mark("model.first_final_text_delta");
                                }
                                emittedContent.Append(delta);
                                yield return new ModelToolStreamChunk(
                                    delta,
                                    IsDone: false,
                                    ToolCalls: [],
                                    OutputItems: []);
                            }

                            continue;
                        }

                        if (string.Equals(eventType, "response.completed", StringComparison.Ordinal) &&
                            root.TryGetProperty("response", out var responseElement))
                        {
                            TurnLatencyProfile.Mark("model.response_complete");
                            completedResponse = responseElement.Clone();
                            responseModel = ExtractResponseModel(responseElement, model);
                            completedResponseBody.Append(responseElement.GetRawText());
                            continue;
                        }

                        if (string.Equals(eventType, "response.failed", StringComparison.Ordinal) ||
                            string.Equals(eventType, "error", StringComparison.Ordinal))
                        {
                            throw CreateRequestException(
                                new InvalidOperationException("Model tool stream failed."),
                                model,
                                ModelPurpose.Chat,
                                requestPayloadJson,
                                httpStatusCode,
                                responseBody.ToString().TrimEnd(),
                                stopwatch.ElapsedMilliseconds);
                        }
                    }
                }
            }
        }

        if (completedResponse is null)
        {
            throw CreateRequestException(
                new InvalidOperationException("Model tool stream ended without a completion event."),
                model,
                ModelPurpose.Chat,
                requestPayloadJson,
                httpStatusCode,
                responseBody.ToString().TrimEnd(),
                stopwatch.ElapsedMilliseconds);
        }

        var toolCalls = ExtractToolCalls(completedResponse.Value);
        RecordUsage(completedResponse.Value, request.Request.UsePurpose, call);
        if (toolCalls.Count == 0 && emittedContent.Length == 0)
        {
            var finalText = ExtractOutputText(completedResponse.Value);
            if (!string.IsNullOrEmpty(finalText))
                yield return new ModelToolStreamChunk(finalText, false, [], []);
        }

        stopwatch.Stop();
        var metadataJson = BuildMetadataJson(
            ModelPurpose.Chat,
            request.Request.Metadata,
            completedResponse.Value);
        var finalResponseBody = completedResponseBody.Length > 0
            ? completedResponseBody.ToString()
            : responseBody.ToString().TrimEnd();

        yield return new ModelToolStreamChunk(
            Content: null,
            IsDone: true,
            toolCalls,
            ExtractOutputItems(completedResponse.Value),
            ExtractResponseId(completedResponse.Value),
            Provider,
            responseModel,
            ModelPurpose.Chat,
            metadataJson,
            new LlmRequestAuditData(
                Provider,
                responseModel,
                Success: true,
                stopwatch.ElapsedMilliseconds,
                requestPayloadJson,
                httpStatusCode,
                SafeAuditResponse(requestPayloadJson, finalResponseBody),
                FailureReason: null,
                ErrorType: null));
    }

    private static ToolStatus? ReadWebSearchStatus(
        JsonElement root, string? eventType, IDictionary<string, string> states)
    {
        string? state = eventType switch
        {
            "response.web_search_call.in_progress" or "response.web_search_call.searching" => "started",
            "response.web_search_call.completed" => "completed",
            _ => null
        };
        string? itemId = null;
        if (state is not null && root.TryGetProperty("item_id", out var id) && id.ValueKind == JsonValueKind.String)
        {
            itemId = id.GetString();
        }
        else if (eventType == "response.output_item.done" &&
            root.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object &&
            item.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
            type.GetString() == "web_search_call" &&
            item.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String &&
            status.GetString() is "failed" or "incomplete" &&
            item.TryGetProperty("id", out var completedId) && completedId.ValueKind == JsonValueKind.String)
        {
            state = "failed";
            itemId = completedId.GetString();
        }
        if (state is null || string.IsNullOrWhiteSpace(itemId)) return null;

        if (states.TryGetValue(itemId, out var previous) &&
            (previous == state || previous is "completed" or "failed")) return null;
        states[itemId] = state;

        return new ToolStatus("web_search", state, state switch
        {
            "started" => "Pesquisando na web…",
            "completed" => "Busca concluída",
            _ => "Não foi possível concluir a busca"
        });
    }

    private HttpRequestMessage CreateHttpRequest(string requestPayloadJson)
    {
        var apiKey = options.Value.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("OPENAI_API_KEY is not configured.");
        }

        var request = new HttpRequestMessage(HttpMethod.Post, "v1/responses")
        {
            Content = new StringContent(requestPayloadJson, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        return request;
    }

    private void RecordUsage(JsonElement response, string purpose, ModelUsageCall call)
    {
        call.Finish();
        if (!response.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return;
        static long Read(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out var value) && value.TryGetInt64(out var count) ? count : 0;

        var inputTokens = Read(usage, "input_tokens");
        var outputTokens = Read(usage, "output_tokens");
        long cachedTokens = 0;
        long cacheWriteTokens = 0;
        metrics.LlmInputTokens.Add(inputTokens);
        metrics.LlmOutputTokens.Add(outputTokens);
        if (usage.TryGetProperty("input_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object)
        {
            cachedTokens = Read(details, "cached_tokens");
            cacheWriteTokens = Read(details, "cache_write_tokens");
            metrics.LlmCachedInputTokens.Add(cachedTokens);
            metrics.LlmCacheWriteTokens.Add(cacheWriteTokens);
        }
        var responseModel = response.TryGetProperty("model", out var model) ? model.GetString() : null;
        // OpenAI's input count includes the cached part; the ledger keeps the parts apart.
        ledger?.Record(new(purpose, Provider, responseModel ?? "", Math.Max(0, inputTokens - cachedTokens - cacheWriteTokens), cachedTokens,
            cacheWriteTokens, outputTokens));
        logger.LogInformation("OpenAI usage {Model}: {InputTokens} input, {CachedInputTokens} cached, {CacheWriteTokens} cache write, {OutputTokens} output tokens.",
            responseModel, inputTokens, cachedTokens, cacheWriteTokens, outputTokens);
    }

    private object CreateRequestPayload(
        ModelRequest request,
        string model,
        bool stream,
        IReadOnlyList<ModelToolDefinition>? tools,
        string? previousResponseId = null,
        IReadOnlyList<ModelToolOutput>? toolOutputs = null,
        IReadOnlyList<JsonElement>? inputItems = null,
        int? nativeSearchActionBudget = null)
    {
        var openAIOptions = options.Value;
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["aegis_version"] = "0.6.1",
            ["purpose"] = request.Purpose.ToString()
        };

        if (request.Metadata is not null)
        {
            foreach (var item in request.Metadata)
            {
                metadata[item.Key] = item.Value;
            }
        }

        object input = inputItems is { Count: > 0 }
            ? inputItems
            : toolOutputs is { Count: > 0 }
            ? toolOutputs.Select(output => new
            {
                type = "function_call_output",
                call_id = output.CallId,
                output = output.Output
            }).ToList()
            : request.InputItems is { Count: > 0 }
            ? request.InputItems
            : request.Input;

        // Hosted tools must not run before an undecided hands-free turn is accepted.
        var webSearchEnabled = nativeSearchActionBudget.HasValue &&
            !(tools?.Any(tool => tool.Name == HandsFreeDirection.IgnoreToolName) ?? false);
        var providerTools = tools?.OrderBy(tool => tool.Name, StringComparer.Ordinal).Select(tool => (object)new
        {
            type = "function",
            name = tool.Name,
            description = tool.Description,
            parameters = tool.ParametersSchema,
            strict = tool.Name is FinalSpeechSegments.ToolName or HandsFreeDirection.IgnoreToolName
        }).ToList();
        if (webSearchEnabled)
        {
            providerTools ??= [];
            providerTools.Add(new { type = "web_search" });
        }

        return new
        {
            model,
            input,
            instructions = request.ReplyStyleInstructions,
            reasoning = new { effort = openAIOptions.ChatReasoningEffort },
            prompt_cache_options = new { mode = "implicit" },
            stream,
            max_output_tokens = Math.Max(1, openAIOptions.MaxOutputTokens),
            store = openAIOptions.StoreResponses && !(tools?.Any(tool =>
                tool.Name is HandsFreeDirection.IgnoreToolName or VoiceInterruptionDecisionService.ToolName) ?? false),
            previous_response_id = string.IsNullOrWhiteSpace(previousResponseId) ? null : previousResponseId,
            service_tier = string.IsNullOrWhiteSpace(openAIOptions.ServiceTier)
                ? null
                : openAIOptions.ServiceTier,
            metadata,
            tools = providerTools,
            include = webSearchEnabled ? new[] { "web_search_call.action.sources" } : null,
            parallel_tool_calls = tools is { Count: > 0 } ? false : (bool?)null,
            tool_choice = providerTools is { Count: > 0 } ? "auto" : null
        };
    }

    private string ChooseModel()
    {
        return Normalize(options.Value.ChatModel, OpenAIOptions.DefaultChatModel);
    }

    private static string Normalize(string? value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    internal static string ExtractOutputText(JsonElement root)
    {
        if (root.TryGetProperty("output_text", out var outputTextElement) &&
            outputTextElement.ValueKind == JsonValueKind.String)
        {
            return outputTextElement.GetString() ?? string.Empty;
        }

        if (!root.TryGetProperty("output", out var outputElement) ||
            outputElement.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var outputItem in outputElement.EnumerateArray())
        {
            if (!IsFinalAnswerOutputItem(outputItem))
            {
                continue;
            }

            if (!outputItem.TryGetProperty("content", out var contentElement) ||
                contentElement.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var contentItem in contentElement.EnumerateArray())
            {
                if (contentItem.TryGetProperty("text", out var textElement) &&
                    textElement.ValueKind == JsonValueKind.String)
                {
                    builder.Append(textElement.GetString());
                }
            }
        }

        return builder.ToString();
    }

    private static void TrackOutputItemPhase(
        JsonElement root,
        IDictionary<int, string?> outputPhasesByIndex,
        IDictionary<string, string?> outputPhasesByItemId)
    {
        if (!root.TryGetProperty("item", out var itemElement) ||
            itemElement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!TryGetPhase(itemElement, out var phase))
        {
            return;
        }

        if (root.TryGetProperty("output_index", out var outputIndexElement) &&
            outputIndexElement.ValueKind == JsonValueKind.Number &&
            outputIndexElement.TryGetInt32(out var outputIndex))
        {
            outputPhasesByIndex[outputIndex] = phase;
        }

        if (itemElement.TryGetProperty("id", out var idElement) &&
            idElement.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(idElement.GetString()))
        {
            outputPhasesByItemId[idElement.GetString()!] = phase;
        }
    }

    private static bool IsFinalAnswerTextDelta(
        JsonElement root,
        IReadOnlyDictionary<int, string?> outputPhasesByIndex,
        IReadOnlyDictionary<string, string?> outputPhasesByItemId)
    {
        if (TryGetPhase(root, out var phase))
        {
            return IsFinalAnswerPhase(phase);
        }

        if (root.TryGetProperty("output_index", out var outputIndexElement) &&
            outputIndexElement.ValueKind == JsonValueKind.Number &&
            outputIndexElement.TryGetInt32(out var outputIndex) &&
            outputPhasesByIndex.TryGetValue(outputIndex, out phase))
        {
            return IsFinalAnswerPhase(phase);
        }

        if (root.TryGetProperty("item_id", out var itemIdElement) &&
            itemIdElement.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(itemIdElement.GetString()) &&
            outputPhasesByItemId.TryGetValue(itemIdElement.GetString()!, out phase))
        {
            return IsFinalAnswerPhase(phase);
        }

        return true;
    }

    private static bool IsFinalAnswerOutputItem(JsonElement outputItem)
    {
        return !TryGetPhase(outputItem, out var phase) || IsFinalAnswerPhase(phase);
    }

    private static bool TryGetPhase(JsonElement element, out string? phase)
    {
        phase = ExtractPhase(element);
        return phase is not null;
    }

    private static string? ExtractPhase(JsonElement element)
    {
        return element.TryGetProperty("phase", out var phaseElement) &&
            phaseElement.ValueKind == JsonValueKind.String
            ? phaseElement.GetString()
            : null;
    }

    private static bool IsFinalAnswerPhase(string? phase)
    {
        return string.Equals(phase, FinalAnswerPhase, StringComparison.Ordinal);
    }

    private static IReadOnlyList<ModelToolCall> ExtractToolCalls(JsonElement root)
    {
        if (!root.TryGetProperty("output", out var outputElement) ||
            outputElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var calls = new List<ModelToolCall>();
        foreach (var outputItem in outputElement.EnumerateArray())
        {
            if (!outputItem.TryGetProperty("type", out var typeElement) ||
                !string.Equals(typeElement.GetString(), "function_call", StringComparison.Ordinal))
            {
                continue;
            }

            var id = outputItem.TryGetProperty("call_id", out var callIdElement)
                ? callIdElement.GetString()
                : null;
            var name = outputItem.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString()
                : null;
            var argumentsText = outputItem.TryGetProperty("arguments", out var argumentsElement)
                ? argumentsElement.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(id) ||
                string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(argumentsText))
            {
                continue;
            }

            using var argumentsDocument = JsonDocument.Parse(argumentsText);
            calls.Add(new ModelToolCall(id, name, argumentsDocument.RootElement.Clone()));
        }

        return calls;
    }

    private static IReadOnlyList<JsonElement> ExtractOutputItems(JsonElement root)
    {
        if (!root.TryGetProperty("output", out var outputElement) ||
            outputElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return outputElement
            .EnumerateArray()
            .Select(item => item.Clone())
            .ToList();
    }

    private static string ExtractResponseModel(JsonElement root, string fallback)
    {
        return root.TryGetProperty("model", out var modelElement) &&
            modelElement.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(modelElement.GetString())
            ? modelElement.GetString()!
            : fallback;
    }

    private static string? ExtractResponseId(JsonElement root)
    {
        return root.TryGetProperty("id", out var idElement) &&
            idElement.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(idElement.GetString())
            ? idElement.GetString()
            : null;
    }

    private static string BuildMetadataJson(
        ModelPurpose purpose,
        IReadOnlyDictionary<string, string>? requestMetadata,
        JsonElement response)
    {
        JsonElement? usage = response.TryGetProperty("usage", out var usageElement)
            ? usageElement.Clone()
            : null;

        var metadata = new
        {
            provider = Provider,
            purpose = purpose.ToString(),
            requestMetadata,
            usage,
            responseId = response.TryGetProperty("id", out var idElement) ? idElement.GetString() : null,
            status = response.TryGetProperty("status", out var statusElement) ? statusElement.GetString() : null
        };

        return JsonSerializer.Serialize(metadata, JsonOptions);
    }

    private static LlmRequestException CreateRequestException(
        Exception exception,
        string model,
        ModelPurpose purpose,
        string requestPayloadJson,
        int? httpStatusCode,
        string? responseBody,
        long durationMilliseconds)
    {
        var failure = ProviderErrors.Describe(httpStatusCode, responseBody, exception);
        var auditData = new LlmRequestAuditData(
            Provider,
            model,
            Success: false,
            durationMilliseconds,
            requestPayloadJson,
            httpStatusCode,
            SafeAuditResponse(requestPayloadJson, responseBody),
            IsMemoryAudit(requestPayloadJson) || IsPythonAudit(requestPayloadJson, responseBody)
                ? "model_request_failed" : failure.Reason,
            failure.ErrorType);

        return new LlmRequestException(failure.Message, auditData, exception);
    }

    private static bool IsMemoryAudit(string payload) =>
        payload.Contains("[automatic_memory_context_redacted]", StringComparison.Ordinal) ||
        payload.Contains("[memory_tool_output_redacted]", StringComparison.Ordinal) ||
        payload.Contains("[memory_tool_arguments_redacted]", StringComparison.Ordinal);

    private static bool IsPythonAudit(string payload, string? response) =>
        payload.Contains("[python_tool_", StringComparison.Ordinal) ||
        (response is not null && PythonToolResponse.IsMatch(response));

    private static string? SafeAuditResponse(string payload, string? response)
    {
        if (response is null) return null;
        if (IsPythonAudit(payload, response)) return "[python_tool_response_redacted]";
        if (payload.Contains("[reminder_intervention_context_redacted]", StringComparison.Ordinal))
            return "[reminder_intervention_response_redacted]";
        return IsMemoryAudit(payload) ? "[memory_response_redacted]" : response;
    }
}
