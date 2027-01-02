// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Aegis.Api.Controllers;
using Aegis.Api.Nodes;
using Aegis.Api.Nodes.Transport;
using Aegis.Application.Nodes;
using Aegis.Infrastructure.Nodes;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Voice.Transcription;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class RealtimeTranscriptionTests
{
    private static Task Send(WebSocket socket, object value) => ElevenLabsRealtimeTranscription.SendJson(socket, value, default);
    private static async Task<JsonElement> Read(WebSocket socket)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[100000];
        var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token);
        Assert.True(part.EndOfMessage);
        Assert.Equal(WebSocketMessageType.Text, part.MessageType);
        return JsonDocument.Parse(buffer.AsSpan(0, part.Count).ToArray()).RootElement.Clone();
    }
    private sealed class Connector : IRealtimeTranscriptionConnector
    {
        public required TestServer Upstream;
        public int Connections;
        public Uri? Uri;
        public string? Key;
        public async Task<WebSocket> ConnectAsync(Uri uri, string apiKey, CancellationToken cancellationToken)
        {
            Uri = uri; Key = apiKey; Interlocked.Increment(ref Connections);
            return await Upstream.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/"), cancellationToken);
        }
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required WebApplication App;
        public required WebApplication Provider;
        public required Connector Connector;
        public required NodeRegistry Nodes;
        public required string Credential;
        public required Guid NodeId;
        public async Task<WebSocket> Connect(Guid? id = null, bool check = false, string extra = "")
        {
            var client = App.GetTestServer().CreateWebSocketClient();
            client.ConfigureRequest = r => r.Headers.Authorization = "AegisNode " + Credential;
            var query = "transcriptionRequestId=" + (id ?? Guid.NewGuid()) + (check ? "&mode=check" : "") + extra;
            return await client.ConnectAsync(new Uri("ws://localhost/api/voice/transcriptions/realtime?" + query), default);
        }
        public async ValueTask DisposeAsync() { await App.DisposeAsync(); await Provider.DisposeAsync(); }
    }
    private static async Task<Fixture> Host(Func<WebSocket, Task> provider, bool remoteVad = false)
    {
        var upstream = WebApplication.CreateBuilder(); upstream.WebHost.UseTestServer();
        var providerApp = upstream.Build(); providerApp.UseWebSockets();
        providerApp.Run(async context => {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            try {
                await Send(socket, new { message_type = "session_started", session_id = "synthetic", config = new { sample_rate = 16000, vad_commit_strategy = remoteVad, model_id = "scribe_v2_realtime" } });
                await provider(socket);
            } catch (Exception error) when (error is WebSocketException or OperationCanceledException) { }
        });
        await providerApp.StartAsync();
        var connector = new Connector { Upstream = providerApp.GetTestServer() };
        var name = Guid.NewGuid().ToString();
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(RealtimeTranscriptionController).Assembly);
        builder.Services.AddNodeApi(); builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddDbContext<AegisDbContext>(o => o.UseInMemoryDatabase(name));
        builder.Services.AddScoped<INodeRegistry, NodeRegistry>(); builder.Services.AddScoped<INodeTransportHistory, NodeTransportHistory>();
        builder.Services.AddSingleton<IRealtimeTranscriptionConnector>(connector);
        builder.Services.AddSingleton(Options.Create(new ElevenLabsSttOptions { ApiKey = "provider-secret", BaseUrl = "https://api.elevenlabs.io" }));
        builder.Services.AddSingleton(Options.Create(new SttOptions()));
        builder.Services.AddScoped<ElevenLabsRealtimeTranscription>();
        var app = builder.Build(); app.UseWebSockets(); app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter(); app.MapControllers(); await app.StartAsync();
        var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(name).Options);
        var nodes = new NodeRegistry(db, TimeProvider.System, app.Services.GetRequiredService<NodeConnectionRegistry>());
        var request = NodeIdentityTests.Request((await nodes.CreateCodeAsync(null)).Code, "android");
        var receipt = await nodes.PairAsync(request);
        var node = await nodes.FinalizeAsync(new(request.AttemptId, receipt.Credential));
        return new() { App = app, Provider = providerApp, Connector = connector, Nodes = nodes, Credential = receipt.Credential, NodeId = node.Id };
    }
    private static Task Audio(WebSocket socket, int bytes = 64000, bool silent = false)
    {
        var pcm = new byte[bytes];
        if (!silent && bytes > 0) pcm[^1] = 1; // Preserve even the quietest nonzero input.
        return socket.SendAsync(new ArraySegment<byte>(pcm), WebSocketMessageType.Binary, true, default);
    }

    [Fact]
    public async Task RemoteVadIsRejectedInsteadOfAddingASecondEndpoint()
    {
        await using var fixture = await Host(async socket => {
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        }, remoteVad: true);
        using var client = await fixture.Connect();
        var error = await Read(client);
        Assert.Equal("error", error.GetProperty("type").GetString());
        Assert.Equal("provider_configuration_mismatch", error.GetProperty("code").GetString());
    }

    [Fact]
    public async Task NativeAuthenticationIsRequiredBeforeUpgradeAndProviderConnection()
    {
        await using var fixture = await Host(_ => Task.CompletedTask);
        var response = await fixture.App.GetTestClient().GetAsync("/api/voice/transcriptions/realtime?transcriptionRequestId=" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, fixture.Connector.Connections);
        using var http = fixture.App.GetTestClient(); http.DefaultRequestHeaders.Add("Authorization", "AegisNode " + fixture.Credential);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/api/voice/transcriptions/realtime")).StatusCode);
    }

    [Fact]
    public async Task ManualLocalCommitAggregatesConfirmedSegmentsAndIgnoresDuplicateRepresentation()
    {
        var earlier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await Host(async socket => {
            var audio = await Read(socket);
            Assert.Equal("input_audio_chunk", audio.GetProperty("message_type").GetString());
            Assert.False(audio.GetProperty("commit").GetBoolean());
            Assert.Equal(64000, Convert.FromBase64String(audio.GetProperty("audio_base_64").GetString()!).Length);
            await Send(socket, new { message_type = "partial_transcript", text = "não entregar às oito" });
            await Send(socket, new { message_type = "committed_transcript", text = "Não, às oito não." });
            await Send(socket, new { message_type = "committed_transcript_with_timestamps", text = "Não, às oito não." });
            earlier.SetResult();
            var commit = await Read(socket);
            Assert.True(commit.GetProperty("commit").GetBoolean());
            Assert.Equal("", commit.GetProperty("audio_base_64").GetString());
            await Send(socket, new { message_type = "committed_transcript", text = "Às nove e quinze para Júlia." });
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        var id = Guid.NewGuid(); using var client = await fixture.Connect(id);
        var ready = await Read(client);
        Assert.Equal(id, ready.GetProperty("transcriptionRequestId").GetGuid());
        Assert.Equal(0, ready.GetProperty("minAudioMilliseconds").GetInt32());
        Assert.Equal("scribe_v2_realtime", ready.GetProperty("model").GetString());
        await Audio(client); await earlier.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // A confirmed provider segment is not a local turn boundary.
        var finalTask = Read(client);
        await Task.Delay(30); Assert.False(finalTask.IsCompleted);
        await Send(client, new { type = "commit" });
        var final = await finalTask;
        Assert.Equal("final", final.GetProperty("type").GetString());
        Assert.Equal(id, final.GetProperty("transcriptionRequestId").GetGuid());
        Assert.Equal("Não, às oito não. Às nove e quinze para Júlia.", final.GetProperty("text").GetString());
        Assert.DoesNotContain("provider-secret", final.ToString());
        Assert.Equal("provider-secret", fixture.Connector.Key);
        Assert.Contains("commit_strategy=manual", fixture.Connector.Uri!.Query);
        Assert.Contains("no_verbatim=true", fixture.Connector.Uri.Query);
        Assert.Contains("language_code=pt", fixture.Connector.Uri.Query);
        Assert.DoesNotContain("provider-secret", fixture.Connector.Uri.ToString());
    }

    [Theory]
    [InlineData(0, "invalid_audio")]
    [InlineData(64001, "frame_limit_exceeded")]
    public async Task InvalidOrOversizedAudioFallsBackWithoutPaddingOrProviderCommit(int bytes, string code)
    {
        var commits = 0;
        await using var fixture = await Host(async socket => {
            while (true) {
                var message = await Read(socket);
                if (message.TryGetProperty("commit", out var commit) && commit.GetBoolean()) Interlocked.Increment(ref commits);
            }
        });
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, bytes);
        var error = await Read(client);
        Assert.Equal("error", error.GetProperty("type").GetString());
        Assert.Equal(code, error.GetProperty("code").GetString());
        Assert.Equal(0, commits);
    }

    // Reads what the relay sends upstream until it closes; records the commit flag of each chunk.
    private static async Task Drain(WebSocket socket, List<bool> commits)
    {
        var buffer = new byte[100000];
        while (true)
        {
            var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), default);
            if (part.MessageType == WebSocketMessageType.Close) return;
            commits.Add(JsonDocument.Parse(buffer.AsMemory(0, part.Count)).RootElement.GetProperty("commit").GetBoolean());
        }
    }
    private static async Task Commit(WebSocket client) => await Send(client, new { type = "commit" });
    private static async Task<JsonElement> Text(WebSocket client, int commit, string text, string? skipped = null)
    {
        var answer = await Read(client);
        Assert.Equal("text", answer.GetProperty("type").GetString());
        Assert.Equal(commit, answer.GetProperty("commit").GetInt32());
        Assert.Equal(text, answer.GetProperty("text").GetString());
        Assert.Equal(skipped, answer.TryGetProperty("skipped", out var why) ? why.GetString() : null);
        return answer;
    }
    private static async Task CloseNormally(WebSocket client)
    {
        await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", default);
        var buffer = new byte[256];
        var end = await client.ReceiveAsync(buffer, default);
        Assert.Equal(WebSocketMessageType.Close, end.MessageType);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, client.CloseStatus);
    }

    [Fact]
    public async Task CheckSessionIsLiteralAnswersEachCommitOnceNeverForwardsPartialsAndEndsWhenTheClientCloses()
    {
        var seen = new List<bool>();
        await using var fixture = await Host(async socket => {
            await Read(socket);
            await Send(socket, new { message_type = "partial_transcript", text = "invented by noise" });
            Assert.True((await Read(socket)).GetProperty("commit").GetBoolean());
            await Send(socket, new { message_type = "committed_transcript", text = "Para." });
            await Read(socket); await Read(socket);
            await Send(socket, new { message_type = "committed_transcript", text = "" });
            await Drain(socket, seen);
        });
        var id = Guid.NewGuid(); using var client = await fixture.Connect(id, check: true);
        Assert.Equal("ready", (await Read(client)).GetProperty("type").GetString());
        Assert.Contains("no_verbatim=false", fixture.Connector.Uri!.Query);
        await Audio(client, 16000); await Commit(client);
        await Text(client, 1, "Para.");
        await Audio(client, 16000); await Commit(client);
        await Text(client, 2, "");
        await CloseNormally(client);
        Assert.Empty(seen);
    }

    [Fact]
    public async Task CommandSessionKeepsTheVerbatimSettingAndOnlyCheckAsksForLiteralMode()
    {
        await using var fixture = await Host(async socket => { await Drain(socket, []); });
        using var command = await fixture.Connect(); await Read(command);
        Assert.Contains("no_verbatim=true", fixture.Connector.Uri!.Query);
    }

    [Theory]
    [InlineData("&partials=true")]
    [InlineData("&mode=command")]
    public async Task OnlyTheDocumentedCheckModeIsAccepted(string extra)
    {
        await using var fixture = await Host(async socket => { await Drain(socket, []); });
        await Assert.ThrowsAnyAsync<Exception>(() => fixture.Connect(extra: extra));
        Assert.Equal(0, fixture.Connector.Connections);
    }

    [Theory]
    [InlineData(9000, false, "too_little_audio")]
    [InlineData(32000, true, "silence")]
    public async Task CommitWithTooLittleNewAudioOrOnlySilenceIsAnsweredLocallyWithoutTheProvider(int bytes, bool silent, string why)
    {
        var seen = new List<bool>();
        await using var fixture = await Host(async socket => { await Drain(socket, seen); });
        using var client = await fixture.Connect(check: true); await Read(client);
        await Audio(client, bytes, silent); await Commit(client);
        await Text(client, 1, "", why);
        await CloseNormally(client);
        Assert.Empty(seen.Where(commit => commit));
    }

    [Fact]
    public async Task NewAudioIsCountedFromTheLastProviderCommit()
    {
        var seen = new List<bool>();
        await using var fixture = await Host(async socket => {
            await Read(socket); await Read(socket);
            await Send(socket, new { message_type = "committed_transcript", text = "Sim." });
            await Drain(socket, seen);
        });
        using var client = await fixture.Connect(check: true); await Read(client);
        await Audio(client, 16000); await Commit(client); await Text(client, 1, "Sim.");
        await Audio(client, 9000); await Commit(client); await Text(client, 2, "", "too_little_audio");
        await Audio(client, 1000); await Commit(client);
        await CloseNormally(client);
        // The fake provider reads on its own thread: wait for it instead of racing it.
        for (var wait = 0; wait < 100 && !seen.ToArray().Contains(true); wait++) await Task.Delay(20);
        Assert.Single(seen.ToArray().Where(commit => commit));
    }

    // Long speech: a provider that answers each commit in order with the next text of the script.
    private static Func<WebSocket, Task> Scripted(List<bool> commits, params string[] texts) => async socket => {
        var next = 0;
        while (true)
        {
            var message = await Read(socket);
            if (!message.GetProperty("commit").GetBoolean()) continue;
            commits.Add(true);
            await Send(socket, new { message_type = "committed_transcript", text = texts[next++] });
        }
    };

    [Fact]
    public async Task CheckpointsLetACommandPastTwentyThreeSecondsAndTheTextsAreJoinedInOrder()
    {
        var commits = new List<bool>();
        await using var fixture = await Host(Scripted(commits, "primeira parte", "segunda parte", "terceira parte"));
        using var client = await fixture.Connect();
        Assert.True((await Read(client)).GetProperty("longSpeech").GetBoolean());
        for (var i = 0; i < 6; i++) await Audio(client, 64000);
        await Send(client, new { type = "checkpoint" });
        var first = await Read(client);
        Assert.Equal("checkpoint", first.GetProperty("type").GetString());
        Assert.Equal("primeira parte", first.GetProperty("text").GetString());
        // 12 s + 28 s + 28 s is far past the 23 s of one plain command, and still one turn.
        for (var i = 0; i < 14; i++) await Audio(client, 64000);
        await Send(client, new { type = "checkpoint" });
        Assert.Equal("primeira parte segunda parte", (await Read(client)).GetProperty("text").GetString());
        for (var i = 0; i < 14; i++) await Audio(client, 64000);
        await Commit(client);
        var final = await Read(client);
        Assert.Equal("final", final.GetProperty("type").GetString());
        Assert.Equal("primeira parte segunda parte terceira parte", final.GetProperty("text").GetString());
        Assert.Equal(3, commits.Count);
    }

    [Fact]
    public async Task TheFinalCommitBeforeTheCheckpointAnswerStillWaitsForBothAnswersInOrder()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await Host(async socket => {
            await Read(socket); await Read(socket); // audio, checkpoint commit: no answer yet
            await Read(socket); await Read(socket); // audio, final commit
            gate.SetResult();
            await Send(socket, new { message_type = "committed_transcript", text = "começo" });
            await Send(socket, new { message_type = "committed_transcript", text = "fim" });
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, 64000); await Send(client, new { type = "checkpoint" });
        await Audio(client, 64000); await Commit(client);
        await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("checkpoint", (await Read(client)).GetProperty("type").GetString());
        var final = await Read(client);
        Assert.Equal("final", final.GetProperty("type").GetString());
        Assert.Equal("começo fim", final.GetProperty("text").GetString());
    }

    [Fact]
    public async Task ALastSegmentTooShortForTheProviderEndsWithTheCheckpointText()
    {
        var commits = new List<bool>();
        await using var fixture = await Host(Scripted(commits, "só isto"));
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, 64000); await Send(client, new { type = "checkpoint" }); await Read(client);
        await Audio(client, 1000); await Commit(client);
        var final = await Read(client);
        Assert.Equal("só isto", final.GetProperty("text").GetString());
        Assert.Single(commits);
    }

    [Fact]
    public async Task ALookCountsTheWordsHeardSoFarCommittedOrNotWithoutCommittingOrForwardingAnyText()
    {
        var firstPartial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPartial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var providerMessages = new List<bool>();
        await using var fixture = await Host(async socket => {
            providerMessages.Add((await Read(socket)).GetProperty("commit").GetBoolean());
            await Send(socket, new { message_type = "partial_transcript", text = "um dois três" });
            firstPartial.SetResult();
            // The checkpoint's commit is the only one: the looks never reach the provider.
            providerMessages.Add((await Read(socket)).GetProperty("commit").GetBoolean());
            await Send(socket, new { message_type = "committed_transcript", text = "Um, dois, três, quatro." });
            await Send(socket, new { message_type = "partial_transcript", text = "cinco seis" });
            secondPartial.SetResult();
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using var client = await fixture.Connect();
        var ready = await Read(client);
        Assert.True(ready.GetProperty("looks").GetBoolean());
        await Audio(client, 64000); await firstPartial.Task.WaitAsync(TimeSpan.FromSeconds(5)); await Task.Delay(300);
        await Send(client, new { type = "look" });
        var first = await Read(client);
        Assert.Equal("look", first.GetProperty("type").GetString()); Assert.Equal(3, first.GetProperty("words").GetInt32());
        Assert.Equal(1, first.GetProperty("look").GetInt32());
        Assert.False(first.TryGetProperty("text", out _));
        await Send(client, new { type = "checkpoint" });
        Assert.Equal("checkpoint", (await Read(client)).GetProperty("type").GetString());
        await secondPartial.Task.WaitAsync(TimeSpan.FromSeconds(5)); await Task.Delay(300);
        await Send(client, new { type = "look" });
        var second = await Read(client);
        // Four committed words and two still being spoken.
        Assert.Equal(6, second.GetProperty("words").GetInt32());
        Assert.False(second.TryGetProperty("text", out _));
        Assert.Equal([false, true], providerMessages);
    }

    [Fact]
    public async Task ALookSaysUnknownUntilThePartialArrivesAndAgainWhenPartialsStop()
    {
        var steps = System.Threading.Channels.Channel.CreateUnbounded<object>();
        await using var fixture = await Host(async socket => {
            await Read(socket);
            await foreach (var message in steps.Reader.ReadAllAsync()) await Send(socket, message);
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, 64000);
        async Task<int?> Look()
        {
            await Send(client, new { type = "look" });
            var words = (await Read(client)).GetProperty("words");
            return words.ValueKind == JsonValueKind.Null ? null : words.GetInt32();
        }
        Assert.Null(await Look());
        await steps.Writer.WriteAsync(new { message_type = "partial_transcript", text = "um dois três" }); await Task.Delay(300);
        Assert.Equal(3, await Look());
        // Nothing came since: the old count proves nothing.
        Assert.Null(await Look());
        // The same text again is fresh data: no new word.
        await steps.Writer.WriteAsync(new { message_type = "partial_transcript", text = "um dois três" }); await Task.Delay(300);
        Assert.Equal(3, await Look());
        steps.Writer.Complete();
    }

    [Fact]
    public async Task ACommitAfterThePreviousLookCountsAsData()
    {
        var commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await Host(async socket => {
            await Read(socket);
            await commit.Task; await Send(socket, new { message_type = "committed_transcript", text = "Um, dois." });
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, 64000);
        await Send(client, new { type = "look" });
        Assert.Equal(JsonValueKind.Null, (await Read(client)).GetProperty("words").ValueKind);
        commit.SetResult(); await Task.Delay(300);
        await Send(client, new { type = "look" });
        Assert.Equal(2, (await Read(client)).GetProperty("words").GetInt32());
    }

    [Fact]
    public async Task AnOldPartialIsNotProofThatHeStoppedSpeaking()
    {
        await using var fixture = await Host(async socket => {
            await Read(socket);
            await Send(socket, new { message_type = "partial_transcript", text = "um dois três" });
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, 64000); await Task.Delay(3400);
        await Send(client, new { type = "look" });
        Assert.Equal(JsonValueKind.Null, (await Read(client)).GetProperty("words").ValueKind);
    }

    [Fact]
    public async Task LooksAreRefusedInACheckSessionAndLimited()
    {
        await using var fixture = await Host(async socket => { var close = new byte[128]; await socket.ReceiveAsync(close, default); });
        using var check = await fixture.Connect(check: true);
        Assert.False((await Read(check)).TryGetProperty("looks", out var checkLooks) && checkLooks.GetBoolean());
        await Send(check, new { type = "look" });
        Assert.Equal("invalid_commit", (await Read(check)).GetProperty("code").GetString());
        using var client = await fixture.Connect(); await Read(client);
        for (var i = 1; i <= ElevenLabsRealtimeTranscription.MaximumLooks; i++)
        {
            await Send(client, new { type = "look" });
            Assert.Equal(i, (await Read(client)).GetProperty("look").GetInt32());
        }
        await Send(client, new { type = "look" });
        Assert.Equal("look_limit", (await Read(client)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task ACheckpointWithTooLittleAudioIsAnsweredLocallyAndCheckSessionsRefuseIt()
    {
        var commits = new List<bool>();
        await using var fixture = await Host(Scripted(commits, "x"));
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, 1000); await Send(client, new { type = "checkpoint" });
        var skipped = await Read(client);
        Assert.True(skipped.GetProperty("skipped").GetBoolean());
        Assert.Equal("", skipped.GetProperty("text").GetString());
        Assert.Empty(commits);
        using var check = await fixture.Connect(check: true); await Read(check);
        await Send(check, new { type = "checkpoint" });
        Assert.Equal("invalid_commit", (await Read(check)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task APlainCommandKeepsItsTwentyThreeSecondsAndALongSessionHasItsOwnCeiling()
    {
        await using var fixture = await Host(Scripted([], "a", "b", "c", "d", "e", "f", "g"));
        using var plain = await fixture.Connect(); await Read(plain);
        for (var i = 0; i < 12; i++) await Audio(plain, 64000);
        Assert.Equal("audio_limit_exceeded", (await Read(plain)).GetProperty("code").GetString());
        using var long_ = await fixture.Connect(); await Read(long_);
        for (var segment = 0; segment < 4; segment++)
        {
            for (var i = 0; i < (segment == 0 ? 10 : 15); i++) await Audio(long_, 64000);
            await Send(long_, new { type = "checkpoint" });
            Assert.Equal("checkpoint", (await Read(long_)).GetProperty("type").GetString());
        }
        // 110 s are in; 16 s more pass the 125 s of one turn.
        for (var i = 0; i < 8; i++) await Audio(long_, 64000);
        Assert.Equal("audio_limit_exceeded", (await Read(long_)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task ProviderThrottlingIsMappedToItsOwnSanitizedCode()
    {
        await using var fixture = await Host(async socket => {
            await Read(socket); await Read(socket);
            await Send(socket, new { message_type = "commit_throttled", error = "sensitive provider-secret" });
            await Drain(socket, []);
        });
        using var client = await fixture.Connect(check: true); await Read(client);
        await Audio(client, 16000); await Commit(client);
        var error = await Read(client);
        Assert.Equal("commit_throttled", error.GetProperty("code").GetString());
        Assert.DoesNotContain("sensitive", error.ToString());
    }

    [Fact]
    public async Task CommitBeforeTheAnswerOfTheLastOneIsRejected()
    {
        await using var fixture = await Host(async socket => { await Drain(socket, []); });
        using var client = await fixture.Connect(check: true); await Read(client);
        await Audio(client, 16000); await Commit(client); await Commit(client);
        Assert.Equal("commit_overlap", (await Read(client)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task CheckSessionHasLimitsOnCommitsAndAudio()
    {
        await using var fixture = await Host(async socket => { await Drain(socket, []); });
        using var client = await fixture.Connect(check: true); await Read(client);
        for (var i = 1; i <= ElevenLabsRealtimeTranscription.MaximumCheckCommits; i++) { await Audio(client, 100); await Commit(client); await Text(client, i, "", "too_little_audio"); }
        await Commit(client);
        Assert.Equal("commit_limit_exceeded", (await Read(client)).GetProperty("code").GetString());
        using var loud = await fixture.Connect(check: true); await Read(loud);
        for (var i = 0; i < 4; i++) await Audio(loud, 64000);
        await Audio(loud, 2);
        Assert.Equal("audio_limit_exceeded", (await Read(loud)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task RevokedIdentityReceivesNoCheckText()
    {
        await using var fixture = await Host(async socket => { await Drain(socket, []); });
        using var client = await fixture.Connect(check: true); await Read(client); await Audio(client, 16000);
        await fixture.Nodes.RevokeAsync(fixture.NodeId, fixture.NodeId);
        await Commit(client);
        Assert.Equal("node_identity_changed", (await Read(client)).GetProperty("code").GetString());
    }

    private sealed class Clock : TimeProvider
    {
        public long Ticks;
        public override long GetTimestamp() => Ticks;
        public override long TimestampFrequency => 1000;
    }

    [Fact]
    public void CheckHasItsOwnSlotAndARateThatAllowsTheSpacingOfTheSpec()
    {
        var clock = new Clock(); var capacity = new RealtimeTranscriptionCapacity(clock); var node = Guid.NewGuid();
        using var command = capacity.TryAcquire(node);
        for (var i = 0; i < RealtimeTranscriptionCapacity.CheckStartsPerMinute; i++)
        {
            // One start every 0.6 s is faster than the spec's smallest spacing and still fits.
            using var check = capacity.TryAcquire(node, check: true);
            Assert.NotNull(check); clock.Ticks += 600;
        }
        Assert.Null(capacity.TryAcquire(node, check: true));
        clock.Ticks += 60000;
        Assert.NotNull(capacity.TryAcquire(node, check: true));
        Assert.NotNull(command); Assert.Null(capacity.TryAcquire(node));
    }

    [Fact]
    public async Task ShortCommandCommitsTheActualAudioWithoutPaddingOrWait()
    {
        var size = 0;
        await using var fixture = await Host(async socket => {
            var audio = await Read(socket);
            size = Convert.FromBase64String(audio.GetProperty("audio_base_64").GetString()!).Length;
            Assert.False(audio.GetProperty("commit").GetBoolean());
            var commit = await Read(socket);
            Assert.True(commit.GetProperty("commit").GetBoolean());
            Assert.Equal("", commit.GetProperty("audio_base_64").GetString());
            await Send(socket, new { message_type = "committed_transcript", text = "Sim." });
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, 16000); await Send(client, new { type = "commit" });
        Assert.Equal("Sim.", (await Read(client)).GetProperty("text").GetString());
        Assert.Equal(16000, size);
    }

    [Fact]
    public async Task DigitalSilenceProducesEmptyFinalOnlyAfterLocalCommitEvenIfProviderGuessesWords()
    {
        var guessed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var providerFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var committed = 0;
        await using var fixture = await Host(async socket => {
            var audio = await Read(socket);
            Assert.False(audio.GetProperty("commit").GetBoolean());
            Assert.All(Convert.FromBase64String(audio.GetProperty("audio_base_64").GetString()!), b => Assert.Equal((byte)0, b));
            await Send(socket, new { message_type = "committed_transcript", text = "context:" });
            guessed.TrySetResult();
            try
            {
                var next = new byte[1024];
                var message = await socket.ReceiveAsync(new ArraySegment<byte>(next), default);
                if (message.MessageType != WebSocketMessageType.Close) Interlocked.Increment(ref committed);
            }
            finally { providerFinished.TrySetResult(); }
        });
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, 16000, silent: true);
        await guessed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var finalTask = Read(client);
        await Task.Delay(30); Assert.False(finalTask.IsCompleted);
        await Send(client, new { type = "commit" });
        var result = await finalTask;
        Assert.Equal("final", result.GetProperty("type").GetString());
        Assert.Equal("", result.GetProperty("text").GetString());
        await providerFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, committed);
    }

    [Theory]
    [InlineData("context:")]
    [InlineData("")]
    public async Task NonzeroAudioUsesTheActualProviderFinalEvenAfterLeadingDigitalSilence(string transcript)
    {
        await using var fixture = await Host(async socket => {
            var silence = await Read(socket);
            Assert.All(Convert.FromBase64String(silence.GetProperty("audio_base_64").GetString()!), b => Assert.Equal((byte)0, b));
            var quiet = await Read(socket);
            Assert.Equal((byte)1, Convert.FromBase64String(quiet.GetProperty("audio_base_64").GetString()!)[^1]);
            Assert.True((await Read(socket)).GetProperty("commit").GetBoolean());
            await Send(socket, new { message_type = "committed_transcript", text = transcript });
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client, 16000, silent: true);
        await Audio(client, 16000);
        await Send(client, new { type = "commit" });
        Assert.Equal(transcript, (await Read(client)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task MissingOrNullProviderTextRemainsTechnicalFailureForNonzeroAudio()
    {
        await using var fixture = await Host(async socket => {
            await Read(socket);
            Assert.True((await Read(socket)).GetProperty("commit").GetBoolean());
            await Send(socket, new { message_type = "committed_transcript", text = (string?)null });
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using var client = await fixture.Connect(); await Read(client);
        await Audio(client);
        await Send(client, new { type = "commit" });
        var failure = await Read(client);
        Assert.Equal("error", failure.GetProperty("type").GetString());
        Assert.Equal("provider_transcription_failed", failure.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ClientCancellationReleasesPaidSessionAndAllowsNewAttempt()
    {
        await using var fixture = await Host(async socket => {
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using (var first = await fixture.Connect()) {
            await Read(first);
            await first.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "cancelled", default);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var closed = await first.ReceiveAsync(new ArraySegment<byte>(new byte[256]), deadline.Token);
            Assert.Equal(WebSocketMessageType.Close, closed.MessageType);
            // Observing the close is enough: no retry/backoff or artificial settling delay.
        }
        using var second = await fixture.Connect();
        Assert.Equal("ready", (await Read(second)).GetProperty("type").GetString());
        Assert.Equal(2, fixture.Connector.Connections);
        await second.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "cancelled", default);
    }

    [Fact]
    public async Task ProviderFailureIsSanitizedAndCannotProduceFinal()
    {
        await using var fixture = await Host(async socket => {
            await Read(socket);
            await Send(socket, new { message_type = "quota_exceeded", error = "sensitive provider-secret transcript" });
            var close = new byte[128]; await socket.ReceiveAsync(close, default);
        });
        using var client = await fixture.Connect(); await Read(client); await Audio(client);
        var error = await Read(client);
        Assert.Equal("error", error.GetProperty("type").GetString());
        Assert.Equal("provider_transcription_failed", error.GetProperty("code").GetString());
        Assert.DoesNotContain("sensitive", error.ToString());
    }

    [Fact]
    public async Task RevokedIdentityCannotCommitOrReceiveTranscript()
    {
        await using var fixture = await Host(async socket => {
            await Read(socket); var next = new byte[1024]; await socket.ReceiveAsync(next, default);
        });
        using var client = await fixture.Connect(); await Read(client); await Audio(client);
        await fixture.Nodes.RevokeAsync(fixture.NodeId, fixture.NodeId);
        await Send(client, new { type = "commit" });
        Assert.Equal("node_identity_changed", (await Read(client)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task MeasureLiveProviderFromWavWhenConfigured()
    {
        // Manual measurement, not CI: needs a live key and a 16 kHz mono PCM WAV (up to 23 s), both from the environment.
        var wavPath = Environment.GetEnvironmentVariable("AEGIS_STT_MEASURE_WAV");
        var key = Environment.GetEnvironmentVariable("AEGIS_STT_MEASURE_KEY");
        if (string.IsNullOrWhiteSpace(wavPath) || string.IsNullOrWhiteSpace(key)) return;
        var wav = await File.ReadAllBytesAsync(wavPath);
        var pcm = wav.AsMemory(wav.AsSpan().IndexOf("data"u8) + 8).ToArray();
        var relay = new ElevenLabsRealtimeTranscription(new RealtimeTranscriptionConnector(),
            Options.Create(new ElevenLabsSttOptions { ApiKey = key }), Options.Create(new SttOptions()));
        var done = new TaskCompletionSource<RealtimeTranscriptionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseTestServer();
        await using var app = builder.Build(); app.UseWebSockets();
        app.Run(async context => {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            try { done.SetResult(await relay.RunAsync(socket, Guid.NewGuid(), _ => Task.CompletedTask, default, check: true)); }
            catch (Exception error) { done.SetException(error); }
        });
        await app.StartAsync();
        using var client = await app.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/"), default);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var buffer = new byte[100000];
        // The first message says that the session is ready; without reading it, every answer would be counted one commit late.
        await client.ReceiveAsync(new ArraySegment<byte>(buffer), new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);
        var times = new List<string> { $"ready_ms={clock.ElapsedMilliseconds}" };
        var sent = 0;
        // Real-time pacing like the native client: 100 ms of PCM16 at 16 kHz per frame, a commit at 500, 900, 1400 and 2000 ms of sound.
        foreach (var target in new[] { 500, 900, 1400, 2000 })
        {
            for (; sent < Math.Min(pcm.Length, target * 32); sent += 3200)
            {
                await client.SendAsync(pcm.AsMemory(sent, Math.Min(3200, pcm.Length - sent)).ToArray(), WebSocketMessageType.Binary, true, default);
                await Task.Delay(100);
            }
            var commitAt = clock.ElapsedMilliseconds;
            await client.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = "commit" }), WebSocketMessageType.Text, true, default);
            var part = await client.ReceiveAsync(new ArraySegment<byte>(buffer), new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);
            var root = JsonDocument.Parse(buffer.AsMemory(0, part.Count)).RootElement;
            // Times and the word flag only: transcript text is never printed, stored or logged.
            times.Add($"commit_at_audio_ms={target} answer_after_commit_ms={clock.ElapsedMilliseconds - commitAt} type={root.GetProperty("type").GetString()} has_text={(root.TryGetProperty("text", out var t) && t.GetString()!.Length > 0)}");
            if (root.GetProperty("type").GetString() == "error" || sent >= pcm.Length) break;
        }
        await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", default);
        var server = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Console.WriteLine("stt_measure " + string.Join(" | ", times) + $" server_commits={server.Commits} server_audio_bytes={server.AudioBytes}");
    }

    [Fact]
    public void CapacityIsBoundedAndOldCleanupCannotReleaseAnotherIdentity()
    {
        var capacity = new RealtimeTranscriptionCapacity(); var node = Guid.NewGuid();
        var one = capacity.TryAcquire(node)!; Assert.Null(capacity.TryAcquire(node));
        using var two = capacity.TryAcquire(Guid.NewGuid()); using var three = capacity.TryAcquire(Guid.NewGuid()); using var four = capacity.TryAcquire(Guid.NewGuid());
        Assert.Null(capacity.TryAcquire(Guid.NewGuid())); one.Dispose();
        using var again = capacity.TryAcquire(node); one.Dispose(); Assert.Null(capacity.TryAcquire(node));
    }
}
