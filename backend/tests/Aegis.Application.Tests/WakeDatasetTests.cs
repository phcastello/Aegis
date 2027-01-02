// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Security.Cryptography;
using System.Net;
using System.Net.Http.Json;
using Aegis.Api.Nodes;
using Aegis.Application.Nodes;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class WakeDatasetTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
    private readonly Guid node = Guid.NewGuid(), id = Guid.NewGuid();

    private WakeDatasetStore Store(long quota = 2000000) => new(new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["WakeDataset:Directory"] = directory, ["WakeDataset:MaximumBytes"] = quota.ToString() }).Build());

    private static WakeSample Sample(short reading = 42)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("RIFF"u8); writer.Write(38); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000);
        writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(2); writer.Write(reading);
        var wav = buffer.ToArray();
        return new(1, DateTimeOffset.UtcNow, Guid.NewGuid(), "wake_word", "unstable", 20, "model", null,
            null, 0.7, null, Convert.ToHexString(SHA256.HashData(wav)), wav, "election_lost", null, null, "unknown");
    }

    private sealed class FixedClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }

    [Fact]
    public async Task CallsRecordedWithMusicAreKeptWithTheirLabelsAndNothingElseIsAcceptedWithThem()
    {
        var store = Store();
        var music = Sample() with { Origin = "music_aec", Block = 2, Distance = 3, MusicKind = "singing", Level = -38.5, WithCall = true };
        await store.SaveAsync(node, id, music, default);
        Assert.Single((await store.ReviewAsync(null, null, 0, default)).Samples, row => row.Origin == "music_aec");

        foreach (var wrong in new[] {
            music with { Block = 4 }, music with { Distance = 0 }, music with { MusicKind = "song-title" },
            music with { Level = double.NaN }, music with { WithCall = null }, Sample() with { Block = 1 } })
            await Assert.ThrowsAsync<NodeException>(() => store.SaveAsync(node, Guid.NewGuid(), wrong, default));
    }

    private static WakeSample Echo(int samples, string part = "phrase")
    {
        var audio = Long(samples, Sample());
        var reference = Long(samples, Sample() with { });
        return audio with
        {
            Origin = "echo_test", Disposition = "candidate", CommandDisposition = null, EchoWay = "speaker_own", EchoPart = part,
            Phrase = part == "phrase" ? "nao_e_terca" : null, MomentMs = part == "phrase" ? 500 : null,
            ReferenceWav = reference.Wav, ReferenceSha256 = reference.Sha256
        };
    }

    [Fact]
    public async Task EchoTestStretchesAreKeptWithTheirReferenceAndOnlyThoseLabelsAreAccepted()
    {
        var store = Store(20_000_000);
        // A whole 60 s stretch and its reference: far more than any other sample, and the same length.
        await store.SaveAsync(node, id, Echo(16000 * 60, "alone"), default);
        await store.SaveAsync(node, Guid.NewGuid(), Echo(16000 * 3), default);
        Assert.Equal(2, (await store.ReviewAsync(null, null, 0, default)).Samples.Count(row => row.Origin == "echo_test"));

        var good = Echo(48000);
        foreach (var wrong in new[] {
            good with { EchoWay = "loudspeaker" }, good with { EchoPart = "music" }, good with { Phrase = "a song title" }, good with { Phrase = null },
            good with { MomentMs = -1 }, good with { MomentMs = 20000 }, Echo(48000, "alone") with { Phrase = "para" }, Echo(48000, "tv") with { MomentMs = 1 },
            good with { ReferenceWav = null, ReferenceSha256 = null }, good with { ReferenceWav = Long(16000, Sample()).Wav, ReferenceSha256 = Long(16000, Sample()).Sha256 },
            good with { ReferenceSha256 = new string('0', 64) }, good with { PostWav = good.Wav, PostSha256 = good.Sha256 }, good with { Situation = "near" },
            Echo(16000 * 65, "alone"), Sample() with { EchoWay = "headphones" }, Sample() with { ReferenceWav = good.ReferenceWav, ReferenceSha256 = good.ReferenceSha256 },
            good with { Disposition = "activated" } })
            await Assert.ThrowsAsync<NodeException>(() => store.SaveAsync(node, Guid.NewGuid(), wrong, default));
    }

    [Fact]
    public void AnEchoRecordingFitsTheRequestLimitAndNothingElseNeedsMoreThanOneMebibyte()
    {
        // 64 s of audio and 64 s of reference, in base64 inside the JSON, must pass the limit of the upload controller.
        var bytes = 2 * WakeDatasetStore.MaximumEchoWav * 4 / 3 + 1024;
        Assert.True(bytes < WakeDatasetStore.MaximumRequestBytes);
        Assert.True(WakeDatasetStore.MaximumRequestBytes <= 8 * 1024 * 1024);
    }

    private static WakeSample Long(int samples, WakeSample template)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer))
        {
            writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000);
            writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(samples * 2); writer.Write(new byte[samples * 2]);
        }
        var wav = buffer.ToArray();
        return template with { Wav = wav, Sha256 = Convert.ToHexString(SHA256.HashData(wav)) };
    }

    [Fact]
    public async Task GuidedCallsArriveLabelledAsTheirOwnOriginAndOldSamplesStillWork()
    {
        var store = Store();
        var guided = Sample() with { Origin = "guided_call", Disposition = "candidate", CommandDisposition = null, Situation = "shower", Speaker = "woman", WithCall = true };
        guided = Long(64000, guided); // the whole 4 s window, twice what any other origin may send.
        await store.SaveAsync(node, id, guided, default);
        var other = Guid.NewGuid();
        await store.SaveAsync(node, other, Long(44000, guided) with { Situation = "far", Speaker = "me", WithCall = false }, default);
        await store.SaveAsync(node, Guid.NewGuid(), Sample(), default); // an old wake sample is untouched
        var rows = (await store.ReviewAsync(null, null, 0, default)).Samples.Where(row => row.Origin == "guided_call").ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(("shower", "woman", "correct"), (rows.Single(r => r.EventId == id).Situation, rows.Single(r => r.EventId == id).Speaker, rows.Single(r => r.EventId == id).HumanLabel));
        Assert.Equal("false_positive", rows.Single(r => r.EventId == other).HumanLabel);
        Assert.Empty((await store.ReviewAsync(null, "unreviewed", 0, default)).Samples.Where(row => row.Origin == "guided_call"));

        foreach (var wrong in new[] {
            guided with { Situation = null }, guided with { Situation = "beach" }, guided with { Speaker = "child" }, guided with { Speaker = null },
            guided with { WithCall = null }, guided with { Block = 1 }, guided with { MusicKind = "calm" },
            Long(64001, guided), Long(44000, Sample()) with { Origin = "wake_word" }, Sample() with { Situation = "far" },
            Sample() with { Origin = "music_aec", Block = 1, Distance = 1, MusicKind = "calm", Level = -30, WithCall = true, Situation = "far" } })
            await Assert.ThrowsAsync<NodeException>(() => store.SaveAsync(node, Guid.NewGuid(), wrong, default));
    }

    [Fact]
    public async Task NodesInOneElectionKeepIndependentAudioAndLabelsUnderTheSameGroup()
    {
        var otherNode = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var arbiter = new VoiceActivationArbiter(new FixedClock());
        var granted = arbiter.Claim(node, new(id), default);
        var suppressed = arbiter.Claim(otherNode, new(otherId), default);
        Assert.Equal("granted", granted.Decision);
        Assert.Equal("suppressed", suppressed.Decision);
        Assert.NotNull(granted.EpisodeId);
        Assert.Equal(granted.EpisodeId, suppressed.EpisodeId);

        var winner = Sample() with { GroupId = granted.EpisodeId.Value, Disposition = "activated" };
        var loser = Sample(73) with { GroupId = suppressed.EpisodeId!.Value };
        var store = Store();
        await Task.WhenAll(store.SaveAsync(node, id, winner, default),
            store.SaveAsync(otherNode, otherId, loser, default));
        await store.LabelAsync(node, id, new("correct", "directed"), default);
        await store.LabelAsync(otherNode, otherId, new("uncertain", "not_directed"), default);

        var reopened = Store();
        await reopened.SaveAsync(node, id, winner, default);
        await reopened.SaveAsync(otherNode, otherId, loser, default);
        var rows = (await reopened.ReviewAsync(null, null, 0, default)).Samples;
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(granted.EpisodeId.Value, row.GroupId));
        var winningEntry = Assert.Single(rows, row => row.NodeId == node && row.EventId == id);
        var losingEntry = Assert.Single(rows, row => row.NodeId == otherNode && row.EventId == otherId);
        Assert.Equal(("correct", "directed"), (winningEntry.HumanLabel, winningEntry.CommandLabel));
        Assert.Equal(("uncertain", "not_directed"), (losingEntry.HumanLabel, losingEntry.CommandLabel));
        var winningAudio = await reopened.AudioAsync(node, id, false, default);
        var losingAudio = await reopened.AudioAsync(otherNode, otherId, false, default);
        Assert.Equal(winner.Wav, winningAudio);
        Assert.Equal(loser.Wav, losingAudio);
        Assert.Equal(winner.Sha256, Convert.ToHexString(SHA256.HashData(winningAudio)));
        Assert.Equal(loser.Sha256, Convert.ToHexString(SHA256.HashData(losingAudio)));
    }

    [Fact]
    public async Task OfflineReplaysAreDurableAndScopedToAuthenticatedNode()
    {
        var store = Store();
        var sample = Sample();
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => store.SaveAsync(node, id, sample, default)));
        await Store().SaveAsync(node, id, sample, default);
        Assert.Single(Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories));
        Assert.Single(Directory.EnumerateFiles(directory, "*.meta", SearchOption.AllDirectories));
        var conflict = await Assert.ThrowsAsync<NodeException>(() => store.SaveAsync(node, id, sample with { Disposition = "activated" }, default));
        Assert.Equal(409, conflict.Status);
        await store.SaveAsync(Guid.NewGuid(), id, sample, default);
        Assert.Equal(2, Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public async Task RejectsMalformedOrOversizedAudioWithoutSaving()
    {
        var sample = Sample();
        var store = Store();
        foreach (var invalid in new[] { sample with { Wav = [1, 2] }, sample with { Sha256 = "bad" },
            sample with { PostWav = sample.Wav }, sample with { Disposition = "false_positive" },
            sample with { Wav = new byte[WakeDatasetStore.MaximumWav + 2] }, sample with { CommandDisposition = "false_positive" } })
            Assert.Equal(400, (await Assert.ThrowsAsync<NodeException>(() => store.SaveAsync(node, id, invalid, default))).Status);
        Assert.False(Directory.Exists(directory));
        await store.SaveAsync(node, id, sample with { PostWav = sample.Wav, PostSha256 = sample.Sha256 }, default);
        Assert.Equal(507, (await Assert.ThrowsAsync<NodeException>(() => Store(10).SaveAsync(node, Guid.NewGuid(), sample, default))).Status);
    }

    [Fact]
    public async Task IngestAcceptsOnlyEnabledNodeAndAcknowledgesReplaysWithoutOfferingDownload()
    {
        var (app, client, registry) = await NodeApiTests.Host(directory);
        await using var host = app;
        var path = "/api/nodes/me/wake-samples/" + id;
        var sample = Sample();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(path, sample)).StatusCode);
        var paired = await NodeApiTests.Pair(registry);
        client.DefaultRequestHeaders.Add("Authorization", "AegisNode " + paired.Secret);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(path, sample)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(path, sample)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(path, sample with { Disposition = "candidate" })).StatusCode);
        await registry.SetEnabledAsync(null, paired.Node.Id, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(path, sample)).StatusCode);
    }

    [Fact]
    public async Task TheDetectorBundleIsServedOnlyToAPairedNodeAndTheDatasetIgnoresItsFolder()
    {
        var (app, client, registry) = await NodeApiTests.Host(directory);
        await using var host = app;
        const string path = "/api/nodes/wake-model";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        var paired = await NodeApiTests.Pair(registry);
        client.DefaultRequestHeaders.Add("Authorization", "AegisNode " + paired.Secret);
        var missing = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("wake_model_missing", await missing.Content.ReadAsStringAsync());

        var fake = new byte[] { 1, 2, 3, 4, 5 };
        Directory.CreateDirectory(Path.Combine(directory, "model"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "model", "aegis-open-v2.zip"), fake);
        var ok = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("application/zip", ok.Content.Headers.ContentType?.MediaType);
        Assert.Equal(fake.Length, ok.Content.Headers.ContentLength);
        Assert.Contains("no-store", ok.Headers.CacheControl?.ToString());
        Assert.Equal(fake, await ok.Content.ReadAsByteArrayAsync());

        await File.WriteAllBytesAsync(Path.Combine(directory, "model", "aegis-open-v2.zip"), new byte[WakeDatasetStore.MaximumModel + 1]);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);

        // The model folder is not a node folder: quota, listing and review never see it.
        var store = Store(quota: 1000);
        Assert.Empty((await store.ReviewAsync(null, null, 0, default)).Samples);
        Assert.Empty((await store.ReviewAsync(null, null, 0, default)).Nodes);
        await store.SaveAsync(node, id, Sample(), default);
        Assert.Single((await store.ReviewAsync(null, null, 0, default)).Samples);
    }

    [Fact]
    public async Task CentralReviewRequiresPairingAndKeepsDeletionAcrossReplaysAndRestarts()
    {
        var (app, client, registry) = await NodeApiTests.Host(directory);
        await using var host = app;
        const string review = "/api/nodes/settings/wake-dataset";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(review)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync($"{review}/{node}/{id}")).StatusCode);
        var paired = await NodeApiTests.Pair(registry);
        client.DefaultRequestHeaders.Add("Authorization", "AegisNode " + paired.Secret);
        var sample = Sample() with { CommandDisposition = "ignored" };
        var ingest = $"/api/nodes/me/wake-samples/{id}";
        var entryPath = $"{review}/{paired.Node.Id}/{id}";
        var empty = await client.GetFromJsonAsync<WakeDatasetPage>(review);
        Assert.Empty(empty!.Samples);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(ingest, sample)).StatusCode);

        var page = await client.GetFromJsonAsync<WakeDatasetPage>(review + "?filter=ignored");
        var entry = Assert.Single(page!.Samples);
        Assert.Equal(id, entry.EventId);
        Assert.Equal(entry.Bytes, Assert.Single(page.Nodes).Bytes);
        Assert.Equal(page.Bytes, entry.Bytes);
        Assert.Null(entry.HumanLabel);
        Assert.DoesNotContain("wav", await client.GetStringAsync(review), StringComparison.OrdinalIgnoreCase);
        var audio = await client.GetFromJsonAsync<Dictionary<string, byte[]>>(entryPath + "/audio/trigger");
        Assert.Equal(sample.Wav, audio!["wav"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(entryPath + "/labels",
            new WakeDatasetLabels("made_up", null))).StatusCode);

        var response = await client.PutAsJsonAsync(entryPath + "/labels", new WakeDatasetLabels("correct", "not_directed"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var restarted = Store();
        var labeled = Assert.Single((await restarted.ReviewAsync(paired.Node.Id, "correct", 0, default)).Samples);
        Assert.Equal("not_directed", labeled.CommandLabel);
        Assert.Empty((await restarted.ReviewAsync(null, "unreviewed", 0, default)).Samples);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(entryPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(entryPath + "/audio/trigger")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(entryPath)).StatusCode);
        await Store().SaveAsync(paired.Node.Id, id, sample, default);
        Assert.Empty((await Store().ReviewAsync(null, null, 0, default)).Samples);
        Assert.Empty(Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories));

        await registry.SetEnabledAsync(null, paired.Node.Id, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(review)).StatusCode);
    }

    [Fact]
    public async Task ReviewPagesOldFilesAndReportsStorageBlockedUntilThereIsRoom()
    {
        var store = Store(10);
        await Assert.ThrowsAsync<NodeException>(() => store.SaveAsync(node, id, Sample(), default));
        var blocked = await store.ReviewAsync(null, null, 0, default);
        Assert.True(blocked.QuotaBlocked);
        Assert.True(Assert.Single(blocked.Nodes).QuotaBlocked);
        Assert.Equal(0, blocked.Bytes);
        Assert.True((await Store(10).ReviewAsync(null, null, 0, default)).QuotaBlocked);
        var sender = Store();
        var template = Sample();
        await sender.SaveAsync(node, id, template, default);
        File.Delete(Path.Combine(directory, node.ToString("D"), id.ToString("D") + ".meta"));
        for (var i = 1; i <= 24; ++i)
            await sender.SaveAsync(node, Guid.NewGuid(), template with { ActivatedAt = template.ActivatedAt.AddSeconds(i) }, default);
        var reader = Store();
        var first = await reader.ReviewAsync(node, null, 0, default);
        Assert.Equal(25, first.Total);
        Assert.Equal(24, first.NextOffset);
        var last = await reader.ReviewAsync(node, null, first.NextOffset!.Value, default);
        Assert.Null(last.NextOffset);
        Assert.Equal(id, Assert.Single(last.Samples).EventId);
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
