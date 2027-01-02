// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aegis.Application.Nodes;

namespace Aegis.Api.Nodes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WakeSample(int SchemaVersion, DateTimeOffset ActivatedAt, Guid GroupId, string Origin,
    string? AppVersion, long? Build, string? ModelVersion, string? ModelSha256,
    double? InstantaneousScore, double? DecisionScore, double? VerifierScore, string Sha256, byte[] Wav,
    string Disposition = "candidate", string? PostSha256 = null, byte[]? PostWav = null, string? CommandDisposition = null,
    int? Block = null, int? Distance = null, string? MusicKind = null, double? Level = null, bool? WithCall = null,
    string? Situation = null, string? Speaker = null,
    string? EchoWay = null, string? EchoPart = null, string? Phrase = null, int? MomentMs = null, string? ReferenceSha256 = null, byte[]? ReferenceWav = null);

public sealed partial class WakeDatasetStore(IConfiguration configuration)
{
    public const int MaximumWav = 44 + 35200 * 2;
    /// <summary>Guided calls keep about 1 s around the word: up to 4 s.</summary>
    public const int MaximumGuidedWav = 44 + 64000 * 2;
    /// <summary>"Teste de eco" keeps whole stretches of up to 64 s, and the reference she played beside each one.</summary>
    /// <summary>Every other sample is far below 1 MiB; only an echo recording (two WAVs in base64) needs the room.</summary>
    public const int MaximumRequestBytes = 8 * 1024 * 1024;
    public const int MaximumEchoWav = 44 + 16000 * 64 * 2;
    private readonly string root = configuration["WakeDataset:Directory"] ?? "/var/lib/aegis/wake-dataset";
    private readonly long quota = configuration.GetValue<long>("WakeDataset:MaximumBytes", 1024L * 1024 * 1024);
    private readonly SemaphoreSlim writer = new(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private long? used;
    public const int MaximumModel = 4 * 1024 * 1024;
    private readonly string modelPath = configuration["WakeDataset:ModelPath"] ?? Path.Combine(configuration["WakeDataset:Directory"] ?? "/var/lib/aegis/wake-dataset", "model", "aegis-open-v2.zip");

    /// <summary>The private detector bundle kept beside the dataset; the path comes from configuration, never from a request.</summary>
    public string ModelFile() => File.Exists(modelPath) && new FileInfo(modelPath).Length is > 0 and <= MaximumModel
        ? modelPath : throw new NodeException("wake_model_missing", "O servidor não tem o detector de ativação.", 404);

    public async Task SaveAsync(Guid node, Guid eventId, WakeSample sample, CancellationToken ct)
    {
        if (node == Guid.Empty || eventId == Guid.Empty || sample.SchemaVersion != 1 ||
            sample.GroupId == Guid.Empty || sample.ActivatedAt == default || sample.Origin is not ("wake_word" or "diagnostic" or "music_aec" or "guided_call" or "echo_test") || !ValidMusicLabels(sample) || !ValidGuidedLabels(sample) || !ValidEchoLabels(sample) ||
            sample.AppVersion?.Length > 96 || sample.ModelVersion?.Length > 160 || sample.Build is < 0 ||
            sample.ModelSha256 is { } hash && (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) ||
            !Score(sample.InstantaneousScore) || !Score(sample.DecisionScore) || !Score(sample.VerifierScore) ||
            sample.Disposition is not ("activated" or "election_lost" or "verifier_rejected" or "unavailable" or "candidate") ||
            sample.CommandDisposition is not (null or "accepted" or "ignored" or "no_speech" or "cancelled" or "unknown") ||
            !ValidAudio(sample.Wav, sample.Sha256, sample.Origin == "guided_call" ? MaximumGuidedWav : sample.Origin == "echo_test" ? MaximumEchoWav : MaximumWav) ||
            (sample.PostWav is null ? sample.PostSha256 is not null : !ValidAudio(sample.PostWav, sample.PostSha256, 44 + 320000 * 2)))
            throw new NodeException("invalid_wake_sample", "A amostra de ativação é inválida.");

        var payload = JsonSerializer.SerializeToUtf8Bytes(sample, Json);
        var folder = NodeFolder(node);
        var destination = SamplePath(node, eventId, ".json");
        await writer.WaitAsync(ct);
        try
        {
            if (File.Exists(SamplePath(node, eventId, ".deleted")))
            {
                if (File.Exists(destination))
                {
                    File.Delete(destination);
                    File.Delete(SamplePath(node, eventId, ".meta"));
                    used = null;
                }
                return;
            }
            EnsurePrivateDirectory(folder);
            if (File.Exists(destination))
            {
                var previous = await File.ReadAllBytesAsync(destination, ct);
                if (!previous.AsSpan().SequenceEqual(payload))
                    throw new NodeException("wake_sample_conflict", "Este identificador pertence a outra amostra.", 409);
                return;
            }

            if (used is null || used + payload.Length > quota)
                used = Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length);
            if (used + payload.Length > quota)
            {
                if (!File.Exists(QuotaMarker(node))) await WriteAtomicAsync(QuotaMarker(node), [], ct);
                throw new NodeException("wake_dataset_full", "A coleta central atingiu o limite de armazenamento.", 507);
            }
            // Commit the immutable recording last. Readers and replays only consider committed recordings.
            var entry = WakeDatasetEntry.From(node, eventId, sample, payload.Length);
            await WriteMetadataAsync(entry, ct);
            await WriteAtomicAsync(destination, payload, ct);
            if (index is not null) index[(node, eventId)] = entry;
            used += payload.Length;
            File.Delete(QuotaMarker(node));
        }
        finally { writer.Release(); }
    }

