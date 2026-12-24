// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Memory;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.MemoryAdmin;

public sealed record StagingInput(string BatchDir, string Provider, string DecisionsPath, string? OnlyPath);

public sealed record StagingResult(IReadOnlyDictionary<string, int> Counts, IReadOnlyDictionary<string, string> Fingerprint, bool Committed);

// Imports a batch of format aegis-staging-1. Checks run before any write. Claims go in blocks of 100, one ledger transaction each.
// shortcut: the provenance file, reinforce dedupe by evidence date, candidates and near-forgotten checks, and the Realizes end are
// not implemented yet; see the report counters for what is missing.
public static class StagingImport
{
    public const string Format = "aegis-staging-1";
    private const int BlockSize = 100;
    private static readonly HashSet<string> Tables = new(StringComparer.Ordinal)
        { "conversation", "source", "entity", "claim", "participant", "evidence", "relation", "alias", "link" };
    private static readonly HashSet<string> EffectKinds = new(StringComparer.Ordinal) { "Refines", "PartlyRealizes", "Realizes" };

    public static Guid NameGuid(params string[] parts)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', parts)))[..16];
        // Guid(byte[]) keeps the version nibble in byte 7 (the high byte of the third group).
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    // Runs the whole import. Dry run: all blocks in one transaction that is rolled back. Apply: one transaction per block.
    public static async Task<StagingResult> RunAsync(AegisDbContext db, string stateDir, StagingInput input, string run, bool dryRun,
        TimeProvider clock, Func<MemorySnapshot, string?>? gate, CancellationToken ct)
    {
        var batch = LoadBatch(input.BatchDir);
        var decisions = ParseDecisions(await File.ReadAllBytesAsync(input.DecisionsPath, ct));
        var only = input.OnlyPath is null ? null : (await File.ReadAllLinesAsync(input.OnlyPath, ct))
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);
        var chunks = batch.Claims.Where(c => only is null || only.Contains(Str(c, "id") ?? "")).Chunk(BlockSize).ToList();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var now = clock.GetUtcNow();

        if (dryRun)
        {
            try
            {
                var dry = await LedgerTransaction.ExecuteAsync(db, new LedgerBlock(stateDir, run, 1, "import", null, true), async before =>
                {
                    if (gate?.Invoke(before) is { } refusal) throw new AdminRefusedException(refusal);
                    foreach (var chunk in chunks)
                        await new ImportSession(db, batch, decisions, input.Provider, counts, now).ProcessAsync(chunk, ct);
                    await new ImportSession(db, batch, decisions, input.Provider, counts, now).LinksAsync(ct);
                }, ct);
                return new StagingResult(Sorted(counts), dry.Fingerprint, false);
            }
            finally
            {
                // The rollback leaves the rows the dry run added still tracked; a real run in the same context would then conflict.
                db.ChangeTracker.Clear();
            }
        }

