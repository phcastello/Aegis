// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Text;
using System.Text.Json;
using Aegis.Application.Email;
using Aegis.Domain;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Email;
using Aegis.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aegis.Application.Tests;

// v0.11.0 extra 1, V2: the text of a PDF attached to a Gmail message (a bus ticket). Invented data.
public sealed class TripAttachmentTests
{
    private const string TicketText = "Passagem de onibus. Localizador BUS4471. Viacao Exemplo, rodoviaria de Lisboa, plataforma 12, poltrona 14. Saida: 9 de janeiro de 2027, 21:30.";

    private sealed class GmailHandler(string mime, string fileName, byte[] file, long? size = null) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString(); Requests.Add(url);
            var body = url.Contains("/attachments/")
                ? JsonSerializer.Serialize(new { size = file.Length, data = Convert.ToBase64String(file).Replace('+', '-').Replace('/', '_').TrimEnd('=') })
                : JsonSerializer.Serialize(new
                {
                    id = "m1", threadId = "t1", internalDate = "1798848000000",
                    payload = new
                    {
                        mimeType = "multipart/mixed",
                        headers = new[] { new { name = "From", value = "Viacao <vendas@bus.example>" }, new { name = "Subject", value = "Sua passagem" } },
                        parts = new object[]
                        {
                            new { mimeType = "text/plain", body = new { data = Convert.ToBase64String("Segue a passagem em anexo.\n"u8.ToArray()).Replace('+', '-').Replace('/', '_') } },
                            new { mimeType = mime, filename = fileName, body = new { attachmentId = "att-1", size = size ?? file.Length } },
                        }
                    }
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static async Task<(GmailService Service, GmailHandler Handler, HttpClient Http)> CreateAsync(string mime, string fileName, byte[] file, long? size = null)
    {
        var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var tokens = new EmailTokenProtector(DataProtectionProvider.Create("Aegis.TripAttachment.Tests"));
        db.EmailAccountConnections.Add(new EmailAccountConnection("gmail", "eval@example.test", tokens.Protect("access"), tokens.Protect("refresh"),
            DateTimeOffset.UtcNow.AddHours(1), GmailOptions.DefaultScope));
        await db.SaveChangesAsync();
        var handler = new GmailHandler(mime, fileName, file, size); var http = new HttpClient(handler);
        return (new GmailService(http, Options.Create(new GmailOptions()), new GoogleAccessTokenProvider(db, http, Options.Create(new GmailOptions()), tokens)), handler, http);
    }

    private static byte[] Pdf(string text)
    {
        // Minimal one-page PDF; poppler rebuilds the missing cross-reference table.
        var stream = $"BT /F1 12 Tf 20 700 Td ({text}) Tj ET";
        return Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n"
            + "3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>endobj\n"
            + $"4 0 obj<</Length {stream.Length}>>stream\n{stream}\nendstream endobj\n5 0 obj<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n");
    }

    [Fact]
    public async Task OnlyAPdfOfThatMailIsDownloaded()
    {
        var (service, handler, http) = await CreateAsync("image/png", "foto.png", [1, 2, 3]);
        using var _ = http;
        var other = await Assert.ThrowsAsync<ArgumentException>(() => service.ReadPdfTextAsync("m1", "att-9"));
        Assert.Contains("não está nesse e-mail", other.Message);
        var image = await Assert.ThrowsAsync<ArgumentException>(() => service.ReadPdfTextAsync("m1", "att-1"));
        Assert.Contains("Só leio anexo PDF", image.Message);
        Assert.DoesNotContain(handler.Requests, r => r.Contains("/attachments/"));
    }

    [Fact]
    public async Task ABigOrDisguisedPdfIsRefused()
    {
        var (big, _, http1) = await CreateAsync("application/pdf", "passagem.pdf", [1], size: 11 * 1024 * 1024);
        using var _1 = http1;
        Assert.Contains("grande demais", (await Assert.ThrowsAsync<ArgumentException>(() => big.ReadPdfTextAsync("m1", "passagem.pdf"))).Message);
        var (fake, _, http2) = await CreateAsync("application/pdf", "passagem.pdf", "not a pdf at all"u8.ToArray());
        using var _2 = http2;
        Assert.Contains("não é um PDF", (await Assert.ThrowsAsync<ArgumentException>(() => fake.ReadPdfTextAsync("m1", "att-1"))).Message);
    }

    [Fact]
    public async Task ThePdfTextIsReadByAttachmentIdOrFileName()
    {
        if (!File.Exists("/usr/bin/pdftotext")) return; // the test image has no poppler; the server image has it
        var (service, _, http) = await CreateAsync("application/pdf", "passagem.pdf", Pdf(TicketText));
        using var _ = http;
        Assert.Contains("BUS4471", await service.ReadPdfTextAsync("m1", "att-1"));
        Assert.Contains("poltrona 14", await service.ReadPdfTextAsync("m1", "Passagem.PDF"));
    }
}
