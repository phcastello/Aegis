// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Aegis.Domain.Entities;

public enum MemoryStatus { Active, Superseded, Forgotten }
public enum MemorySourceKind { ExplicitMemoryRequest, UserStatement, ToolObservation, Inference }
public enum MemoryProjectionTarget { Semantic, Graph }
public enum MemoryAggregateType { MemoryRecord, MemoryEntity, MemoryRelation }
public enum MemoryProjectionOperation { Upsert, Delete }
public enum MemoryProjectionStatus { Pending, Processing, Completed, Failed }
public enum MemoryExtractionStatus { Pending, Processing, Completed, Failed, Suppressed, Held }
public enum MemoryMode { Actual, Intended }
public enum MemoryCertainty { Firm, Tentative }
public enum MemoryBasis { Stated, Impression, Reported }
public enum MemoryTimePrecision { Exact, Approximate, Unknown }
public enum MemorySupersessionKind { Correction, Revision }
public enum MemoryParticipantLink { Resolved, Probable, Pending }
public enum MemoryClaimEffect { Refines, Satisfies, PartlyRealizes, Postpones, Approaches, Realizes, RealizesOtherWay, Replaces, Abandons, Contradicts }
public enum MemoryRestrictionKind { DoNotLearn, DoNotMention, ConversationOnly, ForgetLimit }
// Short code kept after erasure; the reason never carries text.
public enum MemoryForgetReason { OwnerRequest }

public static class MemoryText
{
    public const int MaxContentLength = 2000;
    public static string Clean(string value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("O texto não pode estar vazio.");
        var clean = Regex.Replace(value.Trim().Normalize(NormalizationForm.FormKC), @"\s+", " ");
        if (clean.Length > maxLength) throw new ArgumentException($"O texto excede {maxLength} caracteres.");
        return clean;
    }
    public static string Normalize(string value, int maxLength) => Clean(value, maxLength).ToUpperInvariant();
    public static string NormalizePredicate(string value)
    {
        var clean = Clean(value, 80);
        var snake = Regex.Replace(clean, "([a-z0-9])([A-Z])", "$1_$2");
        snake = Regex.Replace(snake, @"[\s-]+", "_").ToUpperInvariant();
        if (snake.Length > 80 || !Regex.IsMatch(snake, "^[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)*$"))
            throw new ArgumentException("Predicate deve usar UPPER_SNAKE_CASE.");
        return snake;
    }
    public static string Hash(string normalized) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
}

// Attributes that tell apart claims with the same text (seção 2 do contrato).
public sealed record MemoryClaimAttributes(MemoryMode Mode, MemoryCertainty Certainty, MemoryBasis Basis,
    Guid? AttributedEntityId, string? AttributedText, string? Condition, string? TimeText, MemoryTimePrecision TimePrecision);

public sealed record MemoryClaimParticipantKey(Guid? EntityId, string Role, string? NormalizedMention);

public static class MemoryClaimIdentity
{
    // Same text stated as fact never merges with the same text reported by someone else.
    public static string Hash(string content, IEnumerable<MemoryClaimParticipantKey> participants, MemoryClaimAttributes attributes)
    {
        var parts = participants
            .Select(p => $"{p.EntityId?.ToString() ?? "-"}|{p.Role}|{(p.EntityId is null ? p.NormalizedMention : "")}")
            .OrderBy(x => x, StringComparer.Ordinal);
        var canonical = string.Join("\u001f", new[]
        {
            MemoryText.Normalize(content, MemoryText.MaxContentLength), attributes.Mode.ToString(), attributes.Certainty.ToString(),
            attributes.Basis.ToString(), attributes.AttributedEntityId?.ToString() ?? "-", attributes.AttributedText is null ? "" : MemoryText.Normalize(attributes.AttributedText, MemoryText.MaxContentLength),
        }.Concat(parts));
        return MemoryText.Hash(canonical);
    }
    // Erased rows keep a random value: it neither recovers the text nor matches it.
    public static string Erased() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}

