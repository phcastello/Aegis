// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Net;
using System.Net.Http.Headers;
using System.Buffers.Binary;
using System.Text.Json;
using Aegis.Api.Controllers;
using Aegis.Application.Chat;
using Aegis.Application.Turns;
using Aegis.Application.Voice;
using Aegis.Application.Voice.Transcription;
using Aegis.Infrastructure.Voice.Transcription;
using Aegis.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class VoiceTranscriptionTests
{
    [Fact]
    public void KeytermsAreNormalizedDeduplicatedAndCappedAtTheOperationalLimit()
    {
        var configured = string.Join(';', Enumerable.Range(0, 140).Select(index => $"Termo {index}").Append("  Aegis   Voice  ").Append("aegis voice"));
        var provider = CreateKeyterms(configured, 999);

        Assert.Equal(100, provider.GetKeyterms().Count);
        Assert.Contains("Aegis Voice", CreateKeyterms("  Aegis   Voice ;aegis voice", 80).GetKeyterms());
        Assert.Single(CreateKeyterms("  Aegis   Voice ;aegis voice", 80).GetKeyterms());
    }

    [Theory]
    [InlineData("Aegis<Voice")]
    [InlineData("este termo possui exatamente seis palavras agora")]
    public void InvalidKeytermsAreIgnored(string invalid)
    {
        var provider = CreateKeyterms($"válido;{invalid}", 80);
        Assert.Equal(new[] { "válido" }, provider.GetKeyterms());
    }

    [Fact]
    public void KeytermWithFiftyCharactersIsIgnored()
    {
        var provider = CreateKeyterms(new string('a', 50), 80);
        Assert.Empty(provider.GetKeyterms());
    }

    [Fact]
    public void DefaultKeytermLimitIsEighty()
    {
        var provider = CreateKeyterms(string.Join(';', Enumerable.Range(0, 90).Select(index => $"termo{index}")), 80);
        Assert.Equal(80, provider.GetKeyterms().Count);
    }

    [Fact]
    public async Task ElevenLabsIsUsedAsPrimaryWithoutCallingFallback()
    {
        var primary = FakeProvider.Success("elevenlabs", "Scribe", "texto principal");
        var fallback = FakeProvider.Success("openai", "gpt-4o-transcribe", "texto fallback");
        var service = CreateService(primary, fallback);

        var result = await service.TranscribeAsync(ValidRequest());

        Assert.Equal("texto principal", result.Text);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(0, fallback.Calls);
    }

    [Theory]
    [InlineData(TranscriptionFailureKind.Timeout, null)]
    [InlineData(TranscriptionFailureKind.Technical, 429)]
    [InlineData(TranscriptionFailureKind.Technical, 503)]
    public async Task TechnicalPrimaryFailuresUseOpenAiFallback(TranscriptionFailureKind kind, int? statusCode)
    {
        var primary = FakeProvider.Failure("elevenlabs", kind, statusCode);
        var fallback = FakeProvider.Success("openai", "gpt-4o-transcribe", "texto fallback");
        var service = CreateService(primary, fallback);

        var result = await service.TranscribeAsync(ValidRequest());

        Assert.Equal("texto fallback", result.Text);
        Assert.Equal(1, fallback.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t ")]
    public async Task SuccessfulEmptyTranscriptIsNotATechnicalFailureAndNeverUsesFallback(string empty)
    {
        var primary = FakeProvider.Success("elevenlabs", "scribe_v2", empty);
        var fallback = FakeProvider.Success("openai", "gpt-4o-transcribe", "fallback");
        var request = ValidRequest();

        var result = await CreateService(primary, fallback).TranscribeAsync(request);

        Assert.Empty(result.Text);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task DigitalSilenceInCanonicalNativeWavNeedsNoProviderButQuietAndUnknownAudioArePreserved()
    {
        var primary = FakeProvider.Success("elevenlabs", "scribe_v2", "context:");
        var fallback = FakeProvider.Success("openai", "gpt-4o-transcribe", "fallback");
        var service = CreateService(primary, fallback);
        var wav = NativeWav(0);
        var request = new TranscriptionRequest(Guid.NewGuid(), wav, "command.wav", "audio/wav", 500);
        Assert.Empty((await service.TranscribeAsync(request)).Text);
        Assert.Equal(0, primary.Calls);
        Assert.Equal(0, fallback.Calls);

        // Even a single least-significant-bit at the end of the capture cannot
        // be dismissed as silence or as a suspect transcription word.
        var quiet = request with { Audio = NativeWav(1) };
        Assert.Equal("context:", (await service.TranscribeAsync(quiet)).Text);
        Assert.Equal(quiet.Audio, primary.LastAudio);
        var unknownWav = NativeWav(0);
        BinaryPrimitives.WriteUInt32LittleEndian(unknownWav.AsSpan(24), 44100);
        Assert.Equal("context:", (await service.TranscribeAsync(request with { Audio = unknownWav })).Text);
        Assert.Equal("context:", (await service.TranscribeAsync(ValidRequest() with { Audio = new byte[30] })).Text);
        Assert.Equal(3, primary.Calls);
        Assert.Equal(0, fallback.Calls);
    }

    private static byte[] NativeWav(short lastSample)
    {
        var bytes = new byte[44 + 8000 * 2];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), 16000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), 32000);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), (uint)(bytes.Length - 44));
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(bytes.Length - 2), lastSample);
        return bytes;
    }

    [Fact]
    public async Task CancellationNeverUsesFallback()
    {
        var primary = FakeProvider.Cancel("elevenlabs");
        var fallback = FakeProvider.Success("openai", "gpt-4o-transcribe", "fallback");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateService(primary, fallback).TranscribeAsync(ValidRequest(), cancellation.Token));
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task InvalidAudioAndProviderBadRequestNeverUseFallback()
    {
        var primary = FakeProvider.Failure("elevenlabs", TranscriptionFailureKind.InvalidInput, 400);
        var fallback = FakeProvider.Success("openai", "gpt-4o-transcribe", "fallback");
        var service = CreateService(primary, fallback);

        var providerInputError = await Assert.ThrowsAsync<TranscriptionRequestException>(() => service.TranscribeAsync(ValidRequest()));
        await Assert.ThrowsAsync<TranscriptionRequestException>(() => service.TranscribeAsync(ValidRequest(contentType: "audio/flac")));
        Assert.Equal(400, providerInputError.StatusCode);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task ClientsUseOnlyTheirDedicatedKeysAndTheOfficialEndpoints()
    {
        var elevenHandler = new RecordingHandler("{\"text\":\"onze\"}");
        var openAiHandler = new RecordingHandler("{\"text\":\"quatro\"}");
        var stt = Options.Create(new SttOptions());
        var eleven = new ElevenLabsTranscriptionClient(
            new HttpClient(elevenHandler) { BaseAddress = new Uri("https://api.elevenlabs.io/") },
            Options.Create(new ElevenLabsSttOptions { ApiKey = "eleven-key" }),
            stt,
            CreateKeyterms("Aegis", 80));
        var openAi = new OpenAiTranscriptionClient(
            new HttpClient(openAiHandler) { BaseAddress = new Uri("https://api.openai.com/") },
            Options.Create(new OpenAiSttOptions { ApiKey = "stt-openai-key" }),
            stt);

        await eleven.TranscribeAsync(ValidRequest());
        await openAi.TranscribeAsync(ValidRequest());

        Assert.Equal("/v1/speech-to-text", elevenHandler.RequestUri!.AbsolutePath);
        Assert.Equal("eleven-key", elevenHandler.ElevenKey);
        Assert.Equal("/v1/audio/transcriptions", openAiHandler.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer", openAiHandler.Authorization?.Scheme);
        Assert.Equal("stt-openai-key", openAiHandler.Authorization?.Parameter);
    }

    [Fact]
    public async Task VideoTranscriptionMapsRecognizedPhrasesToTheOriginalTimeline()
    {
        using var handler = new RecordingHandler("""
            {"text":"Hello world. Go!", "words":[
                {"text":"Hello","type":"word","start":0.25,"end":0.5},
                {"text":" ","type":"spacing"},
                {"text":"world.","type":"word","start":0.51,"end":0.75},
                {"text":" ","type":"spacing"},
                {"text":"Go!","type":"word","start":2,"end":2.5}
            ]}
            """);
        var settings = new SttOptions();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.elevenlabs.io/") };
        var provider = new ElevenLabsTranscriptionClient(http, Options.Create(new ElevenLabsSttOptions { ApiKey = "key" }),
            Options.Create(settings), CreateKeyterms("Aegis", 80));
        var service = new SpeechTranscriptionService([provider], settings, NullLogger<SpeechTranscriptionService>.Instance);
        var result = await new VideoAttachmentAudio(service).TranscribeAsync(VideoClip(), CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Collection(result.Segments,
            first => Assert.Equal(new VideoTranscriptSegment(42.25, 42.75, "Hello world.", false), first),
            second => Assert.Equal(new VideoTranscriptSegment(44, 44.5, "Go!", false), second));
        Assert.Equal("false", handler.Fields["no_verbatim"]);
        Assert.Equal("word", handler.Fields["timestamps_granularity"]);
        Assert.False(handler.Fields.ContainsKey("language_code"));
        Assert.False(handler.Fields.ContainsKey("keyterms"));

        var dictated = await service.TranscribeAsync(ValidRequest());
        Assert.Equal("Hello world. Go!", dictated.Text);
        Assert.Null(dictated.TimedSegments);
        Assert.Equal("true", handler.Fields["no_verbatim"]);
        Assert.Equal("none", handler.Fields["timestamps_granularity"]);
        Assert.Equal("por", handler.Fields["language_code"]);
        Assert.Equal("Aegis", handler.Fields["keyterms"]);
    }

    [Fact]
    public async Task OpenAiVoiceFallbackRequestsCleanSpeechAndKeepsCorrectionsIntact()
    {
        const string correction = "Me acorda às sete. Não, às oito.";
        using var handler = new RecordingHandler("""{"text":"Me acorda às sete. Não, às oito."}""");
        var settings = new SttOptions();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        var fallback = new OpenAiTranscriptionClient(http, Options.Create(new OpenAiSttOptions { ApiKey = "key" }),
            Options.Create(settings));
        var primary = FakeProvider.Failure("elevenlabs", TranscriptionFailureKind.Technical, 503);
        var service = new SpeechTranscriptionService([primary, fallback], settings, NullLogger<SpeechTranscriptionService>.Instance);

        var result = await service.TranscribeAsync(ValidRequest());

        Assert.Equal(correction, result.Text);
        Assert.Equal("pt", handler.Fields["language"]);
        var prompt = handler.Fields["prompt"];
        Assert.Contains("gaguejos", prompt);
        Assert.Contains("autocorreções", prompt);
        Assert.Contains("negações", prompt);
        Assert.Contains("horários", prompt);
        Assert.DoesNotContain("Preserve hesitações", prompt);
    }

    [Fact]
    public async Task VideoTranscriptionWithTheOpenAiFallbackUsesTheActualClipRange()
    {
        using var handler = new RecordingHandler("""{"text":"Bonjour tout le monde!"}""");
        var settings = new SttOptions();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        var provider = new OpenAiTranscriptionClient(http, Options.Create(new OpenAiSttOptions { ApiKey = "key" }),
            Options.Create(settings));
        var primary = FakeProvider.Failure("elevenlabs", TranscriptionFailureKind.Technical, 503);
        var service = new SpeechTranscriptionService([primary, provider], settings, NullLogger<SpeechTranscriptionService>.Instance);
        var result = await new VideoAttachmentAudio(service).TranscribeAsync(VideoClip(), CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal(new VideoTranscriptSegment(42, 47, "Bonjour tout le monde!", true), Assert.Single(result.Segments));
        Assert.Equal("json", handler.Fields["response_format"]);
        Assert.False(handler.Fields.ContainsKey("language"));
        Assert.False(handler.Fields.ContainsKey("prompt"));
    }

    [Fact]
    public async Task VideoWithoutAnAudioTrackSkipsTheProvider()
    {
        var primary = FakeProvider.Success("elevenlabs", "scribe_v2", "ignored");
        var clip = VideoClip() with { HasAudio = false, AudioWav = null, AudioEndSeconds = null };
        var result = await new VideoAttachmentAudio(CreateService(primary, null)).TranscribeAsync(clip, CancellationToken.None);

        Assert.Empty(result.Segments);
        Assert.NotNull(result.Error);
        Assert.Equal(0, primary.Calls);
    }

    private static AttachmentVideoMediaResult VideoClip() =>
        new(DurationSeconds: 90, StartSeconds: 42, EndSeconds: 50, HasAudio: true,
            Frames: [], AudioWav: [1, 2, 3, 4], AudioEndSeconds: 47, Error: null);

    [Theory]
    [InlineData("{\"text\":\"\"}", true)]
    [InlineData("{\"text\":\" \\t \"}", true)]
    [InlineData("{}", false)]
    [InlineData("{\"text\":null}", false)]
    [InlineData("{\"text\":17}", false)]
    [InlineData("[]", false)]
    public async Task ProvidersDistinguishRecognizedEmptySpeechFromMalformedResponse(string json, bool empty)
    {
        var stt = Options.Create(new SttOptions());
        ISpeechTranscriptionProvider[] providers = [
            new ElevenLabsTranscriptionClient(
                new HttpClient(new RecordingHandler(json)) { BaseAddress = new Uri("https://api.elevenlabs.io/") },
                Options.Create(new ElevenLabsSttOptions { ApiKey = "eleven-key" }), stt, CreateKeyterms("Aegis", 80)),
            new OpenAiTranscriptionClient(
                new HttpClient(new RecordingHandler(json)) { BaseAddress = new Uri("https://api.openai.com/") },
                Options.Create(new OpenAiSttOptions { ApiKey = "stt-openai-key" }), stt)
        ];
        foreach (var provider in providers)
        {
            if (empty) Assert.Empty((await provider.TranscribeAsync(ValidRequest())).Text);
            else Assert.Equal(TranscriptionFailureKind.Technical,
                (await Assert.ThrowsAsync<TranscriptionProviderException>(() => provider.TranscribeAsync(ValidRequest()))).Kind);
        }
    }

    [Fact]
    public void SttOptionsNeverReadTheLlmOpenAiKey()
    {
        var noSttKeyConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:AegisDatabase"] = "Host=localhost;Database=aegis",
                ["OPENAI_API_KEY"] = "llm-key"
            })
            .Build();
        var noSttKeyServices = new ServiceCollection();
        noSttKeyServices.AddInfrastructure(noSttKeyConfiguration);
        using var noSttKeyProvider = noSttKeyServices.BuildServiceProvider();
        Assert.Equal(string.Empty, noSttKeyProvider.GetRequiredService<IOptions<OpenAiSttOptions>>().Value.ApiKey);

        var sttKeyConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:AegisDatabase"] = "Host=localhost;Database=aegis",
                ["OPENAI_API_KEY"] = "llm-key",
                ["AEGIS_STT_OPENAI_API_KEY"] = "stt-key"
            })
            .Build();
        var sttKeyServices = new ServiceCollection();
        sttKeyServices.AddInfrastructure(sttKeyConfiguration);
        using var provider = sttKeyServices.BuildServiceProvider();

        Assert.Equal("stt-key", provider.GetRequiredService<IOptions<OpenAiSttOptions>>().Value.ApiKey);
    }

    [Fact]
    public void StatusDoesNotInvokeAProvider()
    {
        var primary = FakeProvider.Success("elevenlabs", "scribe_v2", "ignored");
        var fallback = FakeProvider.Success("openai", "gpt-4o-transcribe", "ignored");
        var status = CreateService(primary, fallback).GetStatus();

        Assert.True(status.Enabled);
        Assert.True(status.Configured);
        Assert.Equal(0, primary.Calls + fallback.Calls);
    }

    [Fact]
    public void StatusEndpointDoesNotPerformPaidTranscription()
    {
        var primary = FakeProvider.Success("elevenlabs", "scribe_v2", "ignored");
        var controller = CreateController(CreateService(primary, null), 100);

        var response = controller.GetTranscriptionStatus();

        Assert.IsType<OkObjectResult>(response.Result);
        Assert.Equal(0, primary.Calls);
    }

    [Fact]
    public async Task EndpointRejectsOversizedAndUnsupportedAudio()
    {
        var service = CreateService(FakeProvider.Success("elevenlabs", "scribe_v2", "ignored"), null, maxBytes: 5);
        var controller = CreateController(service, 5);
        var oversized = FormFile(new byte[6], "audio/webm", "clip.webm");

        var tooLarge = await controller.Transcribe(oversized, Guid.NewGuid().ToString(), 1000, CancellationToken.None);
        var invalidFormat = await CreateController(service, 100).Transcribe(FormFile([1, 2], "audio/flac", "clip.flac"), Guid.NewGuid().ToString(), 1000, CancellationToken.None);

        Assert.Equal(413, Assert.IsType<ObjectResult>(tooLarge.Result).StatusCode);
        Assert.Equal(415, Assert.IsType<ObjectResult>(invalidFormat.Result).StatusCode);
    }

    [Fact]
    public async Task EndpointClearsTheInMemoryAudioBufferAfterTranscription()
    {
        var primary = FakeProvider.Success("elevenlabs", "scribe_v2", "texto");
        var response = await CreateController(CreateService(primary, null), 100)
            .Transcribe(FormFile([7, 8, 9], "audio/webm", "clip.webm"), Guid.NewGuid().ToString(), 1000, CancellationToken.None);

        Assert.IsType<OkObjectResult>(response.Result);
        Assert.NotNull(primary.AudioReference);
        Assert.All(primary.AudioReference!, value => Assert.Equal((byte)0, value));
    }

    [Fact]
    public async Task EndpointReportsThePrimaryRouteWithoutChangingTheBody()
    {
        var requestId = Guid.NewGuid();
        var controller = CreateController(CreateService(FakeProvider.Success("elevenlabs", "scribe_v2", "texto"), null), 100);

        var response = await controller.Transcribe(FormFile([1, 2], "audio/webm", "clip.webm"), requestId.ToString(), 1000, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Equal("primary", controller.HttpContext.Response.Headers[VoiceController.SttRouteHeader].ToString());
        Assert.Equal(
            $"{{\"transcriptionRequestId\":\"{requestId}\",\"text\":\"texto\"}}",
            JsonSerializer.Serialize(ok.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public async Task EndpointReportsTheFallbackRouteWithoutChangingTheBody()
    {
        var requestId = Guid.NewGuid();
        var primary = FakeProvider.Failure("elevenlabs", TranscriptionFailureKind.Technical, 503);
        var fallback = FakeProvider.Success("openai", "gpt-4o-transcribe", "texto fallback");
        var controller = CreateController(CreateService(primary, fallback), 100);

        var response = await controller.Transcribe(FormFile([1, 2], "audio/webm", "clip.webm"), requestId.ToString(), 1000, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Equal("fallback", controller.HttpContext.Response.Headers[VoiceController.SttRouteHeader].ToString());
        Assert.Equal(
            $"{{\"transcriptionRequestId\":\"{requestId}\",\"text\":\"texto fallback\"}}",
            JsonSerializer.Serialize(ok.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static SpeechTranscriptionService CreateService(
        FakeProvider primary,
        FakeProvider? fallback,
        int maxBytes = 20 * 1024 * 1024) =>
        new([primary, .. (fallback is null ? [] : new[] { fallback })], new SttOptions { MaxAudioBytes = maxBytes }, NullLogger<SpeechTranscriptionService>.Instance);

    private static SttKeytermProvider CreateKeyterms(string terms, int maximum) =>
        new(Options.Create(new SttOptions { Keyterms = terms, MaxKeyterms = maximum }), NullLogger<SttKeytermProvider>.Instance);

    private static TranscriptionRequest ValidRequest(string contentType = "audio/webm") =>
        new(Guid.NewGuid(), [1, 2, 3, 4], "clip.webm", contentType, 1000);

    private static VoiceController CreateController(ISpeechTranscriptionService service, int maxBytes)
    {
        var controller = new VoiceController(new FakeVoiceService(), service, Options.Create(new SttOptions { MaxAudioBytes = maxBytes }));
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    private static IFormFile FormFile(byte[] data, string contentType, string name)
    {
        var file = new FormFile(new MemoryStream(data), 0, data.Length, "audio", name) { Headers = new HeaderDictionary() };
        file.Headers.ContentType = contentType;
        return file;
    }

    private sealed class FakeProvider(string providerName, string model, Func<TranscriptionRequest, CancellationToken, Task<ProviderTranscriptionResult>> action) : ISpeechTranscriptionProvider
    {
        public int Calls { get; private set; }
        public byte[]? LastAudio { get; private set; }
        public byte[]? AudioReference { get; private set; }
        public string ProviderName { get; } = providerName;
        public string Model { get; } = model;
        public int KeytermCount => 0;
        public bool IsConfigured => true;

        public async Task<ProviderTranscriptionResult> TranscribeAsync(TranscriptionRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            AudioReference = request.Audio;
            LastAudio = request.Audio.ToArray();
            return await action(request, cancellationToken);
        }

        public static FakeProvider Success(string provider, string model, string text) => new(provider, model, (_, _) => Task.FromResult(new ProviderTranscriptionResult(text, provider, model)));
        public static FakeProvider Failure(string provider, TranscriptionFailureKind kind, int? status) => new(provider, "scribe_v2", (_, _) => Task.FromException<ProviderTranscriptionResult>(new TranscriptionProviderException(kind, provider, "failure", status)));
        public static FakeProvider Cancel(string provider) => new(provider, "scribe_v2", (_, token) => Task.FromCanceled<ProviderTranscriptionResult>(token));
    }

    private sealed class RecordingHandler(string responseJson) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public string? ElevenKey { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }
        public Dictionary<string, string> Fields { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            ElevenKey = request.Headers.TryGetValues("xi-api-key", out var values) ? values.Single() : null;
            Authorization = request.Headers.Authorization;
            Fields.Clear();
            if (request.Content is MultipartFormDataContent multipart)
            {
                foreach (var part in multipart)
                {
                    var name = part.Headers.ContentDisposition?.Name?.Trim('"');
                    if (!string.IsNullOrEmpty(name) && part.Headers.ContentDisposition?.FileName is null)
                        Fields[name] = await part.ReadAsStringAsync(cancellationToken);
                }
            }
            _ = request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(responseJson) };
        }
    }

    private sealed class FakeVoiceService : IVoiceService
    {
        public Task<ActiveTurn> RegisterTurnAsync(Guid turnId, Guid conversationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<VoiceStream> StartSpeechAsync(StartSpeechRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CancelTurnResult> CancelSpeechAsync(Guid speechRequestId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CancelTurnResult> CancelTurnAsync(Guid turnId, string reason, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CancelAllTurnsAsync(string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool TryCompleteTurnWithoutSpeech(Guid turnId) => false;
        public void CompleteSpeech(Guid speechRequestId) { }
        public void FailSpeech(Guid speechRequestId) { }
        public Task<SpeechServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(new SpeechServiceStatus(false, false, "", 0, 0));
    }
}
