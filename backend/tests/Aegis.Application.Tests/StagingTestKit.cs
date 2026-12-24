// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Aegis.MemoryAdmin;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

// A disposable schema, a state folder and helpers to write fictional aegis-staging-1 batches. Owner is "Luís".
internal sealed class StagingTestKit : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    public const long BaseTime = 1750000000L; // 2025-06-15
    public const string StudyArea = "estudo-comportamento";
    public const string Provider = "fictional";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public string Schema { get; }
    public AegisDbContext Db { get; }
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "staging-kit-" + Guid.NewGuid().ToString("N"));
    public string State => Path.Combine(Root, "state");
    public string Connection => ConnectionFor(Schema);
    public Guid OwnerId { get; private set; }

    private StagingTestKit(string schema, AegisDbContext db)
    {
        Schema = schema; Db = db;
    }

    public static string ConnectionFor(string schema) => Environment.GetEnvironmentVariable("AEGIS_MEMORY_TEST_DATABASE") + ";Search Path=" + schema;

    public static AegisDbContext Open(string schema) => new(new DbContextOptionsBuilder<AegisDbContext>()
        .UseNpgsql(ConnectionFor(schema), options => options.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options);

    public static async Task<StagingTestKit> CreateAsync()
    {
        var schema = "kit_" + Guid.NewGuid().ToString("N");
        var db = Open(schema);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        await db.Database.MigrateAsync();
        var owner = new MemoryEntity("Luís", "Person", Now);
        db.MemoryEntities.Add(owner);
        await db.SaveChangesAsync();
        owner.MarkOwner(Now);
        await db.SaveChangesAsync();
        var kit = new StagingTestKit(schema, db) { OwnerId = owner.Id };
        Directory.CreateDirectory(kit.Root);
        return kit;
    }

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }

    public Guid ClaimId(string ext) => StagingImport.NameGuid("aegis-staging", OwnerId.ToString("N"), Provider, "claim", ext);

    // A claim with its source, evidence and the teller. Extra rows (participants, relations) are added by the caller.
    public static List<(string Table, object Row)> Claim(string id, string content, string mode = "Actual", string certainty = "Firm",
        string basis = "Stated", string precision = "Unknown", string? timeText = null, string area = "musica", string? attributedTo = null,
        long time = BaseTime, string message = "")
    {
        var message1 = message.Length > 0 ? message : "m-" + id;
        return
        [
            ("claim", new { id, area, content, mode, certainty, basis, attributed_to = attributedTo, time_text = timeText, precision,
                source_first = "s-" + id, source_last = "s-" + id, state = "open" }),
            ("source", new { id = "s-" + id, conversation_id = "conv-1", message_id = message1, seq = 1, source_time = time,
                role = "user", medium = "text", media = 0, digest = "d-" + id, decision = "keep" }),
            ("evidence", new { claim_id = id, source_id = "s-" + id }),
            ("participant", new { claim_id = id, entity_id = "e-owner", role = "declarante" }),
        ];
    }

    public static (string Table, object Row) Source(string claimId, string sourceId, string message, long time) =>
        ("source", new { id = sourceId, conversation_id = "conv-1", message_id = message, seq = 2, source_time = time,
            role = "user", medium = "text", media = 0, digest = "d-" + sourceId, decision = "keep" });

    public static (string Table, object Row) Evidence(string claimId, string sourceId) => ("evidence", new { claim_id = claimId, source_id = sourceId });

    public static (string Table, object Row) Participant(string claimId, string entity, string role = "envolvido") =>
        ("participant", new { claim_id = claimId, entity_id = entity, role });

    public static (string Table, object Row) Entity(string id, string name, string kind = "Person", string state = "unresolved") =>
        ("entity", new { id, kind, name, state });

    public static List<(string Table, object Row)> WithOwner(params IEnumerable<(string Table, object Row)>[] parts)
    {
        var rows = new List<(string Table, object Row)> { Entity("e-owner", "Luís", "Person", "bind_owner") };
        foreach (var part in parts) rows.AddRange(part);
        return rows;
    }

    public string WriteBatch(string name, IReadOnlyList<(string Table, object Row)> rows)
    {
        var dir = Path.Combine(Root, name);
        Directory.CreateDirectory(dir);
        var lote = string.Join('\n', rows.Select(r => JsonSerializer.Serialize(new { table = r.Table, row = r.Row }))) + "\n";
        File.WriteAllText(Path.Combine(dir, "lote.jsonl"), lote);
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lote))).ToLowerInvariant();
        File.WriteAllText(Path.Combine(dir, "manifesto.json"), JsonSerializer.Serialize(new
        {
            format = "aegis-staging-1", batch_sha256 = sha, batch_name = name, table_counts = rows.GroupBy(r => r.Table).ToDictionary(g => g.Key, g => g.Count()),
            study_only_area = StudyArea,
        }));
        return dir;
    }

    public string WriteDecisions(string json, string name = "decisions.json")
    {
        var path = Path.Combine(Root, name);
        File.WriteAllText(path, json);
        return path;
    }

    public Task<JsonElement> CliAsync(params string[] args) => CliWithInputAsync(null, args);

    public async Task<JsonElement> CliWithInputAsync(string? stdin, params string[] args)
    {
        var writer = new StringWriter();
        var code = await AdminCommands.RunAsync(args.Concat(["--state", State]).ToArray(), Connection, new FixedClock(), writer, default,
            stdin is null ? null : new StringReader(stdin));
        Assert.Equal(0, code);
        return JsonDocument.Parse(writer.ToString()).RootElement.Clone();
    }

    public Task<JsonElement> ImportAsync(string batch, string decisions, bool apply, string? only = null)
    {
        var args = new List<string> { "import", batch, "--provider", Provider, "--decisions", decisions };
        if (only is not null) { args.Add("--only"); args.Add(only); }
        if (apply) args.Add("--apply");
        return CliAsync(args.ToArray());
    }

    // Dry run first, as apply requires.
    public async Task<JsonElement> DryThenApplyAsync(string batch, string decisions)
    {
        await ImportAsync(batch, decisions, apply: false);
        return await ImportAsync(batch, decisions, apply: true);
    }

    public async Task<JsonElement> EditAsync(string planJson)
    {
        var path = Path.Combine(Root, "plan-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, planJson);
        await CliAsync("edit", path);
        return await CliAsync("edit", path, "--apply");
    }

    public async Task<JsonElement> RevertAsync(string run)
    {
        await CliAsync("revert", run);
        return await CliAsync("revert", run, "--apply");
    }

    public static int Count(JsonElement result, string key) =>
        result.GetProperty("counts").TryGetProperty(key, out var value) ? value.GetInt32() : 0;

    public const string NoDecisions = "{\"entities\":{},\"claims\":{},\"aliases\":[]}";

    public string ProvenanceFile => ProvenanceStore.FilePath(State, OwnerId, Provider);

    public IReadOnlyList<JsonElement> ProvenanceLines(string type) => File.ReadAllLines(ProvenanceFile).Skip(1)
        .Select(l => JsonDocument.Parse(l).RootElement.Clone()).Where(l => l.GetProperty("t").GetString() == type).ToList();

    // Every memory_* row except the projection queue, which revert never copies back.
    public async Task<Dictionary<RowRef, string>> RowsAsync()
    {
        await using var db = Open(Schema);
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        var snapshot = await MemorySnapshotReader.TakeAsync(connection, null, default);
        return snapshot.Rows.Where(r => r.Key.Table != MemoryFingerprint.ExcludedTable).ToDictionary(r => r.Key, r => r.Value);
    }

    public async Task<Dictionary<string, int>> CountsAsync()
    {
        await using var db = Open(Schema);
        return new()
        {
            ["records"] = await db.MemoryRecords.CountAsync(),
            ["entities"] = await db.MemoryEntities.CountAsync(),
            ["evidence"] = await db.MemoryEvidences.CountAsync(),
            ["relations"] = await db.MemoryRelations.CountAsync(),
            ["links"] = await db.MemoryClaimLinks.CountAsync(),
            ["participants"] = await db.MemoryParticipants.CountAsync(),
        };
    }
}