public sealed class MemoryRecord : AuditableEntity
{
    private MemoryRecord() { }
    public MemoryRecord(string content, DateTimeOffset? validFrom, DateTimeOffset? validUntil, DateTimeOffset now, MemoryClaimAttributes? attributes = null)
    {
        if (validFrom is not null && validUntil is not null && validUntil <= validFrom) throw new ArgumentException("Intervalo de validade inválido.");
        InitializeAudit(now);
        Content = MemoryText.Clean(content, MemoryText.MaxContentLength);
        ContentHash = MemoryText.Hash(MemoryText.Normalize(Content, MemoryText.MaxContentLength));
        ValidFrom = validFrom?.ToUniversalTime(); ValidUntil = validUntil?.ToUniversalTime();
        Status = MemoryStatus.Active; Revision = 1;
        LineageId = Id;
        if (attributes is not null) SetAttributes(attributes);
    }
    private void SetAttributes(MemoryClaimAttributes a)
    {
        Mode = a.Mode; Certainty = a.Certainty; Basis = a.Basis;
        AttributedEntityId = a.AttributedEntityId; AttributedText = a.AttributedText?.Trim();
        Condition = a.Condition?.Trim(); TimeText = a.TimeText?.Trim(); TimePrecision = a.TimePrecision;
    }
    public string Content { get; private set; } = "";
    public string ContentHash { get; private set; } = "";
    public MemoryStatus Status { get; private set; }
    public DateTimeOffset? ValidFrom { get; private set; }
    public DateTimeOffset? ValidUntil { get; private set; }
    public DateTimeOffset? SupersededAt { get; private set; }
    public Guid? SupersededById { get; private set; }
    public DateTimeOffset? ForgottenAt { get; private set; }
    public int Revision { get; private set; }
    public Guid? LineageId { get; private set; }
    public MemoryMode? Mode { get; private set; }
    public MemoryCertainty? Certainty { get; private set; }
    public MemoryBasis? Basis { get; private set; }
    public Guid? AttributedEntityId { get; private set; }
    public string? AttributedText { get; private set; }
    public string? Condition { get; private set; }
    public string? TimeText { get; private set; }
    public MemoryTimePrecision? TimePrecision { get; private set; }
    public MemorySupersessionKind? SupersessionKind { get; private set; }
    public MemoryForgetReason? ForgetReason { get; private set; }
    public DateTimeOffset? LastConfirmedAt { get; private set; }
    public string? ClaimIdentityHash { get; private set; }
    public void SetClaimIdentityHash(string hash) => ClaimIdentityHash = hash;
    public void Supersede(Guid replacementId, DateTimeOffset now, MemorySupersessionKind? kind = null)
    {
        if (Status != MemoryStatus.Active || replacementId == Id) throw new InvalidOperationException("Memória não pode ser substituída.");
        Status = MemoryStatus.Superseded; SupersededAt = now; SupersededById = replacementId; SupersessionKind = kind; Revision++; Touch(now);
    }
    public bool CloseValidity(DateTimeOffset at, DateTimeOffset now)
    {
        at = at.ToUniversalTime();
        if (Status != MemoryStatus.Active || ValidFrom is not null && at <= ValidFrom || ValidUntil is not null && ValidUntil != at)
            throw new InvalidOperationException("Memória não pode ser fechada nesse instante.");
        if (ValidUntil == at) return false;
        ValidUntil = at; Revision++; Touch(now); return true;
    }
    // Bitemporal change: the old row is superseded and a new row takes the change. A null content keeps the text.
    // Without attributes the new row keeps the old provenance, unknown included. The new row starts its own lineage:
    // the store calls JoinLineage once the old row has left Active, because the database allows one active row per lineage.
    public MemoryRecord Revise(MemorySupersessionKind kind, DateTimeOffset now, string? content, DateTimeOffset? validFrom, DateTimeOffset? validUntil,
        MemoryClaimAttributes? attributes = null)
    {
        var from = validFrom?.ToUniversalTime(); var until = validUntil?.ToUniversalTime();
        if (Status != MemoryStatus.Active || from is not null && until is not null && until <= from)
            throw new InvalidOperationException("Memória não pode ser revisada nesse instante.");
        var next = new MemoryRecord(content ?? Content, from, until, now, attributes);
        if (attributes is null) next.CopyProvenanceFrom(this);
        Supersede(next.Id, now, kind);
        return next;
    }
    public void JoinLineage(Guid lineageId) => LineageId = lineageId;
    private void CopyProvenanceFrom(MemoryRecord source)
    {
        Mode = source.Mode; Certainty = source.Certainty; Basis = source.Basis; AttributedEntityId = source.AttributedEntityId;
        AttributedText = source.AttributedText; Condition = source.Condition; TimeText = source.TimeText; TimePrecision = source.TimePrecision;
    }
    public MemoryClaimAttributes ToAttributes() => new(Mode ?? MemoryMode.Actual, Certainty ?? MemoryCertainty.Firm,
        Basis ?? MemoryBasis.Stated, AttributedEntityId, AttributedText, Condition, TimeText, TimePrecision ?? MemoryTimePrecision.Unknown);
    // The time of the owner's statement (the message instant). A late older message never moves the confirmation back.
    public void ConfirmedByOwner(DateTimeOffset now) { LastConfirmedAt = LastConfirmedAt is { } last && last > now ? last : now; Touch(now); }
    public bool Forget(DateTimeOffset now)
    {
        if (Status == MemoryStatus.Forgotten) return false;
        if (Status != MemoryStatus.Active) throw new InvalidOperationException("Memória não está vigente.");
        Status = MemoryStatus.Forgotten; ForgottenAt = now; Revision++; Touch(now); return true;
    }
    // Storage-level erasure of one version. Keeps ids, dates and status; removes every text and the hash.
    // Decided by the text: a version forgotten earlier still holds its text. Its first forgetting date is kept.
    public bool Erase(DateTimeOffset now, MemoryForgetReason reason)
    {
        if (Content.Length == 0) return false;
        if (Status == MemoryStatus.Active) Status = MemoryStatus.Forgotten;
        Content = ""; ContentHash = MemoryClaimIdentity.Erased(); ClaimIdentityHash = null;
        AttributedText = null; Condition = null; TimeText = null;
        ForgottenAt ??= now; ForgetReason = reason; Revision++; Touch(now); return true;
    }
}

