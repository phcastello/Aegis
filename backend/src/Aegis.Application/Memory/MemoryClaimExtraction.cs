// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Domain.Entities;
namespace Aegis.Application.Memory;
// Flag-on extraction contract (memoria.md seção 3). Refs (m1, e1, ...) exist only inside one input; the code maps them back.
public sealed record MemoryClaimRecentMessage(Guid MessageId, string Role, string Content);
public sealed record MemoryClaimCandidate(string Ref, MemoryRecord Record);
public sealed record MemoryClaimEntityCandidate(string Ref, MemoryEntity Entity, IReadOnlyList<string> Facts);
public sealed record MemoryClaimExtractionInput(string OwnerName, Guid CurrentMessageId, string Current, DateTimeOffset ObservedAt,
    IReadOnlyList<MemoryClaimRecentMessage> Recent, IReadOnlyList<MemoryClaimCandidate> Claims,
    IReadOnlyList<MemoryClaimEntityCandidate> Entities);
public sealed record MemoryClaimExtractionOutput(IReadOnlyList<MemoryClaimProposal> Claims);
public sealed record MemoryClaimProposal(string Text, string Quote, string Operation, string? Target, string Mode,
    string Certainty, string Basis, string? ReportedBy, string? ReportedVia, string? Condition, MemoryClaimProposalTime Time,
    IReadOnlyList<MemoryClaimProposalParticipant> Participants, MemoryClaimProposalLabel? Label,
    IReadOnlyList<MemoryClaimProposalEffect> Effects);
public sealed record MemoryClaimProposalTime(string? From, string? Until, string? Text, string? Precision);
public sealed record MemoryClaimProposalParticipant(string Key, string Role, string? Mention, string? Name, string? Kind,
    string Identity, string? Entity, string? Quote, string? QuoteMessage);
public sealed record MemoryClaimProposalLabel(string From, string To, string Relation);
public sealed record MemoryClaimProposalEffect(string Target, string Effect);
public interface IMemoryClaimExtractionClient
{
    Task<MemoryClaimExtractionOutput> ExtractAsync(MemoryClaimExtractionInput input, CancellationToken ct);
}
