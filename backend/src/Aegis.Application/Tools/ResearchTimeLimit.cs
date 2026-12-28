// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Tools;

/// <summary>Research time limit of one turn or job. When it ends, the model keeps the turn but loses the web research tools.</summary>
public readonly record struct ResearchTimeLimit(TimeSpan Duration, bool AskDeeper)
{
    // Owner decision: a voice research stops after 2 minutes and offers a deeper one; everything else gets 10 minutes.
    public static readonly TimeSpan VoiceFirst = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Long = TimeSpan.FromMinutes(10);

    public static ResearchTimeLimit For(bool handsFree, bool deeper) =>
        handsFree && !deeper ? new(VoiceFirst, true) : new(Long, false);
}
