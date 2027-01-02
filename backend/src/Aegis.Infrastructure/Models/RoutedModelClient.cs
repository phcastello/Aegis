// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Runtime.CompilerServices;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aegis.Infrastructure.Models;

internal static class ProviderFailure
{
    public static bool IsTransient(Exception error, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        if (error is LlmRequestException request)
        {
            if (request.PreventFallback) return false;
            if (IsOutOfCredit(request)) return true;
            if (request.AuditData.HttpStatusCode is int status) return Retryable(status);
            return request.InnerException is { } cause && IsTransient(cause, ct);
        }
        return error switch
        {
            ProviderHttpException when IsOutOfCredit(error) => true,
            HttpRequestException { StatusCode: { } status } => Retryable((int)status),
            HttpRequestException or OperationCanceledException or TimeoutException => true,
            _ => false
        };
    }

    public static bool IsOutOfCredit(Exception? error) => error switch
    {
        ProviderHttpException refused => ProviderErrors.IsOutOfCredit(refused),
        LlmRequestException request => IsOutOfCredit(request.InnerException),
        _ => false
    };

    private static bool Retryable(int status) => status is 408 or 429 or >= 500 and <= 599;
}

/// <summary>One opt-in failover before a turn produces any observable output. Continuations
/// stay with the original provider, even when it was the fallback.</summary>
internal sealed class RoutedModelClient(
    IOptions<AiProviderOptions> options, Func<string, IAegisModelClient> resolve,
    ILogger<RoutedModelClient> logger, ProviderCreditState? credit = null) : IAegisModelClient
{
    private readonly AiProviderOptions route = options.Value;

    private IAegisModelClient Primary(ModelToolRequest request)
    {
        var name = request.ContinuationProvider ?? route.DefaultProvider;
        if (name != route.DefaultProvider && name != route.FallbackProvider)
            throw new InvalidOperationException("The continuation provider is not configured.");
        return resolve(name);
    }

    private bool CanSwitch(ModelToolRequest request, Exception error, CancellationToken ct) =>
        route.FallbackProvider is not null && request.ContinuationProvider is null &&
        request.PreviousResponseId is null && request.ToolOutputs is not { Count: > 0 } &&
        ProviderFailure.IsTransient(error, ct);

    private void Answered(ModelToolRequest request)
    {
        // A continuation pinned to the reserve says nothing about the main account.
        if ((request.ContinuationProvider ?? route.DefaultProvider) == route.DefaultProvider) credit?.MainAnswered();
    }

    private IAegisModelClient Fallback(Exception error)
    {
        credit?.Switched(error);
        logger.LogWarning("AI provider unavailable or out of credit. Switching from {Primary} to {Fallback} for this turn.",
            route.DefaultProvider, route.FallbackProvider);
        return resolve(route.FallbackProvider!);
    }

    public async Task<ModelToolResponse> RespondWithToolsAsync(ModelToolRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var response = await Primary(request).RespondWithToolsAsync(request, cancellationToken);
            Answered(request);
            return response;
        }
        catch (Exception error) when (CanSwitch(request, error, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await Fallback(error).RespondWithToolsAsync(request, cancellationToken);
        }
    }

    public async IAsyncEnumerable<ModelToolStreamChunk> RespondWithToolsStreamAsync(
        ModelToolRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Only opening the stream is eligible. Never replay after text, status, tools or speech.
        IAsyncEnumerator<ModelToolStreamChunk>? stream = null;
        bool hasItem;
        Exception? failure = null;
        try
        {
            stream = Primary(request).RespondWithToolsStreamAsync(request, cancellationToken).GetAsyncEnumerator(cancellationToken);
            hasItem = await stream.MoveNextAsync();
            Answered(request);
        }
        catch (Exception error)
        {
            if (stream is not null) await stream.DisposeAsync();
            if (!CanSwitch(request, error, cancellationToken)) throw;
            stream = null;
            failure = error;
            hasItem = false;
        }

        if (stream is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await foreach (var chunk in Fallback(failure!).RespondWithToolsStreamAsync(request, cancellationToken))
                yield return chunk;
            yield break;
        }

        await using (stream)
        {
            while (hasItem)
            {
                yield return stream.Current;
                hasItem = await stream.MoveNextAsync();
            }
        }
    }
}