public sealed class MemoryEvidence : AuditableEntity
{
    private MemoryEvidence() { }
    public MemoryEvidence(Guid memoryId, MemorySourceKind sourceKind, Guid? conversationId, Guid? messageId, DateTimeOffset observedAt, DateTimeOffset now)
    {
        InitializeAudit(now); MemoryId = memoryId; SourceKind = sourceKind;
        SourceConversationId = conversationId; SourceMessageId = messageId; ObservedAt = observedAt;
    }
    public Guid MemoryId { get; private set; }
    public MemorySourceKind SourceKind { get; private set; }
    public Guid? SourceConversationId { get; private set; }
    public Guid? SourceMessageId { get; private set; }
    public DateTimeOffset ObservedAt { get; private set; }
}

public sealed class MemoryEntity : AuditableEntity
{
    private MemoryEntity() { }
    public MemoryEntity(string name, string? entityType, DateTimeOffset now)
    {
        InitializeAudit(now); CanonicalName = MemoryText.Clean(name, 200);
        NormalizedName = MemoryText.Normalize(name, 200);
        EntityType = entityType is null ? null : MemoryText.Normalize(entityType, 40); Revision = 1;
    }
    public string CanonicalName { get; private set; } = "";
    public string NormalizedName { get; private set; } = "";
    public string? EntityType { get; private set; }
    public int Revision { get; private set; }
    public DateTimeOffset? RetiredAt { get; private set; }
    public bool IsOwner { get; private set; }
    public Guid? MergedIntoId { get; private set; }
    public DateTimeOffset? MergedAt { get; private set; }
    public void AliasChanged(DateTimeOffset now) { Revision++; Touch(now); }
    public void Retire(DateTimeOffset now) { if (RetiredAt is null) { RetiredAt = now; Revision++; Touch(now); } }
    public void MarkOwner(DateTimeOffset now) { if (!IsOwner) { IsOwner = true; Revision++; Touch(now); } }
    // Merge points to the target and changes no owner. Cycle checks belong to the store, which sees the whole chain.
    public void MergeInto(Guid targetId, DateTimeOffset now)
    {
        if (targetId == Id) throw new InvalidOperationException("Entidade não pode ser unida a si mesma.");
        MergedIntoId = targetId; MergedAt = now; Revision++; Touch(now);
    }
    public void Unmerge(DateTimeOffset now) { if (MergedIntoId is not null) { MergedIntoId = null; Revision++; Touch(now); } }
}

