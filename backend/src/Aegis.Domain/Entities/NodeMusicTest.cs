// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Domain.Entities;

/// <summary>Numbers of one "Teste com música" run on a phone. Never audio.</summary>
public sealed class NodeMusicTest
{
    public Guid Id { get; init; }
    public Guid NodeId { get; init; }
    public string Result { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; }
}
