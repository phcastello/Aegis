// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aegis.Application.Voice;

/// <summary>Starts the voice cache warm when the wake word is granted. Fire and forget, at most one warm per minute.</summary>
public sealed class VoiceWarmTrigger(IServiceScopeFactory scopes, ILogger<VoiceWarmTrigger> logger, TimeProvider? clock = null)
{
    private static readonly TimeSpan Throttle = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    private readonly TimeProvider timeProvider = clock ?? TimeProvider.System;
    private long lastAcceptedTicks = long.MinValue;

    public void Trigger()
    {
        var now = timeProvider.GetUtcNow().UtcTicks;
        while (true)
        {
            var last = Interlocked.Read(ref lastAcceptedTicks);
            if (last != long.MinValue && now - last < Throttle.Ticks) return;
            if (Interlocked.CompareExchange(ref lastAcceptedTicks, now, last) == last) break;
        }
        _ = Task.Run(WarmAsync);
    }

    private async Task WarmAsync()
    {
        try
        {
            using var scope = scopes.CreateScope();
            using var limit = new CancellationTokenSource(Limit);
            await scope.ServiceProvider.GetRequiredService<VoiceTurnWarmer>().WarmAsync(limit.Token);
        }
        catch (Exception)
        {
            // Never log request content: the warm only reports that it failed.
            logger.LogWarning("Aquecimento do cache de voz falhou; o turno segue normalmente.");
        }
    }
}
