// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Models;

/// <summary>Writes the provider's prompt cache for a request's shared prefix without generating an answer.</summary>
public interface IModelCacheWarmer
{
    Task WarmAsync(ModelToolRequest request, CancellationToken cancellationToken);
}
