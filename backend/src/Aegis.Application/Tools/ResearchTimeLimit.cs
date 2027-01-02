// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Tools;

/// <summary>Research time limit of one turn or job. When it ends, the model keeps the turn but loses the web research tools.</summary>
public readonly record struct ResearchTimeLimit(TimeSpan Duration, bool AskDeeper)
{
    // Owner decision: a voice research stops after 20 seconds and offers a deeper one; everything else gets 10 minutes.
    public static readonly TimeSpan VoiceFirst = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan Long = TimeSpan.FromMinutes(10);

    // Safety bound of a whole answer (typed turn or research job). It is above Long, so the research limit only removes
    // the tools and the answer still ends by itself; this bound is for work that never finishes.
    public static readonly TimeSpan SafetyBound = TimeSpan.FromMinutes(20);

    // The one sentence saved when the safety bound passes; it follows any text already written, or stands alone.
    public const string SafetyBoundNotice = "Passei do tempo limite e esta resposta ficou incompleta.";

    public static string WithSafetyNotice(string? written) =>
        string.IsNullOrWhiteSpace(written) ? SafetyBoundNotice : written.TrimEnd() + "\n\n" + SafetyBoundNotice;

    // The one sentence saved when a typed answer fails after the app left or the server stopped.
    public const string FailureNotice = "Tive um problema e não consegui terminar esta resposta.";

    public static string WithFailureNotice(string? written) =>
        string.IsNullOrWhiteSpace(written) ? FailureNotice : written.TrimEnd() + "\n\n" + FailureNotice;

    public static ResearchTimeLimit For(bool handsFree, bool deeper) =>
        handsFree && !deeper ? new(VoiceFirst, true) : new(Long, false);
}
