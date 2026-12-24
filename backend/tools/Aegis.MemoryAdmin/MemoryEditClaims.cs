// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Text.Json;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.MemoryAdmin;

// Claim operations of the edit plan. A field that is absent from the plan never changes anything;
// an explicit null or empty list clears it. No default is filled in for mode, certainty or basis.
//
// Projection proof (read from the processors): the semantic point of a claim is (Id, Revision, ContentHash, model, dimensions)
// and its vector is made from Content; the graph worker only claims entity and relation jobs. So attributes, participants,
// validity and attribution never reach a projection, and link-claim neither bumps Revision nor queues a claim job. Relations
// it adds or removes are graph aggregates and get their own jobs.
public static partial class MemoryEdit
{
    private sealed record ParticipantSpec(Guid? Entity, string? Mention, string Role);
    private sealed record RelationSpec(Guid Subject, string Predicate, Guid Object);

    private static string Ts(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static async Task<List<ParticipantSpec>?> ParticipantsAsync(AdminSql sql, JsonElement op, Dictionary<string, Guid> keys, CancellationToken ct)
    {
        if (!op.TryGetProperty("participants", out var list)) return null;
        var result = new List<ParticipantSpec>();
        if (list.ValueKind == JsonValueKind.Null) return result;
        if (list.ValueKind != JsonValueKind.Array) throw new AdminRefusedException("'participants' must be a list or null");
        foreach (var item in list.EnumerateArray())
        {
            var role = MemoryText.Clean(Required(item, "role"), 40);
            var entity = Optional(item, "entity") is { } reference ? await ResolveAsync(sql, "memory_entities", reference, keys, ct) : (Guid?)null;
            var mention = Optional(item, "mention");
            if (entity is null && mention is null) throw new AdminRefusedException("a participant needs 'entity' or 'mention'");
            var spec = new ParticipantSpec(entity, entity is null ? MemoryText.Clean(mention!, 200) : null, role);
            if (!result.Contains(spec)) result.Add(spec);
        }
        return result;
    }

    private static async Task<List<RelationSpec>?> RelationsAsync(AdminSql sql, JsonElement op, Dictionary<string, Guid> keys, CancellationToken ct)
    {
        if (!op.TryGetProperty("relations", out var list)) return null;
        var result = new List<RelationSpec>();
        if (list.ValueKind == JsonValueKind.Null) return result;
        if (list.ValueKind != JsonValueKind.Array) throw new AdminRefusedException("'relations' must be a list or null");
        foreach (var item in list.EnumerateArray())
        {
            var subject = await ResolveAsync(sql, "memory_entities", Required(item, "subject"), keys, ct);
            var @object = await ResolveAsync(sql, "memory_entities", Required(item, "object"), keys, ct);
            if (subject == @object) throw new AdminRefusedException("a relation cannot link an entity to itself");
            var spec = new RelationSpec(subject, MemoryText.NormalizePredicate(Required(item, "predicate")), @object);
            if (!result.Contains(spec)) result.Add(spec);
        }
        return result;
    }

    private static MemoryParticipant ToParticipant(Guid claimId, ParticipantSpec spec, DateTimeOffset now) =>
        spec.Entity is { } entity
            ? new MemoryParticipant(claimId, entity, spec.Role, null, null, null, MemoryParticipantLink.Resolved, now)
            : new MemoryParticipant(claimId, null, spec.Role, spec.Mention, null, null, MemoryParticipantLink.Pending, now);

    // "column = value" parts for the attributes the plan names. Null clears the column. Absent names add nothing.
    private sealed class SetList
    {
        public readonly List<string> Parts = [];
        public readonly List<string> Values = [];
        public void Add(string column, string? value, string cast)
        {
            if (value is null) { Parts.Add($"\"{column}\" = NULL"); return; }
            Values.Add(value);
            Parts.Add($"\"{column}\" = CAST(@p{Values.Count - 1} AS {cast})");
        }
        public bool Any => Parts.Count > 0;
    }

    private static async Task<SetList> AttributeSetsAsync(AdminSql sql, JsonElement op, Dictionary<string, Guid> keys, bool withDates, CancellationToken ct)
    {
        var set = new SetList();
        string? Text(JsonElement value, string name) => value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => value.GetString(),
            _ => throw new AdminRefusedException($"'{name}' must be a string or null"),
        };
        void Enum<T>(string name, string column) where T : struct, Enum
        {
            if (!op.TryGetProperty(name, out var value)) return;
            var text = Text(value, name);
            if (text is not null && (!System.Enum.TryParse<T>(text, true, out var parsed) || !System.Enum.IsDefined(parsed)))
                throw new AdminRefusedException($"'{name}': invalid value");
            set.Add(column, text is null ? null : System.Enum.Parse<T>(text, true).ToString(), "text");
        }
        Enum<MemoryMode>("mode", "Mode");
        Enum<MemoryCertainty>("certainty", "Certainty");
        Enum<MemoryBasis>("basis", "Basis");
        Enum<MemoryTimePrecision>("precision", "TimePrecision");
        if (op.TryGetProperty("timeText", out var timeText)) set.Add("TimeText", Text(timeText, "timeText") is { } t ? MemoryText.Clean(t, 200) : null, "text");
        if (op.TryGetProperty("condition", out var condition)) set.Add("Condition", Text(condition, "condition") is { } c ? MemoryText.Clean(c, 500) : null, "text");
        if (op.TryGetProperty("attributedTo", out var attributed))
            set.Add("AttributedEntityId", Text(attributed, "attributedTo") is { } who ? (await ResolveAsync(sql, "memory_entities", who, keys, ct)).ToString() : null, "uuid");
        // Creating and revising take the dates through the constructor, not through this update.
        foreach (var name in withDates ? new[] { "validFrom", "validUntil" } : [])
            if (op.TryGetProperty(name, out var date))
                set.Add(name == "validFrom" ? "ValidFrom" : "ValidUntil", Text(date, name) is { } d ? Ts(ParseDate(d, name)) : null, "timestamptz");
        return set;
    }