public sealed class MemoryParticipant : AuditableEntity
{
    private MemoryParticipant() { }
    public MemoryParticipant(Guid claimId, Guid? entityId, string role, string? mention, string? quote,
        Guid? supportMessageId, MemoryParticipantLink link, DateTimeOffset now)
    {
        InitializeAudit(now); ClaimId = claimId; EntityId = entityId;
        Role = MemoryText.Clean(role, 40);
        Mention = mention is null ? null : MemoryText.Clean(mention, 200);
        NormalizedMention = mention is null ? null : MemoryText.Normalize(mention, 200);
        Quote = quote is null ? null : MemoryText.Clean(quote, MemoryText.MaxContentLength);
        SupportMessageId = supportMessageId; Link = link;
        if (link == MemoryParticipantLink.Resolved && entityId is null) throw new ArgumentException("Vínculo Resolved exige entidade.");
    }
    public Guid ClaimId { get; private set; }
    public Guid? EntityId { get; private set; }
    public string Role { get; private set; } = "";
    public string? Mention { get; private set; }
    public string? NormalizedMention { get; private set; }
    public string? Quote { get; private set; }
    public Guid? SupportMessageId { get; private set; }
    public MemoryParticipantLink Link { get; private set; }
    // Copy for a new version of the same claim (seção 2: participantes são copiados na revisão). It is the same link,
    // so it keeps the date the link was made; the merge rules depend on that date.
    public MemoryParticipant CopyFor(Guid claimId, DateTimeOffset now)
    {
        var copy = new MemoryParticipant(claimId, EntityId, Role, Mention, Quote, SupportMessageId, Link, now);
        copy.CreatedAt = CreatedAt;
        return copy;
    }
    // Separating entities: a link made on the merged group is no longer known to be on one side.
    public void BecomeProbable(DateTimeOffset now)
    {
        if (Link != MemoryParticipantLink.Resolved) return;
        Link = MemoryParticipantLink.Probable; Touch(now);
    }
    // A pending participant gains its person. Mention, quote and support stay as the trace of the original statement.
    public void Enrich(Guid entityId, MemoryParticipantLink link, DateTimeOffset now)
    {
        EntityId = entityId; Link = link; Touch(now);
    }
    // Erasure keeps ids, role, link and dates; removes the mention and quote texts.
    public void Erase(DateTimeOffset now) { Mention = null; NormalizedMention = null; Quote = null; Touch(now); }
}

public sealed class MemoryClaimLink : AuditableEntity
{
    private MemoryClaimLink() { }
    public MemoryClaimLink(Guid sourceClaimId, Guid targetClaimId, MemoryClaimEffect effect, DateTimeOffset now)
    {
        if (sourceClaimId == targetClaimId) throw new ArgumentException("Afirmação não pode se ligar a si mesma.");
        InitializeAudit(now); SourceClaimId = sourceClaimId; TargetClaimId = targetClaimId; Effect = effect;
    }
    public Guid SourceClaimId { get; private set; }
    public Guid TargetClaimId { get; private set; }
    public MemoryClaimEffect Effect { get; private set; }
}

public sealed class MemoryRestriction : AuditableEntity
{
    private MemoryRestriction() { }
    public MemoryRestriction(MemoryRestrictionKind kind, IReadOnlyList<Guid> entityIds, Guid? conversationId, DateTimeOffset? limitAt, DateTimeOffset now)
    {
        if (entityIds.Count == 0) throw new ArgumentException("Restrição exige ao menos uma entidade.");
        if (kind == MemoryRestrictionKind.ForgetLimit && limitAt is null) throw new ArgumentException("Limite de esquecimento exige data.");
        InitializeAudit(now); Kind = kind; EntityIds = entityIds.Distinct().OrderBy(x => x).ToArray();
        ConversationId = conversationId; LimitAt = limitAt?.ToUniversalTime();
    }
    public MemoryRestrictionKind Kind { get; private set; }
    public Guid[] EntityIds { get; private set; } = [];
    public Guid? ConversationId { get; private set; }
    public DateTimeOffset? LimitAt { get; private set; }
}

