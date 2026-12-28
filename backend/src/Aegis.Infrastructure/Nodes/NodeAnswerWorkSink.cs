// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Nodes;
using Aegis.Application.Turns;
using Microsoft.Extensions.DependencyInjection;

namespace Aegis.Infrastructure.Nodes;

/// <summary>Sends answer status to every enabled phone that advertises it, by push; it never depends on where the question was asked.</summary>
public sealed class NodeAnswerWorkSink(IServiceScopeFactory scopes) : IAnswerWorkSink
{
    internal static bool HighPriority(AnswerWorkSignal signal) => signal.Sequence == 1 || AnswerWorkTracker.IsEnd(signal.Phase);

    public async Task SendAsync(AnswerWorkSignal signal, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRegistry>();
        var background = scope.ServiceProvider.GetRequiredService<INodeBackgroundAvailability>();
        var push = scope.ServiceProvider.GetRequiredService<INodePushAnswerStatus>();
        // High priority when the phone posts something the owner can see (the first notice, a ready answer) and for every end:
        // only an announced work gets an end, and a normal-priority end waits for the next Doze window with the ongoing notice still shown.
        // Trade-off: FCM can demote high-priority messages that do not lead to a visible notification; an end that only clears one is such a message.
        // The demotion only makes it normal priority again, which is the behaviour before this rule.
        var visible = HighPriority(signal);
        foreach (var node in (await nodes.ListForDeliveryAsync(ct)).Where(n => n.Enabled && n.RevokedAt is null &&
            n.Capabilities.Any(c => c.Name == NodeCapabilityCatalog.AnswerStatus && c.Version >= 1)))
            if (await background.HasRouteAsync(node.Id, ct)) await push.SendAnswerStatusAsync(node.Id, signal, visible, ct);
    }
}