    private static bool Score(double? value) => value is null or (>= 0 and <= 1);

    /// <summary>Calls recorded with music carry their labels; every other origin carries none.</summary>
    private static bool ValidMusicLabels(WakeSample s) => s.Origin == "music_aec"
        ? s.Situation is null && s.Speaker is null && s.Block is >= 1 and <= 3 && s.Distance is >= 1 and <= 3 && s.MusicKind is "calm" or "singing" or "heavy" &&
          s.Level is { } level && double.IsFinite(level) && level is >= -120 and <= 0 && s.WithCall is not null
        : s.Block is null && s.Distance is null && s.MusicKind is null && s.Level is null && (s.WithCall is null || s.Origin == "guided_call");

    /// <summary>Guided recordings arrive already labelled: where, who, and whether it is a call ("Aegis") or not.</summary>
    public static readonly string[] Situations = ["near", "far", "other_room", "tv_on", "shower", "fan", "quiet_voice", "sleepy", "hurry", "street", "other"];
    public static readonly string[] Speakers = ["me", "other_man", "woman"];

    private static bool ValidGuidedLabels(WakeSample s) => s.Origin == "guided_call"
        ? s.Situation is { } situation && Situations.Contains(situation) && s.Speaker is { } speaker && Speakers.Contains(speaker) &&
          s.WithCall is not null && s.Disposition == "candidate" && s.PostWav is null &&
          s.Block is null && s.Distance is null && s.MusicKind is null && s.Level is null
        : s.Situation is null && s.Speaker is null;

    public static readonly string[] EchoWays = ["speaker_builtin", "speaker_own", "headphones"];
    public static readonly string[] EchoParts = ["alone", "phrase", "tv"];
    public static readonly string[] EchoPhrases = ["aham", "hum", "nossa_que_legal", "serio", "para", "espera", "nao_e_terca", "nao_e_quarta", "e_amanha", "e_depois"];

    /// <summary>An echo recording carries its way, its part and, for a phrase, the phrase and the moment it was asked; the reference she played has the same length, so sample i of each is the same instant.</summary>
    private static bool ValidEchoLabels(WakeSample s) => s.Origin == "echo_test"
        ? s.EchoWay is { } way && EchoWays.Contains(way) && s.EchoPart is { } part && EchoParts.Contains(part) &&
          (part == "phrase" ? s.Phrase is { } phrase && EchoPhrases.Contains(phrase) && s.MomentMs is >= 0 and <= 10000 : s.Phrase is null && s.MomentMs is null) &&
          s.Disposition == "candidate" && s.PostWav is null && s.Situation is null && s.Speaker is null &&
          ValidAudio(s.ReferenceWav, s.ReferenceSha256, MaximumEchoWav) && s.ReferenceWav!.Length == s.Wav.Length
        : s.EchoWay is null && s.EchoPart is null && s.Phrase is null && s.MomentMs is null && s.ReferenceWav is null && s.ReferenceSha256 is null;

    private static bool ValidAudio(byte[]? data, string? hash, int maximum)
    {
        if (data is not { Length: >= 46 } || data.Length > maximum || data.Length % 2 != 0 ||
            !string.Equals(hash, Convert.ToHexString(SHA256.HashData(data)), StringComparison.OrdinalIgnoreCase)) return false;
        var b = data.AsSpan();
        return b[..4].SequenceEqual("RIFF"u8) && BinaryPrimitives.ReadInt32LittleEndian(b[4..]) == b.Length - 8 &&
            b[8..16].SequenceEqual("WAVEfmt "u8) && BinaryPrimitives.ReadInt32LittleEndian(b[16..]) == 16 &&
            BinaryPrimitives.ReadInt16LittleEndian(b[20..]) == 1 && BinaryPrimitives.ReadInt16LittleEndian(b[22..]) == 1 &&
            BinaryPrimitives.ReadInt32LittleEndian(b[24..]) == 16000 && BinaryPrimitives.ReadInt32LittleEndian(b[28..]) == 32000 &&
            BinaryPrimitives.ReadInt16LittleEndian(b[32..]) == 2 && BinaryPrimitives.ReadInt16LittleEndian(b[34..]) == 16 &&
            b[36..40].SequenceEqual("data"u8) && BinaryPrimitives.ReadInt32LittleEndian(b[40..]) == b.Length - 44;
    }
}