    private static DateTimeOffset ParseDate(string text, string name) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value : throw new AdminRefusedException($"'{name}': not a date");

    // Plan value for a date: absent keeps `current`; null clears.
    private static DateTimeOffset? DateOr(JsonElement op, string name, DateTimeOffset? current)
    {
        if (!op.TryGetProperty(name, out var value)) return current;
        return value.ValueKind == JsonValueKind.Null ? null : ParseDate(value.GetString() ?? "", name);
    }

    private static async Task ApplySetsAsync(AdminSql sql, SetList set, Guid claim, DateTimeOffset now, CancellationToken ct)
    {
        if (!set.Any) return;
        var values = new List<string>(set.Values) { claim.ToString(), Ts(now) };
        try
        {
            await sql.ExecuteAsync($"UPDATE memory_records SET {string.Join(", ", set.Parts)}, \"UpdatedAt\" = CAST(@p{values.Count - 1} AS timestamptz) " +
                $"WHERE \"Id\" = CAST(@p{values.Count - 2} AS uuid)", values, ct);
        }
        catch (Npgsql.PostgresException error) when (error.SqlState == "23514") { throw new AdminRefusedException("invalid values: " + error.ConstraintName); }
    }

    // The hash tells apart claims with the same text; it depends on attributes and participants, so it follows them.
    private static async Task RehashAsync(AegisDbContext db, AdminSql sql, IEnumerable<string> claimIds, CancellationToken ct)
    {
        foreach (var text in claimIds.Distinct())
        {
            var id = Guid.Parse(text);
            var record = await db.MemoryRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            if (record is null || record.Content.Length == 0) continue;
            var participants = await db.MemoryParticipants.AsNoTracking().Where(p => p.ClaimId == id).ToListAsync(ct);
            var hash = MemoryClaimIdentity.Hash(record.Content,
                participants.Select(p => new MemoryClaimParticipantKey(p.EntityId, p.Role, p.NormalizedMention)), record.ToAttributes());
            if (hash != record.ClaimIdentityHash)
                await sql.ExecuteAsync("UPDATE memory_records SET \"ClaimIdentityHash\" = @p0 WHERE \"Id\" = CAST(@p1 AS uuid)", [hash, text], ct);
        }
    }

