// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;
using Aegis.Application.Email;

namespace Aegis.Infrastructure.Email;

public sealed partial class GmailService : IEmailAttachmentReader
{
    private const long MaxPdfBytes = 10 * 1024 * 1024;
    private const int MaxPdfChars = 50_000;

    public async Task<string> ReadPdfTextAsync(string emailId, string attachment, CancellationToken cancellationToken = default)
    {
        var mail = await ReadEmailAsync(emailId, EmailBodyReadPurpose.Full, cancellationToken);
        var found = mail.Attachments.Where(a => !a.IsInline && a.AttachmentId is not null).FirstOrDefault(a => a.AttachmentId == attachment)
            ?? mail.Attachments.Where(a => !a.IsInline && a.AttachmentId is not null).FirstOrDefault(a => string.Equals(a.FileName, attachment, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Esse anexo não está nesse e-mail.");
        var isPdf = string.Equals(found.MimeType, "application/pdf", StringComparison.OrdinalIgnoreCase)
            || (found.FileName?.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) == true && found.MimeType is null or "application/octet-stream");
        if (!isPdf) throw new ArgumentException("Só leio anexo PDF. Peça a ele para anexar a passagem na conversa.");
        if (found.Size is null or > MaxPdfBytes) throw new ArgumentException("O PDF é grande demais. Peça a ele para anexar na conversa.");
        var token = await GetAccessTokenAsync(cancellationToken);
        var part = await SendGmailAsync<GmailAttachmentBody>(HttpMethod.Get,
            $"https://gmail.googleapis.com/gmail/v1/users/me/messages/{Uri.EscapeDataString(emailId)}/attachments/{Uri.EscapeDataString(found.AttachmentId!)}",
            token, body: null, cancellationToken) ?? throw new ArgumentException("Não consegui baixar o anexo.");
        var data = (part.Data ?? "").Replace('-', '+').Replace('_', '/');
        var bytes = Convert.FromBase64String(data.PadRight(data.Length + (4 - data.Length % 4) % 4, '='));
        if (bytes.Length > MaxPdfBytes || bytes.Length < 5 || Encoding.ASCII.GetString(bytes, 0, 5) != "%PDF-") throw new ArgumentException("O anexo não é um PDF legível.");
        var text = await PdfText.ExtractAsync(bytes, MaxPdfChars, cancellationToken);
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("O PDF não tem texto (pode ser imagem). Peça a ele para anexar a foto ou o PDF na conversa.");
        return text;
    }

    private sealed class GmailAttachmentBody
    {
        [JsonPropertyName("data")] public string? Data { get; init; }
    }
}

// pdftotext (poppler-utils, already in the server image) under the same limits the chat uses for attachments.
public static class PdfText
{
    public static async Task<string> ExtractAsync(byte[] pdf, int maxChars, CancellationToken ct)
    {
        var dir = Directory.CreateTempSubdirectory("aegis-pdf-");
        try
        {
            var input = Path.Combine(dir.FullName, "in.pdf");
            await File.WriteAllBytesAsync(input, pdf, ct);
            var start = new ProcessStartInfo("/usr/bin/prlimit")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = dir.FullName
            };
            start.Environment.Clear();
            start.Environment["PATH"] = "/usr/bin:/bin";
            start.Environment["LC_ALL"] = "C";
            start.Environment["TMPDIR"] = dir.FullName;
            foreach (var arg in new[] { "--as=1073741824", "--cpu=20", "--fsize=16777216", "--core=0", "--", "/usr/bin/pdftotext", "-nopgbrk", "-enc", "UTF-8", input, "-" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new ArgumentException("Leitor de PDF indisponível.");
            using var cancel = ct.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
            var discard = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            var buffer = new char[4096]; var result = new StringBuilder(); int read;
            while ((read = await process.StandardOutput.ReadAsync(buffer, CancellationToken.None)) != 0)
                result.Append(buffer, 0, Math.Min(read, maxChars - result.Length));
            await Task.WhenAll(discard, process.WaitForExitAsync(CancellationToken.None));
            ct.ThrowIfCancellationRequested();
            return process.ExitCode == 0 ? result.ToString() : "";
        }
        finally { try { dir.Delete(true); } catch (IOException) { } }
    }
}
