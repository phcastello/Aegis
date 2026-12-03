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
    [InlineData("Custa R$ 1,00 na Steam.", "Custa um real na Stím.")]
    [InlineData("O chip HC1 grava o modelo no hardware.", "O chip aga cê um grava o modelo no rárduér.")]
    [InlineData("HC-1, HC10 e HC1.2.", "aga cê um, agá cê dez e agá cê um ponto dois.")]
    [InlineData("DC-1 e HC2", "dê cê número um e agá cê dois")]
    [InlineData("Hardware e SOFTWARE. Vários softwares.", "rárduér e sóftuér. Vários sóftuérs.")]
    [InlineData("Uma GPU da AMD e o modelo GPT-5.2.", "Uma gê pê u da á ême dê e o modelo gê pê tê cinco ponto dois.")]
    [InlineData("HC-02 e H100", "agá cê zero dois e agá cem")]
    [InlineData("GPT-5 custa USD2; HC1, US$1.", "gê pê tê cinco custa dois dólares; aga cê um, um dólar.")]
    [InlineData("ARM64, CUDA, NASA, H2O, xHC1, hc1 e hardwareado", "ARM64, CUDA, NASA, H2O, xHC1, hc1 e hardwareado")]
    [InlineData("https://aegis.pt/HC1/hardware, HC1.dll, $HC1, /dev/HC1 e `Hardware HC1`.", "https://aegis.pt/HC1/hardware, HC1.dll, $HC1, /dev/HC1 e `Hardware HC1`.")]
    [InlineData("A taxa é de R$2,50.", "A taxa é de dois reais e cinquenta centavos.")]
    [InlineData("R$ 0,01 e US$ 0,50.", "um centavo de real e cinquenta centavos de dólar.")]
    [InlineData("A entrada custa US$0.005 por mil tokens.", "A entrada custa cinco milésimos de dólar por mil tokens.")]
    [InlineData("$0.005", "cinco milésimos de dólar")]
    [InlineData("US$.50", "cinquenta centavos de dólar")]
    [InlineData("Valores em R$ e US$. O arquivo CAD está pronto.", "Valores em reais e dólares. O arquivo CAD está pronto.")]
    [InlineData("US$ 1,250 e R$ 1.250", "mil duzentos e cinquenta dólares e mil duzentos e cinquenta reais")]
    [InlineData("Um investimento de 1.000.000 EUR.", "Um investimento de um milhão de euros.")]
    [InlineData("A receita foi de R$ 12,34,56.", "A receita foi de R$ 12,34,56.")]
    [InlineData("₩10, MX$2 e AR$3", "dez wons sul-coreanos, dois pesos mexicanos e três pesos argentinos")]
    [InlineData("Exemplo: ```echo `id` US$5```. Custa US$6.", "Exemplo: ```echo `id` US$5```. Custa seis dólares.")]
    [InlineData("O teste custa BRL 0.", "O teste custa zero reais.")]
    [InlineData("Por milhão de tokens, de US$ 5 a US$ 10.", "Por milhão de tokens, de cinco dólares a dez dólares.")]
    [InlineData("O negócio foi de US$ 2 milhões.", "O negócio foi de dois milhões de dólares.")]
    [InlineData("US$1.5B e R$2 mi", "um vírgula cinco bilhão de dólares e dois milhões de reais")]
    [InlineData("R$ 1,5 bilhão", "um vírgula cinco bilhão de reais")]
    [InlineData("US$1.01 por hora.", "um dólar e um centavo por hora.")]
    [InlineData("US$1,234.56", "mil duzentos e trinta e quatro dólares e cinquenta e seis centavos")]
    [InlineData("R$ 1.234,56", "mil duzentos e trinta e quatro reais e cinquenta e seis centavos")]
    [InlineData("O saldo é de -R$ 2,01.", "O saldo é de menos dois reais e um centavo.")]
    [InlineData("O limite é de 10 USD.", "O limite é de dez dólares.")]
    [InlineData("Custou 2 €?", "Custou dois euros?")]
    [InlineData("2 EUR e 1 GBP", "dois euros e uma libra")]
    [InlineData("€0,99", "noventa e nove centavos de euro")]
    [InlineData("£2.05", "duas libras e cinco pence")]
    [InlineData("£2 e ¥2.", "duas libras e dois ienes.")]
    [InlineData("CAD 2 e AUD 1", "dois dólares canadenses e um dólar australiano")]
    [InlineData("CN¥ 5, CHF 2 e ₹1.", "cinco yuans, dois francos suíços e uma rupia indiana.")]
    [InlineData("Veja https://example.org/preco/R$2 ou use `echo US$5`.", "Veja https://example.org/preco/R$2 ou use `echo US$5`.")]
    [InlineData("A variável $HOME e o valor 9,99.", "A variável $HOME e o valor 9,99.")]
    public async Task SendsPronunciationOnlyInTheSynthesizerPayload(string text, string expected)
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
