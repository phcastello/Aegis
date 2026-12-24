// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Domain.Entities;
namespace Aegis.Application.Memory;
// Flag-on extraction contract (memoria.md seção 3). Refs (m1, e1, ...) exist only inside one input; the code maps them back.
// About: refs of the entities that earlier claims of this message were tied to, or that it names.
public sealed record MemoryClaimRecentMessage(Guid MessageId, string Role, string Content, IReadOnlyList<string>? About = null);
public sealed record MemoryClaimCandidate(string Ref, MemoryRecord Record);
// Present: the conversation itself brings it up; otherwise it came through the offered claims.
public sealed record MemoryClaimEntityCandidate(string Ref, MemoryEntity Entity, IReadOnlyList<string> Facts,
    IReadOnlyList<string>? Aliases = null, bool Present = true);
public sealed record MemoryClaimExtractionInput(string OwnerName, Guid CurrentMessageId, string Current, DateTimeOffset ObservedAt,
    IReadOnlyList<MemoryClaimRecentMessage> Recent, IReadOnlyList<MemoryClaimCandidate> Claims,
    IReadOnlyList<MemoryClaimEntityCandidate> Entities, IReadOnlyList<MemoryClaimRecentMessage>? Later = null);
public sealed record MemoryClaimExtractionOutput(IReadOnlyList<MemoryClaimProposal> Claims)
{
    // Which model answered; kept with the job for diagnosis.
    [System.Text.Json.Serialization.JsonIgnore] public string? Model { get; init; }
}
public sealed record MemoryClaimProposal(string Text, string Quote, string Operation, string? Target, string Mode,
    string Certainty, string Basis, string? ReportedBy, string? ReportedVia, string? Condition, MemoryClaimProposalTime Time,
    IReadOnlyList<MemoryClaimProposalParticipant> Participants, MemoryClaimProposalLabel? Label,
    IReadOnlyList<MemoryClaimProposalEffect> Effects);
public sealed record MemoryClaimProposalTime(string? From, string? Until, string? Text, string? Precision);
public sealed record MemoryClaimProposalParticipant(string Key, string Role, string? Mention, string? Name, string? Kind,
    string Identity, string? Entity, string? Quote, string? QuoteMessage, string? Named = null, string? Alias = null);
public sealed record MemoryClaimProposalLabel(string From, string To, string Relation);
public sealed record MemoryClaimProposalEffect(string Target, string Effect);
public sealed record MemoryClaimReference(string Key, string Mention, string? Quote);
// Verdict: clear (Entity says who), ambiguous or none.
// Reason and rival make the model weigh the alternative before it answers; nothing reads or keeps them.
public sealed record MemoryReferenceVerdict(string Key, string Verdict, string? Entity, string? Reason = null, string? Rival = null);
public interface IMemoryClaimExtractionClient
{
    Task<MemoryClaimExtractionOutput> ExtractAsync(MemoryClaimExtractionInput input, CancellationToken ct);
    // A second, independent reading of who a pronoun, a role or a partial name points to. It never sees the first answer.
    Task<IReadOnlyList<MemoryReferenceVerdict>> ReadReferencesAsync(MemoryClaimExtractionInput input, IReadOnlyList<MemoryClaimReference> references, CancellationToken ct) =>
        throw new NotSupportedException();
}
