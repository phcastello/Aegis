// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Models;

namespace Aegis.Application.Tools;

public interface IAegisToolLoop
{
    Task<ModelToolResponse> RunAsync(
        ModelRequest request,
        ToolExecutionContext context,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<ModelStreamChunk> StreamAsync(
        ModelRequest request,
        ToolExecutionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>Writes the provider's cache for the first round of a direct voice turn, without an answer.</summary>
    Task WarmVoiceAsync(ModelRequest request, ToolExecutionContext context, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
