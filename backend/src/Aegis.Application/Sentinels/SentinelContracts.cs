// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Sentinels;

public sealed class SentinelException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

// Supply a stable connector entry point. Notices persist in the conversation.
public sealed record SentinelSourceAuthentication(string SourceName, Uri? ReconnectUrl = null);

public sealed class SentinelSourceException(string code, SentinelSourceAuthentication? authentication = null) : Exception(code)
{
    public string Code { get; } = code;
    public SentinelSourceAuthentication? Authentication { get; } = authentication;
}

public sealed record SentinelObservation(string Id, string ThreadKey, DateTimeOffset ObservedAt,
    string Subject, string Sender, string Text, bool? IsRead, string? Url, bool IsStateOnly = false,
    SentinelConfirmedFact? ConfirmedFact = null, string? SilentReason = null,
    // Further facts told in the same notice: the worker records each as told, so it is not repeated.
    IReadOnlyList<SentinelConfirmedFact>? JoinedFacts = null);

public sealed record SentinelEvidenceLink(string Publisher, string OriginGroup, string Url);
public sealed record SentinelConfirmedFact(string FactKey, string MaterialKey, IReadOnlyList<SentinelEvidenceLink> Links);
public sealed record SentinelKnownFact(string FactKey, string MaterialKey, string? ReferenceUrl, DateTimeOffset ObservedAt);
// DecidedObservationIds is filled only for weather_alert: the source skips alerts that already have a final decision.
public sealed record SentinelSourceContext(string Objective, IReadOnlyList<SentinelKnownFact> RecentNotices, int AvailableNotices,
    IReadOnlySet<string>? DecidedObservationIds = null, int IntervalMinutes = 1440);

// Round is the recorded outcome of a source round (reason code), when the source reports one.
// Incident is a reason the owner must hear once (the source is not working); the worker tells it in the conversation.
public sealed record SentinelSourceBatch(string Cursor, IReadOnlyList<SentinelObservation> Observations,
    bool HasMore = false, bool Rebaselined = false, string? Round = null, IReadOnlyList<string>? SpamMessageIds = null,
    DateTimeOffset? RecheckAt = null, string? Incident = null);

public interface ISentinelSource
{
    string Kind { get; }
    Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, CancellationToken ct);
    Task<SentinelObservation?> RecheckAsync(SentinelObservation prior, CancellationToken ct);
}

// A source can select a small batch using the owner's brief and previously delivered facts.
public interface IContextualSentinelSource : ISentinelSource
{
    Task<SentinelSourceBatch> ReadAsync(string? cursor, DateTimeOffset? lastSyncedAt, SentinelSourceContext context, CancellationToken ct);
}

public sealed record SentinelRoundView(string Outcome, string Reason, DateTimeOffset At);

public sealed record SentinelView(Guid Id, string Objective, IReadOnlyList<string> Sources, int IntervalMinutes,
    string State, DateTimeOffset? NextRunAt, string? LastError, bool IsGeneral = false, DateTimeOffset? EndsAt = null,
    SentinelRoundView? LastRound = null, int? MaxNoticesPerDay = null);

public sealed record SentinelHistoryItem(Guid Id, string Source, DateTimeOffset ObservedAt, DateTimeOffset DecidedAt,
    string Outcome, string Reason, bool? IsRead, string Completion, DateTimeOffset? AcknowledgedAt,
    string? ReferenceUrl, DateTimeOffset? RecheckAt, Guid? MessageId);

// What the initiative has been looking into, in plain words: Recent is newest first; Covered and Pool measure the memory rotation.
// PassSince is the local day the present pass began; Late says a memory has waited longer than BoundDays, or the routine look is overdue.
// MemoryChars is the text the rotation must read and ReadableChars what it can read inside the bound; TooBig says the first is more than the second.
// LongestWaitDays is how long the memory that has waited longest has gone without being shown, as far as the cursor knows.
// While the initiative is paused or off, NextRunAt is null and Late is false.
// Subjects is the same list as Recent with each part apart (the public question only when it was researched), for the settings screen.
public sealed record InitiativeStatus(IReadOnlyList<string> Recent, DateTimeOffset? NextRunAt, int Covered, int Pool, string? Problem,
    IReadOnlyList<string>? Looks = null, DateOnly? PassSince = null, bool Late = false, int BoundDays = 0,
    IReadOnlyList<InitiativeSubject>? Subjects = null, int MemoryChars = 0, int ReadableChars = 0, bool TooBig = false, int? LongestWaitDays = null);

// Waiting: a notice was found and is held until the conversation ends, so it was not told yet.
public sealed record InitiativeSubject(string Subject, string? Question, DateOnly Date, bool Told, string Why, DateOnly? Next, bool Waiting = false);

public interface ISentinelService
{
    Task<SentinelView> CreateAsync(Guid conversationId, string objective, IReadOnlyList<string> sources,
        int? intervalMinutes, CancellationToken ct, DateTimeOffset? endsAt = null, int? maxNoticesPerDay = null);
    Task<SentinelView> EnableGeneralGmailAsync(CancellationToken ct);
    Task<SentinelView> EnableTechnologyNewsAsync(string? interests, CancellationToken ct);
    Task<IReadOnlyList<SentinelView>> ListAsync(CancellationToken ct);
    Task<SentinelView> UpdateAsync(Guid id, string? objective, IReadOnlyList<string>? sources,
        int? intervalMinutes, string? state, CancellationToken ct, DateTimeOffset? endsAt = null,
        int? maxNoticesPerDay = null, bool clearNoticeLimit = false);
    Task<InitiativeStatus?> InitiativeStatusAsync(Guid id, CancellationToken ct) => Task.FromResult<InitiativeStatus?>(null);
    Task<IReadOnlyList<SentinelHistoryItem>> HistoryAsync(Guid id, int limit, CancellationToken ct);
    Task<SentinelHistoryItem> AcknowledgeAsync(Guid id, Guid decisionId, CancellationToken ct);
}

// Sources can move a durable periodic run forward when their own event transport reports a change.
public interface ISentinelScheduler
{
    Task RequestRunAsync(Guid sentinelId, string source, DateTimeOffset when, CancellationToken ct);
}

// Scheduled tasks are the "task" source: any interval up to 31 days, no daily limit unless the owner sets one in chat.
public static class SentinelTasks
{
    public const string SourceKind = "task";
    public const int DefaultIntervalMinutes = 1440;
    public const int MaximumIntervalMinutes = 44_640;
    // Intervals below this are accepted, but the tool result asks the model to warn the owner.
    public const int QuietIntervalMinutes = 60;
    // The initiative looks at most this many times a local day, whatever interval the owner asks for.
    public const int InitiativeMaximumLooks = 5;
    public const int ActiveCountWarning = 10;
    public const int MaximumNoticesPerDay = 1000;
}
