// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Models;

/// <summary>Writes the provider's prompt cache for a request's shared prefix without generating an answer.</summary>
public interface IModelCacheWarmer
{
    Task WarmAsync(ModelToolRequest request, CancellationToken cancellationToken);
}
