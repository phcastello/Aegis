// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Nodes;
using Aegis.Application.Turns;
using Microsoft.Extensions.DependencyInjection;

namespace Aegis.Infrastructure.Nodes;

/// <summary>Sends answer status to every enabled phone that advertises it, by push; it never depends on where the question was asked.</summary>
public sealed class NodeAnswerWorkSink(IServiceScopeFactory scopes) : IAnswerWorkSink
{
    public async Task SendAsync(AnswerWorkSignal signal, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRegistry>();
        var background = scope.ServiceProvider.GetRequiredService<INodeBackgroundAvailability>();
        var push = scope.ServiceProvider.GetRequiredService<INodePushAnswerStatus>();
        // High priority only when the phone will post something the owner can see: the first notice and a ready answer.
        var visible = signal.Sequence == 1 || signal.Phase == "done";
        foreach (var node in (await nodes.ListForDeliveryAsync(ct)).Where(n => n.Enabled && n.RevokedAt is null &&
            n.Capabilities.Any(c => c.Name == NodeCapabilityCatalog.AnswerStatus && c.Version >= 1)))
            if (await background.HasRouteAsync(node.Id, ct)) await push.SendAnswerStatusAsync(node.Id, signal, visible, ct);
    }
}
