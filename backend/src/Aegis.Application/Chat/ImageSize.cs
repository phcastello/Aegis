// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Buffers.Binary;

namespace Aegis.Application.Chat;

// Reads the displayed size (EXIF orientation applied) from the file header, without decoding any pixels.
public static class ImageSize
{
    // shortcut: a JPEG whose size header sits after 512 KiB of metadata gets no size, raise if real photos need it.
    private const int MaxPrefix = 512 * 1024;

    public static async Task<(int Width, int Height)?> ReadAsync(Stream source, long size, CancellationToken ct)
    {
        var buffer = new byte[(int)Math.Min(size, MaxPrefix)];
        var read = await source.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        return Parse(buffer.AsSpan(0, read));
    }

    public static (int Width, int Height)? Parse(ReadOnlySpan<byte> b)
    {
        int w = 0, h = 0;
        if (b.Length >= 24 && b.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            w = (int)BinaryPrimitives.ReadUInt32BigEndian(b[16..]);
            h = (int)BinaryPrimitives.ReadUInt32BigEndian(b[20..]);
        }
        else if (b.Length >= 10 && (b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8)))
        {
            w = BinaryPrimitives.ReadUInt16LittleEndian(b[6..]);
            h = BinaryPrimitives.ReadUInt16LittleEndian(b[8..]);
        }
        else if (b.Length >= 30 && b.StartsWith("RIFF"u8) && b[8..].StartsWith("WEBP"u8))
            (w, h) = Webp(b);
        else if (b.StartsWith(new byte[] { 255, 216, 255 }))
            return Jpeg(b);
        return w is > 0 and < 1 << 20 && h is > 0 and < 1 << 20 ? (w, h) : null;
    }

    private static (int, int) Webp(ReadOnlySpan<byte> b)
    {
        if (b[12..].StartsWith("VP8X"u8)) return (1 + (b[24] | b[25] << 8 | b[26] << 16), 1 + (b[27] | b[28] << 8 | b[29] << 16));
        if (b[12..].StartsWith("VP8L"u8) && b[20] == 0x2f)
            return (1 + (b[21] | (b[22] & 0x3f) << 8), 1 + (b[22] >> 6 | b[23] << 2 | (b[24] & 0x0f) << 10));
        if (b[12..].StartsWith("VP8 "u8) && b[23] == 0x9d && b[24] == 0x01 && b[25] == 0x2a)
            return (BinaryPrimitives.ReadUInt16LittleEndian(b[26..]) & 0x3fff, BinaryPrimitives.ReadUInt16LittleEndian(b[28..]) & 0x3fff);
        return (0, 0);
    }

    private static (int, int)? Jpeg(ReadOnlySpan<byte> b)
    {
        int orientation = 1, i = 2;
        while (i + 4 <= b.Length)
        {
            if (b[i] != 0xff) return null;
            int marker = b[i + 1];
            if (marker == 0xff) { i++; continue; }
            if (marker is 0xd8 or 0x01 || marker is >= 0xd0 and <= 0xd7) { i += 2; continue; }
            if (marker == 0xda || marker == 0xd9) return null;
            int length = BinaryPrimitives.ReadUInt16BigEndian(b[(i + 2)..]);
            if (length < 2) return null;
            if (marker == 0xe1 && i + 2 + length <= b.Length) orientation = ExifOrientation(b.Slice(i + 4, length - 2), orientation);
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                if (i + 9 > b.Length) return null;
                int h = BinaryPrimitives.ReadUInt16BigEndian(b[(i + 5)..]), w = BinaryPrimitives.ReadUInt16BigEndian(b[(i + 7)..]);
                if (w == 0 || h == 0) return null;
                return orientation >= 5 ? (h, w) : (w, h);
            }
            i += 2 + length;
        }
        return null;
    }

    private static int ExifOrientation(ReadOnlySpan<byte> app1, int fallback)
    {
        if (app1.Length < 14 || !app1.StartsWith("Exif\0\0"u8)) return fallback;
        var tiff = app1[6..];
        bool big = tiff[0] == (byte)'M';
        if (!big && tiff[0] != (byte)'I') return fallback;
        long ifd = big ? BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]);
        if (ifd + 2 > tiff.Length) return fallback;
        int count = U16(tiff, big, (int)ifd);
        for (int n = 0; n < count; n++)
        {
            long entry = ifd + 2 + n * 12L;
            if (entry + 12 > tiff.Length) break;
            if (U16(tiff, big, (int)entry) != 0x0112) continue;
            var value = U16(tiff, big, (int)entry + 8);
            return value is >= 1 and <= 8 ? value : fallback;
        }
        return fallback;
    }

    private static int U16(ReadOnlySpan<byte> data, bool big, int at) =>
        big ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
}
