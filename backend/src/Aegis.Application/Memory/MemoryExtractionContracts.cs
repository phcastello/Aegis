// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Domain.Entities;

namespace Aegis.Application.Memory;

public sealed class MemoryAutomaticOptions
{
    public const int MaxClaims = 50;
    // Room for MaxClaims: measured about 280 output tokens per claim and 230 tokens per second. A shorter answer is cut and lost whole.
    public const int ClaimOutputTokens = 20000;
    public const int ClaimTimeoutSeconds = 110;
    public bool Enabled { get; set; } = true;
    /// <summary>AEGIS_MEMORY_CLAIMS_ENABLED: holds speech whose direction was unavailable until a positive sign.</summary>
    public bool ClaimsEnabled { get; set; }
    public string Model { get; set; } = "gpt-6-luna";
    public string ReasoningEffort { get; set; } = "low";
    public string BaseUrl { get; set; } = "https://api.openai.com";
    public string ApiKey { get; set; } = "";
    /// <summary>AEGIS_OWNER_NAME: the owner's name as data for the claim extractor and the owner entity. Empty when unset.</summary>
    public string OwnerName { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;
    public int MaxOutputTokens { get; set; } = 2000;
    public int PollSeconds { get; set; } = 5;
}

public sealed record MemoryRecentMessage(string Role, string Content, Guid? MessageId = null);
public sealed record MemoryExtractionSource(Guid ConversationId, Guid UserMessageId, string Target,
    DateTimeOffset ObservedAt, IReadOnlyList<MemoryRecentMessage> Recent,
    Guid? JobId = null, Guid? LeaseId = null, IReadOnlyList<MemoryRecentMessage>? Later = null);
public sealed record MemoryExtractionMemory(string Ref, MemoryRecord Record, string Source = "semantic");
public sealed record MemoryExtractionRelation(string Ref, MemoryRelation Relation, string SubjectName, string ObjectName);
public sealed record MemoryExtractionInput(string Target, IReadOnlyList<MemoryRecentMessage> Recent,
    IReadOnlyList<MemoryExtractionMemory> ExistingMemories,
    IReadOnlyList<MemoryExtractionRelation> ExistingRelations,
    IReadOnlyList<string> ExistingPredicates);
public sealed record MemoryExtractionOutput(IReadOnlyList<MemoryExtractionCandidate> Candidates);
public sealed record MemoryExtractionCandidate(string Content, string Action, string? ExistingMemoryRef,
    DateTimeOffset? TransitionAt, DateTimeOffset? ValidFrom, DateTimeOffset? ValidUntil,
    IReadOnlyList<MemoryExtractionEntity> Entities, IReadOnlyList<MemoryExtractionRelationAction> Relations);
public sealed record MemoryExtractionEntity(string Key, string Mention, string CanonicalName, string? EntityType,
    IReadOnlyList<string> Aliases);
public sealed record MemoryExtractionRelationAction(string Action, string? ExistingRelationRef,
    string? SubjectKey, string? Predicate, string? ObjectKey,
    DateTimeOffset? ValidFrom, DateTimeOffset? ValidUntil, DateTimeOffset? CloseAt);
public sealed record MemoryExtractionSummary(int Candidates, int Created, int Reinforced, int Corrected,
    int Transitioned, int GraphMutations, int Skipped,
    IReadOnlyDictionary<string, int>? SkipReasons = null, MemoryExtractionTrace? Trace = null);

// Enough to explain a wrong link later, with ids only: never texts, prompts or answers.
public sealed record MemoryExtractionTrace(string? Model, IReadOnlyList<Guid> OfferedEntities, IReadOnlyList<Guid> OfferedClaims,
    int SecondReadings, IReadOnlyList<MemoryExtractionTraceClaim> Claims);
public sealed record MemoryExtractionTraceClaim(Guid? ClaimId, string Outcome, IReadOnlyList<MemoryExtractionTraceLink> People, bool SentenceChanged);
// First and Second: the entity each reading chose. Verdict: clear, ambiguous, none, failed, or null when no second reading was needed.
public sealed record MemoryExtractionTraceLink(Guid? First, string FirstIdentity, string? Verdict, Guid? Second, Guid? EntityId, string Link);

public interface IMemoryExtractionClient
{
    Task<MemoryExtractionOutput> ExtractAsync(MemoryExtractionInput input, CancellationToken ct);
}

public interface IMemoryExtractionJobStore
{
    Task<MemoryExtractionJob?> ClaimAsync(DateTimeOffset now, TimeSpan lease, CancellationToken ct);
    Task<MemoryExtractionSource?> ReadSourceAsync(MemoryExtractionJob job, CancellationToken ct);
    Task<bool> CompleteAsync(MemoryExtractionJob job, MemoryExtractionSummary summary, DateTimeOffset now, CancellationToken ct);
    Task<bool> FailAsync(MemoryExtractionJob job, string code, DateTimeOffset now, TimeSpan? delay, CancellationToken ct);
}

public sealed class MemoryExtractionException(string code, bool retryable = true) : Exception(code)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
}