public sealed class MemoryContextExclusion
{
    private MemoryContextExclusion() { }
    public MemoryContextExclusion(Guid messageId, string reason, DateTimeOffset now) { MessageId = messageId; Reason = reason; CreatedAt = now; }
    public Guid MessageId { get; private set; }
    public string Reason { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
}


public sealed class MemoryEntityAlias : AuditableEntity
{
    private MemoryEntityAlias() { }
    public MemoryEntityAlias(Guid entityId, string alias, DateTimeOffset now)
    {
        InitializeAudit(now); EntityId = entityId; Alias = MemoryText.Clean(alias, 200);
        NormalizedAlias = MemoryText.Normalize(alias, 200);
    }
    public Guid EntityId { get; private set; }
    public string Alias { get; private set; } = "";
    public string NormalizedAlias { get; private set; } = "";
}

public sealed class MemoryRelation : AuditableEntity
{
    private MemoryRelation() { }
    public MemoryRelation(Guid subjectEntityId, string predicate, Guid objectEntityId, DateTimeOffset? validFrom, DateTimeOffset? validUntil, DateTimeOffset now)
    {
        if (validFrom is not null && validUntil is not null && validUntil <= validFrom) throw new ArgumentException("Intervalo de validade inválido.");
        InitializeAudit(now); SubjectEntityId = subjectEntityId; ObjectEntityId = objectEntityId;
        Predicate = MemoryText.NormalizePredicate(predicate);
        ValidFrom = validFrom?.ToUniversalTime(); ValidUntil = validUntil?.ToUniversalTime(); Status = MemoryStatus.Active; Revision = 1;
    }
    public Guid SubjectEntityId { get; private set; }
    public string Predicate { get; private set; } = "";
    public Guid ObjectEntityId { get; private set; }
    public MemoryStatus Status { get; private set; }
    public DateTimeOffset? ValidFrom { get; private set; }
    public DateTimeOffset? ValidUntil { get; private set; }
    public DateTimeOffset? SupersededAt { get; private set; }
    public Guid? SupersededById { get; private set; }
    public DateTimeOffset? ForgottenAt { get; private set; }
    public int Revision { get; private set; }
    public void Supersede(Guid replacementId, DateTimeOffset now)
    {
        if (Status != MemoryStatus.Active || replacementId == Id) throw new InvalidOperationException("Relação não pode ser substituída.");
        Status = MemoryStatus.Superseded; SupersededAt = now; SupersededById = replacementId; Revision++; Touch(now);
    }
    public bool CloseValidity(DateTimeOffset at, DateTimeOffset now)
    {
        at = at.ToUniversalTime();
        if (Status != MemoryStatus.Active || ValidFrom is not null && at <= ValidFrom || ValidUntil is not null && ValidUntil != at)
            throw new InvalidOperationException("Relação não pode ser fechada nesse instante.");
        if (ValidUntil == at) return false;
        ValidUntil = at; Revision++; Touch(now); return true;
    }
    public bool Forget(DateTimeOffset now)
    {
        if (Status == MemoryStatus.Forgotten) return false;
        if (Status != MemoryStatus.Active) throw new InvalidOperationException("Relação não está vigente.");
        Status = MemoryStatus.Forgotten; ForgottenAt = now; Revision++; Touch(now); return true;
    }
}

public sealed class MemoryRelationEvidence
{
    private MemoryRelationEvidence() { }
    public MemoryRelationEvidence(Guid relationId, Guid memoryId, DateTimeOffset now)
    { RelationId = relationId; MemoryId = memoryId; CreatedAt = now; }
    public Guid RelationId { get; private set; }
    public Guid MemoryId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}

public sealed class MemoryProjectionJob : AuditableEntity
{
    private MemoryProjectionJob() { }
    public MemoryProjectionJob(MemoryProjectionTarget target, MemoryAggregateType type, Guid aggregateId, int revision, MemoryProjectionOperation operation, DateTimeOffset now)
    {
        if (revision < 1) throw new ArgumentException("Revision deve ser positiva.");
        InitializeAudit(now); ProjectionTarget = target; AggregateType = type; AggregateId = aggregateId;
        AggregateRevision = revision; Operation = operation; Status = MemoryProjectionStatus.Pending;
    }
    public MemoryProjectionTarget ProjectionTarget { get; private set; }
    public MemoryAggregateType AggregateType { get; private set; }
    public Guid AggregateId { get; private set; }
    public int AggregateRevision { get; private set; }
    public MemoryProjectionOperation Operation { get; private set; }
    public MemoryProjectionStatus Status { get; private set; }
    public int Attempt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset? ProcessingStartedAt { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public Guid? LeaseId { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    public void Claim(Guid leaseId, DateTimeOffset now, TimeSpan duration)
    {
        if (Status == MemoryProjectionStatus.Completed || (Status == MemoryProjectionStatus.Processing && LeaseExpiresAt > now))
            throw new InvalidOperationException("Projection job is not claimable.");
        Status = MemoryProjectionStatus.Processing;
        Attempt++;
        ProcessingStartedAt = now;
        LeaseExpiresAt = now.Add(duration);
        LeaseId = leaseId;
        NextAttemptAt = null;
        LastError = null;
        CompletedAt = null;
        Touch(now);
    }

    public bool Complete(Guid leaseId, DateTimeOffset now)
    {
        if (Status != MemoryProjectionStatus.Processing || LeaseId != leaseId) return false;
        Status = MemoryProjectionStatus.Completed;
        CompletedAt = now;
        LeaseId = null;
        LeaseExpiresAt = null;
        Touch(now);
        return true;
    }

    public bool Fail(Guid leaseId, string errorCode, DateTimeOffset now, TimeSpan? retryDelay)
    {
        if (Status != MemoryProjectionStatus.Processing || LeaseId != leaseId) return false;
        Status = retryDelay is null ? MemoryProjectionStatus.Failed : MemoryProjectionStatus.Pending;
        LastError = errorCode;
        NextAttemptAt = retryDelay is null ? null : now.Add(retryDelay.Value);
        LeaseId = null;
        LeaseExpiresAt = null;
        Touch(now);
        return true;
    }

    public void Requeue(DateTimeOffset now)
    {
        if (Status == MemoryProjectionStatus.Processing && LeaseExpiresAt > now) return;
        Status = MemoryProjectionStatus.Pending;
        Attempt = 0;
        NextAttemptAt = null;
        LeaseId = null;
        LeaseExpiresAt = null;
        CompletedAt = null;
        LastError = null;
        Touch(now);
    }
}

public sealed class MemoryExtractionJob : AuditableEntity
{
    private MemoryExtractionJob() { }
    // A held job waits for a positive sign that its speech was for Aegis; it is not claimed until Release.
    public MemoryExtractionJob(Guid conversationId, Guid userMessageId, DateTimeOffset now, bool held = false)
    {
        InitializeAudit(now);
        ConversationId = conversationId;
        UserMessageId = userMessageId;
        Status = held ? MemoryExtractionStatus.Held : MemoryExtractionStatus.Pending;
    }

    public Guid? ConversationId { get; private set; }
    public Guid? UserMessageId { get; private set; }
    public MemoryExtractionStatus Status { get; private set; }
    public int Attempt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public DateTimeOffset? ProcessingStartedAt { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public Guid? LeaseId { get; private set; }
    public string? LastError { get; private set; }
    public int CandidatesCount { get; private set; }
    public int CreatedCount { get; private set; }
    public int ReinforcedCount { get; private set; }
    public int CorrectedCount { get; private set; }
    public int TransitionedCount { get; private set; }
    public int GraphMutationsCount { get; private set; }
    public int SkippedCount { get; private set; }
    public string? OutcomeJson { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    public bool Complete(Guid leaseId, DateTimeOffset now, int candidates, int created, int reinforced,
        int corrected, int transitioned, int graphMutations, int skipped, string? outcomeJson = null)
    {
        if (Status != MemoryExtractionStatus.Processing || LeaseId != leaseId) return false;
        Status = MemoryExtractionStatus.Completed;
        CandidatesCount = candidates; CreatedCount = created; ReinforcedCount = reinforced;
        CorrectedCount = corrected; TransitionedCount = transitioned;
        GraphMutationsCount = graphMutations; SkippedCount = skipped;
        OutcomeJson = outcomeJson;
        CompletedAt = now; LeaseId = null; LeaseExpiresAt = null; NextAttemptAt = null; LastError = null;
        Touch(now); return true;
    }

    public bool Release(DateTimeOffset now)
    {
        if (Status != MemoryExtractionStatus.Held) return false;
        Status = MemoryExtractionStatus.Pending;
        Touch(now); return true;
    }
    // An edited-away message is never learned from; memories already learned stay.
    public bool Supersede(DateTimeOffset now)
    {
        if (Status is not (MemoryExtractionStatus.Pending or MemoryExtractionStatus.Held)) return false;
        Status = MemoryExtractionStatus.Suppressed;
        LastError = "superseded_by_edit";
        Touch(now); return true;
    }
    public bool Fail(Guid leaseId, string code, DateTimeOffset now, TimeSpan? retryDelay)
    {
        if (Status != MemoryExtractionStatus.Processing || LeaseId != leaseId) return false;
        Status = retryDelay is null ? MemoryExtractionStatus.Failed : MemoryExtractionStatus.Pending;
        LastError = code;
        NextAttemptAt = retryDelay is null ? null : now.Add(retryDelay.Value);
        LeaseId = null; LeaseExpiresAt = null;
        Touch(now); return true;
    }
}
