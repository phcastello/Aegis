// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Buffers.Binary;
using System.Text;
using Aegis.Application.Chat;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class AttachmentImagePreviewTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    // A PNG whose IHDR declares a size far beyond the decoder budget; the rest of the stream is absent.
    private static byte[] HugePng()
    {
        var header = new byte[33];
        Png.AsSpan(0, 8).CopyTo(header);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8), 13);
        "IHDR"u8.CopyTo(header.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(16), 100_000);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(20), 100_000);
        header[24] = 8; header[25] = 6;
        return header;
    }

    [Theory]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("image/webp", true)]
    [InlineData("image/gif", true)]
    [InlineData("image/svg+xml", false)]
    [InlineData("text/html", false)]
    [InlineData("application/pdf", false)]
    [InlineData("video/mp4", false)]
    public void OnlySafeRasterTypesArePreviewedOrServedInline(string contentType, bool expected) =>
        Assert.Equal(expected, AttachmentImagePreview.IsRaster(contentType));

    [Fact]
    public void TypeComesFromTheBytesNotTheName()
    {
        Assert.Equal("image/png", ChatAttachmentContent.Identify("nota.txt", Png));
        var svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
        Assert.False(AttachmentImagePreview.IsRaster(ChatAttachmentContent.Identify("foto.png", svg)));
        var html = Encoding.UTF8.GetBytes("<!doctype html><script>alert(1)</script>");
        Assert.False(AttachmentImagePreview.IsRaster(ChatAttachmentContent.Identify("foto.png", html)));
    }

    [Fact]
    public async Task InputOverTheSizeBudgetIsNotDecoded() =>
        Assert.Null(await AttachmentImagePreview.CreateAsync(new MemoryStream(Png), 26 * 1024 * 1024, default));

    [Fact]
    public async Task NotAnImageHasNoPreview() =>
        Assert.Null(await AttachmentImagePreview.CreateAsync(new MemoryStream("texto"u8.ToArray()), 5, default));

    [AttachmentVideoMediaTests.FfmpegFact]
    public async Task HugeDeclaredDimensionsAreRefusedBeforeDecoding() =>
        {
        var huge = HugePng();
        Assert.Null(await AttachmentImagePreview.CreateAsync(new MemoryStream(huge), huge.Length, default));
        }

    [AttachmentVideoMediaTests.FfmpegFact]
    public async Task ValidPngGivesWebpPreview()
    {
        var preview = await AttachmentImagePreview.CreateAsync(new MemoryStream(Png), Png.Length, default);
        Assert.NotNull(preview);
        Assert.Equal("RIFF"u8.ToArray(), preview[..4]);
        Assert.Equal("WEBP"u8.ToArray(), preview[8..12]);
    }
}
