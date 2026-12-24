// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.MemoryAdmin;

public static partial class StagingImport
{
    private sealed record EntityPlan(Guid? Id, bool Create, bool Needs, string Ext, string Name, string Kind);

    // A local record as the importer compares it: words, attributes, the entities around it and the relations it supports.
    private sealed record LocalRecord(Guid Id, string Content, IReadOnlySet<string> Stems, MemoryStatus Status, MemoryMode? Mode,
        MemoryCertainty? Certainty, MemoryBasis? Basis, Guid? Attributed, DateTimeOffset? ForgottenAt, HashSet<Guid> Others,
        HashSet<(Guid, string, Guid)> Triples);

    // shortcut: a short list of phrases in the owner's language; a reason worded another way does not release a near-forgotten claim.
    private static readonly string[] DifferentFactPhrases =
        { "fato diferente", "fatos diferentes", "outro fato", "nao e o mesmo fato", "different fact", "not the same fact" };

    private static readonly string[] NegationWords = { "nao", "nunca", "jamais", "nem", "nenhum", "nenhuma", "sem" };

    private static readonly string[] Months =
        { "janeiro", "fevereiro", "marco", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro", "novembro", "dezembro" };

    private sealed class ImportSession(AegisDbContext db, Batch batch, Decisions decisions, string provider,
        Dictionary<string, int> counts, List<PlanItem> plan, ProvenanceStore prov, string run, DateTimeOffset now)
    {
        private readonly MemoryClaimStore store = new(db);
        private readonly Dictionary<string, EntityPlan> plans = new(StringComparer.Ordinal);
        private Guid? ownerId;
        private string ownerName = "";
        private HashSet<string>? localNames;
        private HashSet<string>? batchNames;
        private List<LocalRecord>? local;

        private void Inc(string key) => counts[key] = counts.GetValueOrDefault(key) + 1;

        private async Task InitAsync(CancellationToken ct)
        {
            if (ownerId is not null) return;
            var owners = await db.MemoryEntities.Where(e => e.IsOwner).ToListAsync(ct);
            if (owners.Count != 1) throw new AdminRefusedException("the database must have exactly one owner entity");
            ownerId = owners[0].Id;
            ownerName = owners[0].CanonicalName;
            localNames = [];
            foreach (var e in await db.MemoryEntities.Where(e => !e.IsOwner).ToListAsync(ct)) localNames.Add(Fold(e.CanonicalName));
            foreach (var a in await db.MemoryEntityAliases.ToListAsync(ct)) localNames.Add(Fold(a.Alias));
            batchNames = batch.Entities.Where(kv => kv.Key != batch.OwnerExt)
                .GroupBy(kv => Fold(Str(kv.Value, "name") ?? "")).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        }

        private async Task<List<LocalRecord>> LocalAsync(CancellationToken ct)
        {
            if (local is not null) return local;
            var rows = await db.MemoryRecords.AsNoTracking().Where(r => r.Status != MemoryStatus.Superseded)
                .Select(r => new { r.Id, r.Content, r.Status, r.Mode, r.Certainty, r.Basis, r.AttributedEntityId, r.ForgottenAt }).ToListAsync(ct);
            var others = (await db.MemoryParticipants.AsNoTracking().Where(p => p.EntityId != null && p.EntityId != ownerId)
                .Select(p => new { p.ClaimId, EntityId = p.EntityId!.Value }).ToListAsync(ct))
                .GroupBy(p => p.ClaimId).ToDictionary(g => g.Key, g => g.Select(p => p.EntityId).ToHashSet());
            var triples = (await (from e in db.MemoryRelationEvidences.AsNoTracking()
                                  join r in db.MemoryRelations.AsNoTracking() on e.RelationId equals r.Id
                                  where r.Status == MemoryStatus.Active
                                  select new { e.MemoryId, r.SubjectEntityId, r.Predicate, r.ObjectEntityId }).ToListAsync(ct))
                .GroupBy(t => t.MemoryId).ToDictionary(g => g.Key, g => g.Select(t => (t.SubjectEntityId, t.Predicate, t.ObjectEntityId)).ToHashSet());
            local = rows.Select(r => new LocalRecord(r.Id, r.Content, MemoryQueryTerms.Stems(r.Content), r.Status, r.Mode, r.Certainty, r.Basis,
                r.AttributedEntityId, r.ForgottenAt, others.GetValueOrDefault(r.Id) ?? [], triples.GetValueOrDefault(r.Id) ?? [])).ToList();
            return local;
        }

        public async Task ProcessAsync(IEnumerable<JsonElement> claims, CancellationToken ct)
        {
            await InitAsync(ct);
            foreach (var claim in claims)
            {
                Inc("received");
                await ProcessClaimAsync(claim, ct);
            }
            await db.SaveChangesAsync(ct);
        }

        private static string ShaOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

        private List<JsonElement> SourcesOf(string ext) =>
            (batch.Evidence.GetValueOrDefault(ext) ?? []).Select(e => Str(e, "source_id") ?? "")
                .Select(id => batch.Sources.TryGetValue(id, out var s) ? s : throw new AdminRefusedException("evidence points to an unknown source: " + id))
                .GroupBy(s => (Str(s, "conversation_id"), Str(s, "message_id"))).Select(g => g.First()).ToList();

        private static DateTimeOffset TimeOf(JsonElement source) => DateTimeOffset.FromUnixTimeSeconds(Lng(source, "source_time"));

        // A claim that is held or refused: counted by reason, kept in the plan file with its text and in provenance.
        private void Stop(string kind, string reason, string ext, string sha, string content, List<JsonElement> sources, object? detail = null)
        {
            Inc(kind + ":" + reason);
            plan.Add(new PlanItem(kind, ext, reason, content, detail));
            // A claim that is already imported keeps its provenance line: only its new evidence was stopped.
            if (prov.FindClaim(ext) is not null) return;
            prov.Claim(run, ext, sha, null, kind, reason);
            foreach (var s in sources) ProvenanceEvidence(ext, s, null, kind);
        }

        private void ProvenanceEvidence(string ext, JsonElement source, Guid? id, string outcome) =>
            prov.Evidence(run, ext, Str(source, "conversation_id") ?? "", Str(source, "message_id") ?? "", Str(source, "digest") ?? "",
                Lng(source, "source_time"), id, outcome);

        // The checks that need no entity: study area, secret, length, valid attributes.
        private string? PreCheck(JsonElement row, string content, out string kind)
        {
            kind = "held";
            if (Str(row, "area") == batch.StudyOnlyArea) return "behaviour_observation";
            if (MemorySecretGuard.ContainsSecret(content)) { kind = "refused"; return "secret"; }
            if (content.Length > MemoryText.MaxContentLength) return "length";
            if (!TryAttributes(row, out _, out _, out _, out _)) { kind = "refused"; return "invalid_field"; }
            return null;
        }

        private async Task ProcessClaimAsync(JsonElement row, CancellationToken ct)
        {
            var ext = Str(row, "id") ?? throw new AdminRefusedException("claim without id");
            var claimId = Det("claim", ext);
            var content = Str(row, "content") ?? "";
            var sha = ShaOf(content);
            var sources = SourcesOf(ext);

            if (prov.FindClaim(ext) is { } known)
            {
                if (known.Sha != sha)
                {
                    Inc("conflict");
                    plan.Add(new PlanItem("conflict", ext, "same id, other content", content));
                    prov.Claim(run, ext, sha, null, "conflict", "other content under the same id");
                    return;
                }
                Inc("already_imported");
                await ExtraEvidenceAsync(ext, row, content, sha, sources, known, ct);
                return;
            }
            // Rows exist that the provenance file does not know: the file was lost or replaced. Apply refuses.
            if (await db.MemoryRecords.AnyAsync(r => r.Id == claimId, ct)) { Inc("provenance_missing"); return; }

            if (PreCheck(row, content, out var kind) is { } why) { Stop(kind, why, ext, sha, content, sources); return; }
            TryAttributes(row, out var mode, out var certainty, out var basis, out var precision);

            var d = decisions.Claims.TryGetValue(ext, out var dec) ? dec : (JsonElement?)null;
            var action = d is { } dd ? Str(dd, "action") : null;
            var target = claimId;
            MemoryRecord? reinforced = null;
            if (action == "reinforce")
            {
                if (!Guid.TryParse(Str(d!.Value, "target"), out target)) throw new AdminRefusedException("reinforce without a valid target: " + ext);
                reinforced = await db.MemoryRecords.FirstOrDefaultAsync(r => r.Id == target, ct);
                if (reinforced is null || reinforced.Status != MemoryStatus.Active) { Stop("refused", "reinforce_target", ext, sha, content, sources); return; }
            }
            else if (action == "hold") { Stop("held", Str(d!.Value, "reason") ?? "decision", ext, sha, content, sources); return; }
            else if (action == "skip") { Inc("skipped"); prov.Claim(run, ext, sha, null, "skipped", Str(d!.Value, "reason")); return; }

            if (sources.Count == 0) { Stop("refused", "no_evidence", ext, sha, content, sources); return; }

            var participantRows = batch.Participants.GetValueOrDefault(ext) ?? [];
            var relationRows = batch.Relations.GetValueOrDefault(ext) ?? [];
            var ownerRole = DecideOwner(ext, content, participantRows, relationRows, d, out var ownerLinked);
            var otherCount = participantRows.Count(p => Str(p, "role") != "declarante" && Str(p, "entity_id") != batch.OwnerExt);
            if (ownerLinked is null) plan.Add(new PlanItem("owner_undetermined", ext, null, content));
            if (ownerLinked is null && otherCount == 0) { Stop("held", "no_subject", ext, sha, content, sources); return; }

            var plansByExt = new Dictionary<string, EntityPlan>(StringComparer.Ordinal);
            var needs = false;
            var attributedExt = Str(row, "attributed_to");
            foreach (var ent in participantRows.Select(p => Str(p, "entity_id") ?? "")
                .Concat(relationRows.SelectMany(r => new[] { Str(r, "subject") ?? "", Str(r, "object") ?? "" }))
                .Concat(attributedExt is null ? Array.Empty<string>() : new[] { attributedExt }))
            {
                if (ent.Length == 0 || ent == batch.OwnerExt || plansByExt.ContainsKey(ent)) continue;
                var entityPlan = await PlanEntityAsync(ent, ct);
                plansByExt[ent] = entityPlan;
                if (entityPlan.Needs)
                {
                    needs = true;
                    plan.Add(new PlanItem("needs_decision", ext, "entity", entityPlan.Name, new { entity = entityPlan.Ext }));
                }
            }
            if (needs) { Inc("needs_decision"); return; }

            var ids = plansByExt.Values.Where(p => p.Id is not null).Select(p => p.Id!.Value).ToList();
            if (ownerLinked is true) ids.Add(ownerId!.Value);
            if (await RestrictionStopAsync(ext, sha, content, sources, ids, ct)) return;

            var resolvedOthers = plansByExt.Values.Select(p => p.Id).ToList();
            var others = resolvedOthers.All(i => i is not null) ? resolvedOthers.Select(i => i!.Value).ToHashSet() : null;
            var stems = MemoryQueryTerms.Stems(content);
            if (reinforced is null)
            {
                if (await NearForgottenAsync(ext, sha, content, stems, others, d, sources, ct)) return;
                if (d is null)
                {
                    var triples = Triples(relationRows, plansByExt);
                    var candidates = (await LocalAsync(ct)).Where(r => r.Status == MemoryStatus.Active && !prov.IsOwnClaim(r.Id))
                        .Select(r => (Record: r, Jaccard: Jaccard(stems, r.Stems)))
                        .Where(x => x.Jaccard >= 0.5 || x.Record.Triples.Overlaps(triples) ||
                            (others is { Count: > 0 } && others.SetEquals(x.Record.Others) && x.Jaccard >= 0.25)).ToList();
                    if (candidates.Count > 0)
                    {
                        Inc("needs_decision");
                        Inc("needs_decision:candidate");
                        foreach (var (record, jaccard) in candidates)
                            plan.Add(new PlanItem("candidate", ext, "same_fact_or_not", content, new
                            {
                                target = record.Id, target_text = record.Content, jaccard = Math.Round(jaccard, 2),
                                differences = Differences(content, record.Content, mode, certainty, basis, basis == MemoryBasis.Reported ? AttributedId(attributedExt, plansByExt) : null, record, others),
                            }));
                        return;
                    }
                }
            }

            foreach (var entityPlan in plansByExt.Values) RecordEntity(entityPlan);
            var latest = sources.Max(TimeOf);
            if (reinforced is not null)
            {
                foreach (var s in sources) AddEvidence(ext, target, s, true);
                Confirm(reinforced, latest);
                prov.Claim(run, ext, sha, target, "reinforced", null);
                Inc("reinforced");
                // The relations ride on the attributes of the record that is reinforced, which it keeps.
                foreach (var rel in relationRows)
                    await WriteRelationAsync(rel, reinforced.Mode ?? MemoryMode.Actual, reinforced.Certainty ?? MemoryCertainty.Firm,
                        reinforced.Basis ?? MemoryBasis.Stated, target, ct);
            }
            else
            {
                var attributedId = basis != MemoryBasis.Reported ? null : AttributedId(attributedExt, plansByExt);
                foreach (var entityPlan in plansByExt.Values) await MaterializeAsync(entityPlan, ct);
                var attributes = new MemoryClaimAttributes(mode, certainty, basis, attributedId, null, null, Str(row, "time_text"), precision);
                var record = new MemoryRecord(content, null, null, now, attributes);
                db.Entry(record).Property(nameof(AuditableEntity.Id)).CurrentValue = claimId;
                record.ConfirmedByOwner(latest);
                db.Entry(record).Property(nameof(AuditableEntity.UpdatedAt)).CurrentValue = now;
                var participants = new List<MemoryParticipant>();
                if (ownerLinked is true)
                    participants.Add(new MemoryParticipant(claimId, ownerId, ownerRole!, null, null, null, MemoryParticipantLink.Resolved, now));
                foreach (var p in participantRows)
                {
                    var entExt = Str(p, "entity_id") ?? "";
                    var role = (Str(p, "role") ?? "").Replace('_', ' ');
                    if (role == "declarante" || entExt == batch.OwnerExt) continue;
                    var entityPlan = plansByExt[entExt];
                    var mention = entityPlan.Id is null ? entityPlan.Name : null;
                    if (participants.Any(x => x.EntityId == entityPlan.Id && x.Role == role && x.Mention == mention)) continue;
                    participants.Add(new MemoryParticipant(claimId, entityPlan.Id, role, mention, null, null,
                        entityPlan.Id is null ? MemoryParticipantLink.Pending : MemoryParticipantLink.Resolved, now));
                }
                foreach (var s in sources) AddEvidence(ext, claimId, s, false);
                await store.CreateClaimAsync(record, participants, now, ct);
                prov.Claim(run, ext, sha, claimId, "created", null);
                Inc("created");
                foreach (var rel in relationRows) await WriteRelationAsync(rel, mode, certainty, basis, claimId, ct);
            }
        }

        private Guid? AttributedId(string? attributedExt, Dictionary<string, EntityPlan> plansByExt) =>
            attributedExt is null ? null : attributedExt == batch.OwnerExt ? ownerId : plansByExt.GetValueOrDefault(attributedExt)?.Id;

        // Restrictions for EACH evidence with its own date and the resolved participants. True when the claim stopped here.
        private async Task<bool> RestrictionStopAsync(string ext, string sha, string content, List<JsonElement> sources, List<Guid> ids, CancellationToken ct)
        {
            var blocked = 0;
            foreach (var s in sources)
                if (!await store.MayLearnFromSourceAsync(ids, TimeOf(s), ct)) blocked++;
            if (blocked == 0) return false;
            Stop(blocked == sources.Count ? "refused" : "held", blocked == sources.Count ? "restricted" : "restricted_sources", ext, sha, content, sources);
            return true;
        }

        // Held when a Forgotten record shares all the claim's non-owner entities or its words are close. An explicit "new" with a
        // reason releases it only when every evidence is newer than the record's ForgottenAt or the reason says the facts differ.
        private async Task<bool> NearForgottenAsync(string ext, string sha, string content, IReadOnlySet<string> stems, HashSet<Guid>? others,
            JsonElement? decision, List<JsonElement> sources, CancellationToken ct)
        {
            var near = (await LocalAsync(ct)).Where(r => r.Status == MemoryStatus.Forgotten &&
                (others is { Count: > 0 } && others.IsSubsetOf(r.Others) || Jaccard(stems, r.Stems) >= 0.35)).ToList();
            if (near.Count == 0) return false;
            var reason = decision is { } d && Str(d, "action") == "new" ? Str(d, "reason") : null;
            var different = reason is not null && DifferentFactPhrases.Any(p => Fold(reason).Contains(p, StringComparison.Ordinal));
            var held = near.Where(r => !(reason is { Length: > 0 } &&
                (different || r.ForgottenAt is { } at && sources.All(s => TimeOf(s) > at)))).ToList();
            if (held.Count == 0) return false;
            Stop("held", "near_forgotten", ext, sha, content, sources, new { forgotten = held.Select(r => r.Id).ToList() });
            return true;
        }

        // New evidence for a claim that is already known. Only the original, still Active record takes it, after every check.
        private async Task ExtraEvidenceAsync(string ext, JsonElement row, string content, string sha, List<JsonElement> sources,
            ProvenanceClaim known, CancellationToken ct)
        {
            var fresh = sources.Where(s => !prov.KnowsEvidence(ext, Str(s, "conversation_id") ?? "", Str(s, "message_id") ?? "")).ToList();
            if (fresh.Count == 0 || known.Remapped || known.Final is null) return;
            var record = await db.MemoryRecords.FirstOrDefaultAsync(r => r.Id == known.Final, ct);
            if (record is null || record.Status != MemoryStatus.Active || record.SupersededById is not null) return;
            if (PreCheck(row, content, out var kind) is { } why) { Stop(kind, why, ext, sha, content, fresh); return; }
            var ids = await db.MemoryParticipants.AsNoTracking().Where(p => p.ClaimId == record.Id && p.EntityId != null)
                .Select(p => p.EntityId!.Value).ToListAsync(ct);
            if (await RestrictionStopAsync(ext, sha, content, fresh, ids, ct)) return;
            var others = ids.Where(i => i != ownerId).ToHashSet();
            var d = decisions.Claims.TryGetValue(ext, out var dec) ? dec : (JsonElement?)null;
            if (await NearForgottenAsync(ext, sha, content, MemoryQueryTerms.Stems(content), others, d, fresh, ct)) return;
            foreach (var s in fresh) AddEvidence(ext, record.Id, s, true);
            Confirm(record, fresh.Max(TimeOf));
        }

        private HashSet<(Guid, string, Guid)> Triples(List<JsonElement> relationRows, Dictionary<string, EntityPlan> plansByExt)
        {
            var result = new HashSet<(Guid, string, Guid)>();
            foreach (var rel in relationRows)
            {
                var a = EndOf(Str(rel, "subject") ?? "", plansByExt);
                var b = EndOf(Str(rel, "object") ?? "", plansByExt);
                if (a is null || b is null) continue;
                try { result.Add((a.Value, MemoryText.NormalizePredicate(Str(rel, "predicate") ?? ""), b.Value)); }
                catch (ArgumentException) { }
            }
            return result;
        }

        private Guid? EndOf(string ext, Dictionary<string, EntityPlan> plansByExt) =>
            ext == batch.OwnerExt ? ownerId : plansByExt.GetValueOrDefault(ext)?.Id;

        private static double Jaccard(IReadOnlySet<string> a, IReadOnlySet<string> b)
        {
            var common = a.Count(b.Contains);
            var union = a.Count + b.Count - common;
            return union == 0 ? 0 : (double)common / union;
        }

        // What differs between the incoming text and a local record, so the operator decides on facts and not on a score.
        private static List<string> Differences(string text, string other, MemoryMode mode, MemoryCertainty certainty, MemoryBasis basis,
            Guid? attributed, LocalRecord record, HashSet<Guid>? others)
        {
            var result = new List<string>();
            var a = Fold(text);
            var b = Fold(other);
            if (HasNegation(a) != HasNegation(b)) result.Add("negation");
            var na = Numbers(a);
            var nb = Numbers(b);
            if (!na.SetEquals(nb)) result.Add("numbers: " + string.Join(",", na.Order()) + " vs " + string.Join(",", nb.Order()));
            var ma = MonthsIn(a);
            var mb = MonthsIn(b);
            if (!ma.SetEquals(mb)) result.Add("dates: " + string.Join(",", ma.Order()) + " vs " + string.Join(",", mb.Order()));
            if (record.Mode is { } m && m != mode) result.Add("mode: " + mode + " vs " + m);
            if (record.Certainty is { } c && c != certainty) result.Add("certainty: " + certainty + " vs " + c);
            if (record.Basis is { } bs && bs != basis) result.Add("basis: " + basis + " vs " + bs);
            if (attributed != record.Attributed) result.Add("attribution");
            if (others is not null && !others.SetEquals(record.Others)) result.Add("participants");
            return result;
        }

        private static bool HasNegation(string folded) => Regex.Matches(folded, @"[a-z]+").Any(m => NegationWords.Contains(m.Value));
        private static HashSet<string> Numbers(string folded) => Regex.Matches(folded, @"\d+").Select(m => m.Value).ToHashSet();
        private static HashSet<string> MonthsIn(string folded) => Regex.Matches(folded, @"[a-z]+").Select(m => m.Value).Where(Months.Contains).ToHashSet();

        private string? DecideOwner(string ext, string content, List<JsonElement> participantRows, List<JsonElement> relationRows,
            JsonElement? decision, out bool? linked)
        {
            _ = ext;
            if (decision is { } d && d.TryGetProperty("owner", out var o))
            {
                if (o.ValueKind == JsonValueKind.False) { Inc("owner_not_linked"); linked = false; return null; }
                if (o.ValueKind == JsonValueKind.String)
                {
                    Inc("owner_linked"); linked = true;
                    return o.GetString()!.Replace('_', ' ');
                }
            }
            string? relationRole = null;
            foreach (var r in relationRows)
            {
                if (Str(r, "subject") == batch.OwnerExt) { relationRole = "sujeito"; break; }
                if (Str(r, "object") == batch.OwnerExt) relationRole ??= "envolvido";
            }
            var otherCount = participantRows.Count(p => Str(p, "role") != "declarante" && Str(p, "entity_id") != batch.OwnerExt);
            var firstPerson = Words(content).Any(w => Fold(w) is "eu" or "meu" or "minha" or "meus" or "minhas");
            var result = OwnerParticipation.Decide(ownerName, content, relationRole, otherCount, firstPerson);
            switch (result.Link)
            {
                case OwnerLink.Linked: Inc("owner_linked"); linked = true; return result.Role;
                case OwnerLink.NotLinked: Inc("owner_not_linked"); linked = false; return null;
                default: Inc("owner_undetermined"); linked = null; return null;
            }
        }

        // A nickname entity that a decision resolved to its bearer: the relation is about the word, not about the bearer.
        private bool IsResolvedNickname(string ext) =>
            batch.Entities.TryGetValue(ext, out var e) && Str(e, "kind") == "Apelido" &&
            decisions.Entities.TryGetValue(ext, out var dec) && dec is not ("new" or "hold");

        private async Task WriteRelationAsync(JsonElement rel, MemoryMode mode, MemoryCertainty certainty, MemoryBasis basis,
            Guid claimId, CancellationToken ct)
        {
            if (mode != MemoryMode.Actual || certainty != MemoryCertainty.Firm || basis != MemoryBasis.Stated)
            {
                Inc("relations_not_firm"); return;
            }
            var subject = Str(rel, "subject") ?? "";
            var obj = Str(rel, "object") ?? "";
            var predicate = Str(rel, "predicate") ?? "";
            if (IsResolvedNickname(subject) || IsResolvedNickname(obj)) { Inc("relation_about_name"); return; }
            if (subject == obj) { Inc("relations_dropped"); return; }
            var a = subject == batch.OwnerExt ? new EntityPlan(ownerId, false, false, subject, "", "") : await PlanEntityAsync(subject, ct);
            var b = obj == batch.OwnerExt ? new EntityPlan(ownerId, false, false, obj, "", "") : await PlanEntityAsync(obj, ct);
            if (a.Id is null || b.Id is null) { Inc("relations_waiting"); return; }
            if (a.Id == b.Id) { Inc("relations_dropped"); return; }
            await MaterializeAsync(a, ct);
            await MaterializeAsync(b, ct);
            var created = await store.AddRelationAsync(a.Id.Value, predicate, b.Id.Value, null, null, claimId, now, ct);
            Inc(created ? "relations_created" : "relations_reused");
        }

        private readonly HashSet<string> planning = new(StringComparer.Ordinal);

        // Resolves one batch entity without writing it. Order: decision, what it became before, name clash, new.
        private async Task<EntityPlan> PlanEntityAsync(string ext, CancellationToken ct)
        {
            if (plans.TryGetValue(ext, out var cached)) return cached;
            var row = batch.Entities.TryGetValue(ext, out var r) ? r : throw new AdminRefusedException("entity not declared in the batch: " + ext);
            var name = Str(row, "name") ?? "";
            var kind = Str(row, "kind") ?? "";
            var state = Str(row, "state") ?? "";
            var det = Det("entity", ext);
            EntityPlan plan;
            if (decisions.Entities.TryGetValue(ext, out var dec))
            {
                if (dec == "hold") plan = new EntityPlan(null, false, false, ext, name, kind);
                else if (dec == "new") plan = await NewPlanAsync(det, ext, name, kind, ct);
                else if (dec.StartsWith("ext:", StringComparison.Ordinal)) plan = planning.Add(ext) ? await PlanEntityAsync(dec[4..], ct) : throw new AdminRefusedException("entity decisions point to each other: " + ext);
                else if (Guid.TryParse(dec, out var g))
                {
                    if (!await db.MemoryEntities.AnyAsync(e => e.Id == g, ct)) throw new AdminRefusedException("decision points to an unknown entity: " + dec);
                    plan = new EntityPlan(await FollowMergeAsync(g, ct), false, false, ext, name, kind);
                }
                else throw new AdminRefusedException("invalid entity decision for " + ext);
            }
            else if (state == "unresolved") plan = new EntityPlan(null, false, false, ext, name, kind);
            else if (prov.FindEntity(ext) is { } before && await db.MemoryEntities.AnyAsync(e => e.Id == before, ct))
                plan = new EntityPlan(await FollowMergeAsync(before, ct), false, false, ext, name, kind);
            else if (await db.MemoryEntities.AnyAsync(e => e.Id == det, ct))
            {
                if (!prov.KnowsEntity(ext)) Inc("provenance_missing");
                plan = new EntityPlan(await FollowMergeAsync(det, ct), false, false, ext, name, kind);
            }
            else if (state == "match_required" || localNames!.Contains(Fold(name)) || batchNames!.Contains(Fold(name)))
                plan = new EntityPlan(null, false, true, ext, name, kind);
            else plan = new EntityPlan(det, true, false, ext, name, kind);
            if (plan.Id is null && !plan.Needs) Inc("entities_pending");
            plans[ext] = plan;
            return plan;
        }

        private async Task<EntityPlan> NewPlanAsync(Guid det, string ext, string name, string kind, CancellationToken ct)
        {
            if (!await db.MemoryEntities.AnyAsync(e => e.Id == det, ct)) return new EntityPlan(det, true, false, ext, name, kind);
            if (!prov.KnowsEntity(ext)) Inc("provenance_missing");
            return new EntityPlan(det, false, false, ext, name, kind);
        }

        private async Task<Guid> FollowMergeAsync(Guid id, CancellationToken ct)
        {
            Inc("entities_matched");
            var seen = new HashSet<Guid>();
            while (seen.Add(id) && await db.MemoryEntities.Where(e => e.Id == id).Select(e => e.MergedIntoId).FirstAsync(ct) is { } next) id = next;
            return id;
        }

        // The entity line of provenance, written only for entities a claim actually used.
        private void RecordEntity(EntityPlan plan)
        {
            if (plan.Create) return; // written by MaterializeAsync with its id
            prov.Entity(run, plan.Ext, plan.Name, plan.Id, plan.Id is null ? "pending" : "matched");
        }

        private async Task MaterializeAsync(EntityPlan plan, CancellationToken ct)
        {
            if (!plan.Create || plan.Id is null) return;
            if (await db.MemoryEntities.AnyAsync(e => e.Id == plan.Id.Value, ct)) return;
            var entity = new MemoryEntity(plan.Name, plan.Kind, now);
            db.Entry(entity).Property(nameof(AuditableEntity.Id)).CurrentValue = plan.Id.Value;
            db.MemoryEntities.Add(entity);
            db.MemoryProjectionJobs.Add(new MemoryProjectionJob(MemoryProjectionTarget.Graph, MemoryAggregateType.MemoryEntity,
                plan.Id.Value, 1, MemoryProjectionOperation.Upsert, now));
            Inc("entities_created");
            prov.Entity(run, plan.Ext, plan.Name, plan.Id, "created");
            foreach (var alias in batch.Aliases.Where(a => Str(a, "entity_id") == plan.Ext))
            {
                var surface = Str(alias, "surface") ?? "";
                var scope = Str(alias, "scope");
                // Only approved aliases are stored: a scoped nickname is not a universal name. The rest stays in provenance with its scope.
                if (!decisions.Aliases.Contains(plan.Ext + "|" + surface))
                {
                    Inc("alias_scoped");
                    prov.Alias(run, plan.Ext, surface, scope, "scoped");
                    continue;
                }
                db.MemoryEntityAliases.Add(new MemoryEntityAlias(plan.Id.Value, surface, now));
                Inc("aliases");
                prov.Alias(run, plan.Ext, surface, scope, "stored");
            }
            await db.SaveChangesAsync(ct);
        }

        // Adds one evidence unless the same one is known. A reinforced record may already hold an equal statement of that date.
        private void AddEvidence(string ext, Guid claimId, JsonElement source, bool checkExisting)
        {
            var at = TimeOf(source);
            if (checkExisting && (prov.KnowsEvidence(ext, Str(source, "conversation_id") ?? "", Str(source, "message_id") ?? "") ||
                db.MemoryEvidences.Any(e => e.MemoryId == claimId && e.SourceKind == MemorySourceKind.UserStatement && e.ObservedAt == at)))
            {
                Inc("evidence_existing");
                ProvenanceEvidence(ext, source, null, "existing");
                return;
            }
            var evidence = new MemoryEvidence(claimId, MemorySourceKind.UserStatement, null, null, at, now);
            db.MemoryEvidences.Add(evidence);
            Inc("evidence_created");
            ProvenanceEvidence(ext, source, evidence.Id, "created");
        }

        // LastConfirmedAt moves forward only; the row itself was touched now, not at the time of the statement.
        private void Confirm(MemoryRecord record, DateTimeOffset at)
        {
            record.ConfirmedByOwner(at);
            db.Entry(record).Property(nameof(AuditableEntity.UpdatedAt)).CurrentValue = now;
        }

        public async Task LinksAsync(CancellationToken ct)
        {
            await InitAsync(ct);
            foreach (var link in batch.Links)
            {
                var newerExt = Str(link, "newer") ?? "";
                var olderExt = Str(link, "older") ?? "";
                var effectName = Str(link, "effect") ?? "";
                if (!EffectKinds.Contains(effectName) || !Enum.TryParse<MemoryClaimEffect>(effectName, out var effect))
                {
                    Inc("context_link");
                    prov.Link(run, newerExt, effectName, olderExt, "context");
                    continue;
                }
                var newerKnown = await ExistingClaimAsync(newerExt, ct);
                var olderKnown = await ExistingClaimAsync(olderExt, ct);
                if (newerKnown is null || olderKnown is null) { Inc("link_waiting"); continue; }
                var newer = newerKnown.Value.Id;
                var older = olderKnown.Value.Id;
                if (await db.MemoryClaimLinks.AnyAsync(l => l.SourceClaimId == newer && l.TargetClaimId == older && l.Effect == effect, ct))
                { Inc("effect_existing"); continue; }
                // A claim that maintenance corrected, merged or deleted is never touched again by a later import.
                if (newerKnown.Value.Remapped || olderKnown.Value.Remapped) { Inc("link_skipped"); continue; }
                await store.AddEffectAsync(newer, older, effect, now, ct);
                Inc("effects");
                prov.Link(run, newerExt, effectName, olderExt, "effect");
                if (effect == MemoryClaimEffect.Realizes) await EndIntentionAsync(newerExt, older, ct);
            }
        }

        // The date of telling is not the date of happening: only an Exact claim with a full date in its time text ends the intention.
        private async Task EndIntentionAsync(string newerExt, Guid olderId, CancellationToken ct)
        {
            var newer = batch.Claims.FirstOrDefault(c => Str(c, "id") == newerExt);
            if (newer.ValueKind != JsonValueKind.Object || Str(newer, "precision") != "Exact" || !TryFullDate(Str(newer, "time_text"), out var date)) return;
            var target = await db.MemoryRecords.FirstOrDefaultAsync(r => r.Id == olderId, ct);
            if (target is null || target.Status != MemoryStatus.Active || target.Mode != MemoryMode.Intended) return;
            var end = new DateTimeOffset(date, TimeSpan.Zero);
            if (await store.LatestStatementAsync(target.Id, ct) is { } latest && latest > end) { Inc("intention_not_ended"); return; }
            // A start that is not before the end cannot stay as a period: the intention ends without one.
            var from = target.ValidFrom is { } start && start < end ? start : (DateTimeOffset?)null;
            var confirmed = target.LastConfirmedAt;
            var next = await store.ReviseAsync(target.Id, MemorySupersessionKind.Revision, null, from, end, now, ct);
            if (confirmed is { } kept && await db.MemoryRecords.FirstOrDefaultAsync(r => r.Id == next.Id, ct) is { } revised) Confirm(revised, kept);
            prov.Remap(run, "claim", target.Id, next.Id, "revised");
            Inc("intentions_ended");
        }

        private static bool TryFullDate(string? text, out DateTime date)
        {
            date = default;
            if (text is null) return false;
            var iso = Regex.Match(text, @"\b(\d{4})-(\d{2})-(\d{2})\b");
            if (iso.Success) return DateTime.TryParseExact(iso.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
            var written = Regex.Match(Fold(text), @"\b(\d{1,2})o? de ([a-z]+) de (\d{4})\b");
            if (!written.Success || Array.IndexOf(Months, written.Groups[2].Value) is var month && month < 0) return false;
            try { date = new DateTime(int.Parse(written.Groups[3].Value), month + 1, int.Parse(written.Groups[1].Value), 0, 0, 0, DateTimeKind.Utc); return true; }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        // The local claim an external id stands for (the row the importer wrote or reinforced), and whether maintenance moved it since.
        private async Task<(Guid Id, bool Remapped)?> ExistingClaimAsync(string ext, CancellationToken ct)
        {
            if (prov.FindClaim(ext) is { Id: { } known } claim)
                return await db.MemoryRecords.AnyAsync(r => r.Id == known, ct) ? (known, claim.Remapped) : null;
            var id = Det("claim", ext);
            return await db.MemoryRecords.AnyAsync(r => r.Id == id, ct) ? (id, false) : null;
        }

        // Deterministic identity: the same external id under the same owner and provider always gets the same guid.
        private Guid Det(string table, string ext) => NameGuid("aegis-staging", ownerId!.Value.ToString("N"), provider, table, ext);

        private static bool TryAttributes(JsonElement row, out MemoryMode mode, out MemoryCertainty certainty,
            out MemoryBasis basis, out MemoryTimePrecision precision)
        {
            mode = default; certainty = default; basis = default; precision = default;
            return Enum.TryParse(Str(row, "mode"), false, out mode) && Enum.TryParse(Str(row, "certainty"), false, out certainty) &&
                Enum.TryParse(Str(row, "basis"), false, out basis) && Enum.TryParse(Str(row, "precision"), false, out precision);
        }
    }
}
