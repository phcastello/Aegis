// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Domain.Entities;
// Last announced metadata; presence and eligibility belong to the active connection.
public sealed class NodeCapabilitySnapshot
{
    private NodeCapabilitySnapshot() { }
    public NodeCapabilitySnapshot(Guid nodeId, string name, int version) { NodeId = nodeId; Name = name; Version = version; }
    public Guid NodeId { get; private set; }
    public string Name { get; private set; } = "";
    public int Version { get; private set; }
}