    // "Last time the owner told it": the latest evidence, never the time of the run.
    private static Task SetLastConfirmedFromEvidenceAsync(AdminSql sql, Guid claim, CancellationToken ct) =>
        sql.ExecuteAsync("UPDATE memory_records SET \"LastConfirmedAt\" = (SELECT max(\"ObservedAt\") FROM memory_evidence WHERE \"MemoryId\" = CAST(@p0 AS uuid)) " +
            "WHERE \"Id\" = CAST(@p0 AS uuid)", [claim.ToString()], ct);

    private static async Task<MemoryRecord> ActiveClaimAsync(AegisDbContext db, Guid id, string operation, CancellationToken ct)
    {
        var record = await db.MemoryRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new AdminRefusedException(operation + ": claim not found");
        return record.Status == MemoryStatus.Active ? record : throw new AdminRefusedException(operation + ": only an Active claim can be changed");
    }

    private static async Task<string> MergeClaimAsync(AegisDbContext db, AdminSql sql, JsonElement op, Dictionary<string, Guid> keys,
        TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var from = await ResolveAsync(sql, "memory_records", Required(op, "id"), keys, ct);
        var into = await ResolveAsync(sql, "memory_records", Required(op, "into"), keys, ct);
        if (from == into) throw new AdminRefusedException("merge-claim: a claim cannot be merged into itself");
        var source = await ActiveClaimAsync(db, from, "merge-claim", ct);
        await ActiveClaimAsync(db, into, "merge-claim", ct);
        string f = from.ToString(), t = into.ToString(), stamp = Ts(now);
        if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_participants p WHERE p.\"ClaimId\" = CAST(@p0 AS uuid) AND NOT EXISTS " +
            "(SELECT 1 FROM memory_participants q WHERE q.\"ClaimId\" = CAST(@p1 AS uuid) AND q.\"Role\" = p.\"Role\" AND q.\"EntityId\" IS NOT DISTINCT FROM p.\"EntityId\" " +
            "AND q.\"NormalizedMention\" IS NOT DISTINCT FROM p.\"NormalizedMention\"))", [f, t], ct) == "True")
            throw new AdminRefusedException("merge-claim: the claims have different participants; align them with link-claim first");

        // Evidence of the same kind and message (or, without a message, same conversation and instant) is not repeated.
        await sql.ExecuteAsync("UPDATE memory_evidence e SET \"MemoryId\" = CAST(@p1 AS uuid), \"UpdatedAt\" = CAST(@p2 AS timestamptz) WHERE e.\"MemoryId\" = CAST(@p0 AS uuid) " +
            "AND NOT EXISTS (SELECT 1 FROM memory_evidence o WHERE o.\"MemoryId\" = CAST(@p1 AS uuid) AND o.\"SourceKind\" = e.\"SourceKind\" " +
            "AND o.\"SourceMessageId\" IS NOT DISTINCT FROM e.\"SourceMessageId\" AND (e.\"SourceMessageId\" IS NOT NULL OR " +
            "(o.\"SourceConversationId\" IS NOT DISTINCT FROM e.\"SourceConversationId\" AND o.\"ObservedAt\" = e.\"ObservedAt\")))", [f, t, stamp], ct);
        await sql.ExecuteAsync("DELETE FROM memory_evidence WHERE \"MemoryId\" = CAST(@p0 AS uuid)", [f], ct);
        await sql.ExecuteAsync("UPDATE memory_relation_evidence e SET \"MemoryId\" = CAST(@p1 AS uuid) WHERE e.\"MemoryId\" = CAST(@p0 AS uuid) AND NOT EXISTS " +
            "(SELECT 1 FROM memory_relation_evidence o WHERE o.\"MemoryId\" = CAST(@p1 AS uuid) AND o.\"RelationId\" = e.\"RelationId\")", [f, t], ct);
        await sql.ExecuteAsync("DELETE FROM memory_relation_evidence WHERE \"MemoryId\" = CAST(@p0 AS uuid)", [f], ct);
        await sql.ExecuteAsync("UPDATE memory_records SET \"SupersededById\" = CAST(@p1 AS uuid), \"UpdatedAt\" = CAST(@p2 AS timestamptz) " +
            "WHERE \"SupersededById\" = CAST(@p0 AS uuid)", [f, t, stamp], ct);
        await sql.ExecuteAsync("DELETE FROM memory_claim_links WHERE (\"SourceClaimId\" = CAST(@p0 AS uuid) AND \"TargetClaimId\" = CAST(@p1 AS uuid)) " +
            "OR (\"SourceClaimId\" = CAST(@p1 AS uuid) AND \"TargetClaimId\" = CAST(@p0 AS uuid))", [f, t], ct);
        foreach (var (moved, other) in new[] { ("SourceClaimId", "TargetClaimId"), ("TargetClaimId", "SourceClaimId") })
        {
            await sql.ExecuteAsync($"UPDATE memory_claim_links l SET \"{moved}\" = CAST(@p1 AS uuid), \"UpdatedAt\" = CAST(@p2 AS timestamptz) WHERE l.\"{moved}\" = CAST(@p0 AS uuid) " +
                $"AND NOT EXISTS (SELECT 1 FROM memory_claim_links o WHERE o.\"{moved}\" = CAST(@p1 AS uuid) AND o.\"{other}\" = l.\"{other}\" AND o.\"Effect\" = l.\"Effect\")", [f, t, stamp], ct);
            await sql.ExecuteAsync($"DELETE FROM memory_claim_links WHERE \"{moved}\" = CAST(@p0 AS uuid)", [f], ct);
        }
        // The latest statement of either claim; the confirmation never moves back.
        await sql.ExecuteAsync("UPDATE memory_records SET \"LastConfirmedAt\" = GREATEST(\"LastConfirmedAt\", m.latest), \"UpdatedAt\" = CAST(@p1 AS timestamptz) " +
            "FROM (SELECT max(\"ObservedAt\") AS latest FROM memory_evidence WHERE \"MemoryId\" = CAST(@p0 AS uuid)) m " +
            "WHERE \"Id\" = CAST(@p0 AS uuid) AND m.latest IS NOT NULL", [t, stamp], ct);
        await sql.ExecuteAsync("DELETE FROM memory_participants WHERE \"ClaimId\" = CAST(@p0 AS uuid)", [f], ct);
        await sql.ExecuteAsync("DELETE FROM memory_records WHERE \"Id\" = CAST(@p0 AS uuid)", [f], ct);
        await sql.EnqueueAsync(db, clock, "memory_records", from, source.Revision, MemoryProjectionOperation.Delete, queued, ct);
        return $"{f} -> {t}";
    }

    private static async Task<string> LinkClaimAsync(AegisDbContext db, AdminSql sql, JsonElement op, Dictionary<string, Guid> keys,
        TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var id = await ResolveAsync(sql, "memory_records", Required(op, "id"), keys, ct);
        await ActiveClaimAsync(db, id, "link-claim", ct);
        var participants = await ParticipantsAsync(sql, op, keys, ct);
        var relations = await RelationsAsync(sql, op, keys, ct);
        var sets = await AttributeSetsAsync(sql, op, keys, true, ct);
        await ApplySetsAsync(sql, sets, id, now, ct);

        if (participants is not null)
        {
            var current = await db.MemoryParticipants.AsNoTracking().Where(p => p.ClaimId == id).ToListAsync(ct);
            var kept = new HashSet<Guid>();
            foreach (var spec in participants)
            {
                var same = current.FirstOrDefault(p => !kept.Contains(p.Id) && p.Role == spec.Role && (spec.Entity is { } e
                    ? p.EntityId == e : p.EntityId is null && p.NormalizedMention == MemoryText.Normalize(spec.Mention!, 200)));
                if (same is not null) kept.Add(same.Id);
                else db.MemoryParticipants.Add(ToParticipant(id, spec, now));
            }
            foreach (var gone in current.Where(p => !kept.Contains(p.Id)))
                await sql.ExecuteAsync("DELETE FROM memory_participants WHERE \"Id\" = CAST(@p0 AS uuid)", [gone.Id.ToString()], ct);
            await db.SaveChangesAsync(ct);
        }
        if (sets.Any || participants is not null) await RehashAsync(db, sql, [id.ToString()], ct);

        if (relations is not null)
        {
            var supported = await (from e in db.MemoryRelationEvidences.AsNoTracking() join r in db.MemoryRelations.AsNoTracking() on e.RelationId equals r.Id
                where e.MemoryId == id select r).ToListAsync(ct);
            foreach (var relation in supported.Where(r => !relations.Contains(new RelationSpec(r.SubjectEntityId, r.Predicate, r.ObjectEntityId))))
            {
                await sql.ExecuteAsync("DELETE FROM memory_relation_evidence WHERE \"RelationId\" = CAST(@p0 AS uuid) AND \"MemoryId\" = CAST(@p1 AS uuid)",
                    [relation.Id.ToString(), id.ToString()], ct);
                if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_relation_evidence WHERE \"RelationId\" = CAST(@p0 AS uuid))", [relation.Id.ToString()], ct) == "True") continue;
                if (await sql.ScalarTextAsync("SELECT EXISTS (SELECT 1 FROM memory_relations WHERE \"SupersededById\" = CAST(@p0 AS uuid))", [relation.Id.ToString()], ct) == "True")
                    throw new AdminRefusedException("link-claim: another relation was superseded by a relation this change would remove");
                await DeleteRelationRowAsync(db, sql, relation.Id.ToString(), clock, queued, ct);
            }
            // Dates of a new relation are the claim's own, as in the ingestion path.
            var after = await ActiveClaimAsync(db, id, "link-claim", ct);
            foreach (var spec in relations.Where(s => !supported.Any(r => r.SubjectEntityId == s.Subject && r.Predicate == s.Predicate && r.ObjectEntityId == s.Object)))
            {
                await new MemoryClaimStore(db).AddRelationAsync(spec.Subject, spec.Predicate, spec.Object, after.ValidFrom, after.ValidUntil, id, now, ct);
                db.ChangeTracker.Clear();
            }
        }
        return id.ToString();
    }

    private static async Task<string> CreateClaimAsync(AegisDbContext db, AdminSql sql, JsonElement op, Dictionary<string, Guid> keys,
        TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var source = await ResolveAsync(sql, "memory_records", Required(op, "evidenceFrom"), keys, ct);
        var participants = await ParticipantsAsync(sql, op, keys, ct) ?? [];
        var relations = await RelationsAsync(sql, op, keys, ct) ?? [];
        var sets = await AttributeSetsAsync(sql, op, keys, false, ct);
        var record = new MemoryRecord(Required(op, "content"), DateOr(op, "validFrom", null), DateOr(op, "validUntil", null), now);
        var store = new MemoryClaimStore(db);
        await store.CreateClaimAsync(record, participants.Select(p => ToParticipant(record.Id, p, now)).ToList(), now, ct);
        foreach (var evidence in await db.MemoryEvidences.AsNoTracking().Where(e => e.MemoryId == source).ToListAsync(ct))
            db.MemoryEvidences.Add(new MemoryEvidence(record.Id, evidence.SourceKind, evidence.SourceConversationId, evidence.SourceMessageId, evidence.ObservedAt, now));
        await db.SaveChangesAsync(ct);
        await ApplySetsAsync(sql, sets, record.Id, now, ct);
        await SetLastConfirmedFromEvidenceAsync(sql, record.Id, ct);
        await RehashAsync(db, sql, [record.Id.ToString()], ct);
        db.ChangeTracker.Clear();
        foreach (var spec in relations)
        {
            await store.AddRelationAsync(spec.Subject, spec.Predicate, spec.Object, record.ValidFrom, record.ValidUntil, record.Id, now, ct);
            db.ChangeTracker.Clear();
        }
        if (Optional(op, "key") is { } key) keys[key] = record.Id;
        return record.Id.ToString();
    }

    private static async Task<string> RewriteClaimAsync(AegisDbContext db, AdminSql sql, JsonElement op, Dictionary<string, Guid> keys,
        TimeProvider clock, HashSet<string> queued, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var id = await ResolveAsync(sql, "memory_records", Required(op, "id"), keys, ct);
        var old = await ActiveClaimAsync(db, id, "rewrite-claim", ct);
        if (!Enum.TryParse<MemorySupersessionKind>(Required(op, "kind"), true, out var kind) || !Enum.IsDefined(kind))
            throw new AdminRefusedException("rewrite-claim: 'kind' must be Correction or Revision");
        var participants = await ParticipantsAsync(sql, op, keys, ct);
        var relations = await RelationsAsync(sql, op, keys, ct);
        var sets = await AttributeSetsAsync(sql, op, keys, false, ct);
        var content = Optional(op, "content");
        // Relations that only this version supports are forgotten by the revision; the ones the plan keeps are put back as they were.
        var exclusive = (await new MemoryStore(db).FindRelationsExclusivelySupportedByMemoryAsync(id, now, ct))
            .Select(r => (r.Id, r.Revision, r.UpdatedAt)).ToList();
        db.ChangeTracker.Clear();

        var next = await new MemoryClaimStore(db).ReviseAsync(id, kind, content, DateOr(op, "validFrom", old.ValidFrom), DateOr(op, "validUntil", old.ValidUntil),
            now, ct, null, participants?.Select(p => ToParticipant(id, p, now)).ToList());
        db.ChangeTracker.Clear();
        await ApplySetsAsync(sql, sets, next.Id, now, ct);
        await SetLastConfirmedFromEvidenceAsync(sql, next.Id, ct);
        await RehashAsync(db, sql, [next.Id.ToString()], ct);

        var carried = await (from e in db.MemoryRelationEvidences.AsNoTracking() join r in db.MemoryRelations.AsNoTracking() on e.RelationId equals r.Id
            where e.MemoryId == id select r).ToListAsync(ct);
        foreach (var relation in carried)
        {
            var wasExclusive = exclusive.Any(x => x.Id == relation.Id);
            if (relations is not null && !relations.Contains(new RelationSpec(relation.SubjectEntityId, relation.Predicate, relation.ObjectEntityId))) continue;
            if (!wasExclusive && relation.Status != MemoryStatus.Active) continue;
            if (wasExclusive)
            {
                var (_, revision, updated) = exclusive.First(x => x.Id == relation.Id);
                await sql.ExecuteAsync("UPDATE memory_relations SET \"Status\" = 'Active', \"ForgottenAt\" = NULL, \"Revision\" = CAST(@p1 AS integer), " +
                    "\"UpdatedAt\" = CAST(@p2 AS timestamptz) WHERE \"Id\" = CAST(@p0 AS uuid)", [relation.Id.ToString(), revision.ToString(CultureInfo.InvariantCulture), Ts(updated)], ct);
                await sql.ExecuteAsync("DELETE FROM memory_projection_jobs WHERE \"ProjectionTarget\" = 'Graph' AND \"AggregateType\" = 'MemoryRelation' " +
                    "AND \"AggregateId\" = CAST(@p0 AS uuid) AND \"AggregateRevision\" = CAST(@p1 AS integer) AND \"Operation\" = 'Delete'",
                    [relation.Id.ToString(), (revision + 1).ToString(CultureInfo.InvariantCulture)], ct);
            }
            db.MemoryRelationEvidences.Add(new MemoryRelationEvidence(relation.Id, next.Id, now));
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        if (relations is not null)
        {
            var created = await ActiveClaimAsync(db, next.Id, "rewrite-claim", ct);
            foreach (var spec in relations.Where(s => !carried.Any(r => r.SubjectEntityId == s.Subject && r.Predicate == s.Predicate && r.ObjectEntityId == s.Object)))
            {
                await new MemoryClaimStore(db).AddRelationAsync(spec.Subject, spec.Predicate, spec.Object, created.ValidFrom, created.ValidUntil, next.Id, now, ct);
                db.ChangeTracker.Clear();
            }
        }
        return $"{id} -> {next.Id}";
    }
}
