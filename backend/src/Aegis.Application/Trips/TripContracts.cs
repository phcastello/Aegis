// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Domain.Entities;

namespace Aegis.Application.Trips;

// Null means "leave as is" (or "not given" on a new item).
public sealed record TripFields(string? Trip, string? Kind, string? Title, string? Place, string? Code, string? Details,
    string? Start, string? StartZone, string? End, string? EndZone, int? LeadMinutes, bool? Cancelled);

// Where the facts came from; null source is his own word.
public sealed record TripSource(string MailId, string Thread, string Sender, DateTimeOffset? At);

public sealed record TripSaveResult(TripItem Item, bool Created, int OpenNotices, bool NoDevice);

public interface ITripStore
{
    Task<TripSaveResult> SaveAsync(Guid? itemId, TripFields fields, TripSource? source, string? check, bool checkGiven, CancellationToken ct);
    Task<IReadOnlyList<TripItem>> ListAsync(string? trip, CancellationToken ct);
    Task<int> RemoveAsync(IReadOnlyList<Guid> itemIds, string? trip, CancellationToken ct);
}
