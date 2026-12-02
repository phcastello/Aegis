using System.Text.Json;
using Aegis.Application.Observability;
using Aegis.Application.Voice;
using Aegis.Infrastructure.Voice;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class SpeechPronunciationTests
{
    [Theory]
    [InlineData("Abra a Steam. O steam deck está pronto!", "Abra a Stím. O Stím deck está pronto!")]
    [InlineData("Steam: já abriu. Você viu a “STEAM”?", "Stím: já abriu. Você viu a “Stím”?")]
    [InlineData("Steamworks, SteamVR, upstream, Steam_Deck e Steam.exe", "Steamworks, SteamVR, upstream, Steam_Deck e Steam.exe")]
    [InlineData("https://exemplo.com/?q=Steam e www.Steam.com são links da Steam.", "https://exemplo.com/?q=Steam e www.Steam.com são links da Stím.")]
    [InlineData("Use `echo Steam`, steam://run/12 ou C:\\Games\\Steam.", "Use `echo Steam`, steam://run/12 ou C:\\Games\\Steam.")]
    public async Task AppliesTheAliasOnlyToStandaloneSpeech(string text, string expected)
    {
        var handler = new SpeechHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        using var metrics = new AegisMetrics();
        var client = new AegisSpeechClient(http, Options.Create(new AegisTtsOptions()), NullLogger<AegisSpeechClient>.Instance, metrics);
        var request = new SpeechRequest(Guid.NewGuid(), Guid.NewGuid(), "test-voice", text, Guid.NewGuid());

        await using var speech = await client.StreamSpeechAsync(request);

        Assert.Equal(expected, handler.Text);
        Assert.Equal(text, request.Text);
    }

    private sealed class SpeechHandler : HttpMessageHandler
    {
        public string? Text { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Text = json.RootElement.GetProperty("text").GetString();
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent([0, 0]) };
            response.Content.Headers.ContentType = new("application/octet-stream");
            response.Headers.Add("X-Aegis-Audio-Format", "pcm_s16le");
            response.Headers.Add("X-Aegis-Sample-Rate", "24000");
            response.Headers.Add("X-Aegis-Channels", "1");
            response.Headers.Add("X-Aegis-Voice-Profile", "AegisVoicev1.0");
            return response;
        }
    }
}