        IReadOnlyDictionary<string, string>? fingerprint = null;
        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            var block = await LedgerTransaction.ExecuteAsync(db, new LedgerBlock(stateDir, run, i + 1, "import", null, false), async before =>
            {
                if (i == 0 && gate?.Invoke(before) is { } refusal) throw new AdminRefusedException(refusal);
                await new ImportSession(db, batch, decisions, input.Provider, counts, now).ProcessAsync(chunk, ct);
            }, ct);
            fingerprint ??= block.Fingerprint;
        }
        var links = await LedgerTransaction.ExecuteAsync(db, new LedgerBlock(stateDir, run, chunks.Count + 1, "import", null, false), async _ =>
        {
            await new ImportSession(db, batch, decisions, input.Provider, counts, now).LinksAsync(ct);
        }, ct);
        return new StagingResult(Sorted(counts), fingerprint ?? links.Fingerprint, true);
    }

    private static IReadOnlyDictionary<string, int> Sorted(Dictionary<string, int> counts) =>
        counts.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    // ---- Batch loading: format, sha256 and counts are checked before anything else. ----

    public sealed class Batch
    {
        public required string StudyOnlyArea { get; init; }
        public required List<JsonElement> Claims { get; init; }
        public required Dictionary<string, JsonElement> Entities { get; init; }
        public required Dictionary<string, JsonElement> Sources { get; init; }
        public required Dictionary<string, List<JsonElement>> Participants { get; init; }
        public required Dictionary<string, List<JsonElement>> Evidence { get; init; }
        public required Dictionary<string, List<JsonElement>> Relations { get; init; }
        public required List<JsonElement> Links { get; init; }
        public required List<JsonElement> Aliases { get; init; }
        public required string OwnerExt { get; init; }
    }

    public static Batch LoadBatch(string dir)
    {
        using var manifestDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "manifesto.json")));
        var manifest = manifestDoc.RootElement;
        if (Str(manifest, "format") != Format) throw new AdminRefusedException("batch format is not " + Format);
        var lote = File.ReadAllBytes(Path.Combine(dir, "lote.jsonl"));
        var sha = Convert.ToHexString(SHA256.HashData(lote)).ToLowerInvariant();
        if (!string.Equals(sha, Str(manifest, "batch_sha256"), StringComparison.OrdinalIgnoreCase))
            throw new AdminRefusedException("batch sha256 does not match the manifest");

        var actual = new Dictionary<string, int>(StringComparer.Ordinal);
        var batch = new Batch
        {
            StudyOnlyArea = Str(manifest, "study_only_area") ?? "",
            Claims = [], Entities = new(StringComparer.Ordinal), Sources = new(StringComparer.Ordinal),
            Participants = new(StringComparer.Ordinal), Evidence = new(StringComparer.Ordinal), Relations = new(StringComparer.Ordinal),
            Links = [], Aliases = [], OwnerExt = "",
        };
        foreach (var line in Encoding.UTF8.GetString(lote).Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            using var doc = JsonDocument.Parse(line);
            var table = Str(doc.RootElement, "table") ?? "";
            if (!Tables.Contains(table)) throw new AdminRefusedException("unknown table in batch: " + table);
            var row = doc.RootElement.GetProperty("row").Clone();
            actual[table] = actual.GetValueOrDefault(table) + 1;
            switch (table)
            {
                case "claim": batch.Claims.Add(row); break;
                case "entity": batch.Entities[Str(row, "id")!] = row; break;
                case "source": batch.Sources[Str(row, "id")!] = row; break;
                case "participant": Add(batch.Participants, Str(row, "claim_id")!, row); break;
                case "evidence": Add(batch.Evidence, Str(row, "claim_id")!, row); break;
                case "relation": Add(batch.Relations, Str(row, "claim_id")!, row); break;
                case "link": batch.Links.Add(row); break;
                case "alias": batch.Aliases.Add(row); break;
            }
        }
        if (manifest.TryGetProperty("table_counts", out var declared))
            foreach (var prop in declared.EnumerateObject())
                if (prop.Value.GetInt32() != actual.GetValueOrDefault(prop.Name))
                    throw new AdminRefusedException("row count of " + prop.Name + " does not match the manifest");
        var owners = batch.Entities.Where(kv => Str(kv.Value, "state") == "bind_owner").Select(kv => kv.Key).ToList();
        if (owners.Count != 1) throw new AdminRefusedException("the batch must bind exactly one owner entity");
        return new Batch
        {
            StudyOnlyArea = batch.StudyOnlyArea, Claims = batch.Claims, Entities = batch.Entities, Sources = batch.Sources,
            Participants = batch.Participants, Evidence = batch.Evidence, Relations = batch.Relations, Links = batch.Links,
            Aliases = batch.Aliases, OwnerExt = owners[0],
        };
    }

    private sealed record Decisions(Dictionary<string, string> Entities, Dictionary<string, JsonElement> Claims, HashSet<string> Aliases);

    private static Decisions ParseDecisions(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        var entities = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("entities", out var e))
            foreach (var p in e.EnumerateObject()) entities[p.Name] = p.Value.GetString() ?? "";
        var claims = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (root.TryGetProperty("claims", out var c))
            foreach (var p in c.EnumerateObject()) claims[p.Name] = p.Value.Clone();
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetProperty("aliases", out var a))
            foreach (var item in a.EnumerateArray()) aliases.Add(item.GetString() ?? "");
        return new Decisions(entities, claims, aliases);
    }

    // ---- One block of claims (or the links) inside one ledger transaction. ----

    private sealed record EntityPlan(Guid? Id, bool Create, bool Needs, string Ext, string Name, string Kind);

    private sealed class ImportSession(AegisDbContext db, Batch batch, Decisions decisions, string provider,
        Dictionary<string, int> counts, DateTimeOffset now)
    {
        private readonly MemoryClaimStore store = new(db);
        private readonly Dictionary<string, EntityPlan> plans = new(StringComparer.Ordinal);
        private Guid? ownerId;
        private string ownerName = "";
        private HashSet<string>? localNames;
        private HashSet<string>? batchNames;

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

        private async Task ProcessClaimAsync(JsonElement row, CancellationToken ct)
        {
            var ext = Str(row, "id") ?? throw new AdminRefusedException("claim without id");
            var claimId = Det("claim", ext);
            if (await db.MemoryRecords.AnyAsync(r => r.Id == claimId, ct)) { Inc("already_imported"); return; }

            var content = Str(row, "content") ?? "";
            if (Str(row, "area") == batch.StudyOnlyArea) { Inc("held:behaviour_observation"); return; }
            if (MemorySecretGuard.ContainsSecret(content)) { Inc("refused:secret"); return; }
            if (content.Length > MemoryText.MaxContentLength) { Inc("held:length"); return; }
            if (!TryAttributes(row, out var mode, out var certainty, out var basis, out var precision)) { Inc("refused:invalid_field"); return; }

            var d = decisions.Claims.TryGetValue(ext, out var dec) ? dec : (JsonElement?)null;
            var action = d is { } dd ? Str(dd, "action") : null;
            var target = claimId;
            var reinforce = false;
            if (action == "reinforce")
            {
                if (!Guid.TryParse(Str(d!.Value, "target"), out target)) throw new AdminRefusedException("reinforce without a valid target: " + ext);
                var existing = await db.MemoryRecords.FirstOrDefaultAsync(r => r.Id == target, ct);
                if (existing is null || existing.Status != MemoryStatus.Active) { Inc("refused:reinforce_target"); return; }
                reinforce = true;
            }
            else if (action == "hold") { Inc("held:" + (Str(d!.Value, "reason") ?? "decision")); return; }
            else if (action == "skip") { Inc("skipped"); return; }

            var sources = (batch.Evidence.GetValueOrDefault(ext) ?? new List<JsonElement>()).Select(e => Str(e, "source_id") ?? "")
                .Select(id => batch.Sources.TryGetValue(id, out var s) ? s : throw new AdminRefusedException("evidence points to an unknown source: " + id))
                .ToList();
            if (sources.Count == 0) { Inc("refused:no_evidence"); return; }

            var participantRows = batch.Participants.GetValueOrDefault(ext) ?? new List<JsonElement>();
            var relationRows = batch.Relations.GetValueOrDefault(ext) ?? new List<JsonElement>();
            var ownerRole = DecideOwner(ext, content, participantRows, relationRows, d, out var ownerLinked);
            var otherCount = participantRows.Count(p => Str(p, "role") != "declarante" && Str(p, "entity_id") != batch.OwnerExt);
            if (ownerLinked is null && otherCount == 0) { Inc("held:no_subject"); return; }

            var plansByExt = new Dictionary<string, EntityPlan>(StringComparer.Ordinal);
            var needs = false;
            var attributedExt = Str(row, "attributed_to");
            foreach (var ent in participantRows.Select(p => Str(p, "entity_id") ?? "")
                .Concat(relationRows.SelectMany(r => new[] { Str(r, "subject") ?? "", Str(r, "object") ?? "" }))
                .Concat(attributedExt is null ? Array.Empty<string>() : new[] { attributedExt }))
            {
                if (ent.Length == 0 || ent == batch.OwnerExt || plansByExt.ContainsKey(ent)) continue;
                var plan = await PlanEntityAsync(ent, ct);
                plansByExt[ent] = plan;
                needs |= plan.Needs;
            }
            if (needs) { Inc("needs_decision"); return; }

            var ids = plansByExt.Values.Where(p => p.Id is not null).Select(p => p.Id!.Value).ToList();
            if (ownerLinked is true) ids.Add(ownerId!.Value);
            var blocked = 0;
            foreach (var s in sources)
                if (!await store.MayLearnFromSourceAsync(ids, DateTimeOffset.FromUnixTimeSeconds(Lng(s, "source_time")), ct)) blocked++;
            if (blocked == sources.Count) { Inc("refused:restricted"); return; }
            if (blocked > 0) { Inc("held:restricted_sources"); return; }

            if (reinforce)
            {
                foreach (var s in sources) AddEvidence(target, s);
                Inc("reinforced");
            }
            else
            {
                var attributedId = basis != MemoryBasis.Reported || attributedExt is null ? null
                    : attributedExt == batch.OwnerExt ? ownerId : plansByExt[attributedExt].Id;
                foreach (var plan in plansByExt.Values) await MaterializeAsync(plan, ct);
                var attributes = new MemoryClaimAttributes(mode, certainty, basis, attributedId, null, null,
                    Str(row, "time_text"), precision);
                var record = new MemoryRecord(content, null, null, now, attributes);
                db.Entry(record).Property(nameof(AuditableEntity.Id)).CurrentValue = claimId;
                record.ConfirmedByOwner(sources.Max(s => DateTimeOffset.FromUnixTimeSeconds(Lng(s, "source_time"))));
                db.Entry(record).Property(nameof(AuditableEntity.UpdatedAt)).CurrentValue = now;
                var participants = new List<MemoryParticipant>();
                if (ownerLinked is true)
                    participants.Add(new MemoryParticipant(claimId, ownerId, ownerRole!, null, null, null, MemoryParticipantLink.Resolved, now));
                foreach (var p in participantRows)
                {
                    var entExt = Str(p, "entity_id") ?? "";
                    var role = (Str(p, "role") ?? "").Replace('_', ' ');
                    if (role == "declarante" || entExt == batch.OwnerExt) continue;
                    var plan = plansByExt[entExt];
                    var mention = plan.Id is null ? plan.Name : null;
                    if (participants.Any(x => x.EntityId == plan.Id && x.Role == role && x.Mention == mention)) continue;
                    participants.Add(new MemoryParticipant(claimId, plan.Id, role, mention, null, null,
                        plan.Id is null ? MemoryParticipantLink.Pending : MemoryParticipantLink.Resolved, now));
                }
                foreach (var s in sources) AddEvidence(claimId, s);
                await store.CreateClaimAsync(record, participants, now, ct);
                Inc("created");
            }

            foreach (var rel in relationRows)
                await WriteRelationAsync(rel, mode, certainty, basis, target, plansByExt, ct);
        }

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

        private async Task WriteRelationAsync(JsonElement rel, MemoryMode mode, MemoryCertainty certainty, MemoryBasis basis,
            Guid claimId, Dictionary<string, EntityPlan> plansByExt, CancellationToken ct)
        {
            if (mode != MemoryMode.Actual || certainty != MemoryCertainty.Firm || basis != MemoryBasis.Stated)
            {
                Inc("relations_not_firm"); return;
            }
            var subject = Str(rel, "subject") ?? "";
            var obj = Str(rel, "object") ?? "";
            var predicate = Str(rel, "predicate") ?? "";
            if (batch.Entities.TryGetValue(subject, out var s) && Str(s, "kind") == "Apelido" ||
                batch.Entities.TryGetValue(obj, out var o) && Str(o, "kind") == "Apelido")
            { Inc("relation_about_name"); return; }
            if (subject == obj) { Inc("relations_dropped"); return; }
            var a = subject == batch.OwnerExt ? new EntityPlan(ownerId, false, false, subject, "", "") : await PlanEntityAsync(subject, ct);
            var b = obj == batch.OwnerExt ? new EntityPlan(ownerId, false, false, obj, "", "") : await PlanEntityAsync(obj, ct);
            if (a.Id is null || b.Id is null) { Inc("relations_waiting"); return; }
            if (a.Id == b.Id) { Inc("relations_dropped"); return; }
            await MaterializeAsync(a, ct);
            await MaterializeAsync(b, ct);
            var created = await store.AddRelationAsync(a.Id.Value, predicate, b.Id.Value, null, null, claimId, now, ct);
            Inc(created ? "relations_created" : "relations_reused");
            _ = plansByExt;
        }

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
                else if (dec.StartsWith("ext:", StringComparison.Ordinal)) plan = await PlanEntityAsync(dec[4..], ct);
                else if (Guid.TryParse(dec, out var g))
                {
                    if (!await db.MemoryEntities.AnyAsync(e => e.Id == g, ct)) throw new AdminRefusedException("decision points to an unknown entity: " + dec);
                    plan = new EntityPlan(await FollowMergeAsync(g, ct), false, false, ext, name, kind);
                }
                else throw new AdminRefusedException("invalid entity decision for " + ext);
            }
            else if (state == "unresolved") plan = new EntityPlan(null, false, false, ext, name, kind);
            else if (await db.MemoryEntities.AnyAsync(e => e.Id == det, ct))
                plan = new EntityPlan(await FollowMergeAsync(det, ct), false, false, ext, name, kind);
            else if (state == "match_required" || localNames!.Contains(Fold(name)) || batchNames!.Contains(Fold(name)))
                plan = new EntityPlan(null, false, true, ext, name, kind);
            else plan = new EntityPlan(det, true, false, ext, name, kind);
            if (plan.Id is null && !plan.Needs) Inc("entities_pending");
            plans[ext] = plan;
            return plan;
        }

        private async Task<EntityPlan> NewPlanAsync(Guid det, string ext, string name, string kind, CancellationToken ct) =>
            await db.MemoryEntities.AnyAsync(e => e.Id == det, ct)
                ? new EntityPlan(det, false, false, ext, name, kind)
                : new EntityPlan(det, true, false, ext, name, kind);

        private async Task<Guid> FollowMergeAsync(Guid id, CancellationToken ct)
        {
            var entity = await db.MemoryEntities.FirstAsync(e => e.Id == id, ct);
            Inc("entities_matched");
            return entity.MergedIntoId ?? entity.Id;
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
            foreach (var alias in batch.Aliases.Where(a => Str(a, "entity_id") == plan.Ext))
            {
                var surface = Str(alias, "surface") ?? "";
                if (!decisions.Aliases.Contains(plan.Ext + "|" + surface)) { Inc("alias_not_approved"); continue; }
                if (!string.IsNullOrEmpty(Str(alias, "scope"))) { Inc("alias_scoped"); continue; }
                db.MemoryEntityAliases.Add(new MemoryEntityAlias(plan.Id.Value, surface, now));
                Inc("aliases");
            }
            await db.SaveChangesAsync(ct);
        }

        private void AddEvidence(Guid claimId, JsonElement source)
        {
            db.MemoryEvidences.Add(new MemoryEvidence(claimId, MemorySourceKind.UserStatement, null, null,
                DateTimeOffset.FromUnixTimeSeconds(Lng(source, "source_time")), now));
            Inc("evidence_created");
        }

        public async Task LinksAsync(CancellationToken ct)
        {
            await InitAsync(ct);
            foreach (var link in batch.Links)
            {
                var effectName = Str(link, "effect") ?? "";
                if (!EffectKinds.Contains(effectName) || !Enum.TryParse<MemoryClaimEffect>(effectName, out var effect))
                {
                    Inc("context_link");
                    continue;
                }
                var newer = await ExistingClaimAsync(Str(link, "newer") ?? "", ct);
                var older = await ExistingClaimAsync(Str(link, "older") ?? "", ct);
                if (newer is null || older is null) { Inc("link_waiting"); continue; }
                if (await db.MemoryClaimLinks.AnyAsync(l => l.SourceClaimId == newer && l.TargetClaimId == older && l.Effect == effect, ct))
                { Inc("effect_existing"); continue; }
                await store.AddEffectAsync(newer.Value, older.Value, effect, now, ct);
                Inc("effects");
            }
        }

        private async Task<Guid?> ExistingClaimAsync(string ext, CancellationToken ct)
        {
            var id = Det("claim", ext);
            return await db.MemoryRecords.AnyAsync(r => r.Id == id, ct) ? id : null;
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

    // ---- Helpers ----

    private static void Add(Dictionary<string, List<JsonElement>> map, string key, JsonElement row)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        list.Add(row);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Lng(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : throw new AdminRefusedException("missing number: " + name);

    private static IEnumerable<string> Words(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim(',', '.', ';', ':', '!', '?', '"'));

    // Accents and case are folded; symbols such as + and # are kept.
    private static string Fold(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
