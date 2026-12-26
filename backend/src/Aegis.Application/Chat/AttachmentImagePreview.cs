// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;

namespace Aegis.Application.Chat;

// Dimensions are probed before decoding so a huge declared size never reaches the decoder.
public static class AttachmentImagePreview
{
    public const string PreviewContentType = "image/webp";
    private const int MaxSide = 1024;
    private const long MaxPixels = 40_000_000;
    private const int MaxInputBytes = 25 * 1024 * 1024;
    private const int MaxPreviewBytes = 8 * 1024 * 1024;
    private static readonly SemaphoreSlim Slots = new(2, 2);

    public static bool IsRaster(string contentType) =>
        contentType is "image/png" or "image/jpeg" or "image/webp" or "image/gif";

    public static async Task<byte[]?> CreateAsync(Stream source, long size, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() || size > MaxInputBytes) return null;
        await Slots.WaitAsync(ct);
        DirectoryInfo? directory = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var token = timeout.Token;
            directory = Directory.CreateTempSubdirectory("aegis-image-");
            var input = Path.Combine(directory.FullName, "image");
            await using (var file = new FileStream(input, FileMode.CreateNew, FileAccess.Write))
                await source.CopyToAsync(file, token);
            var (probed, probeOutput) = await AttachmentVideoMedia.RunAsync("ffprobe", [
                "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "csv=p=0", input
            ], directory, 4096, token);
            var parts = probed ? probeOutput.Trim().Split(',') : Array.Empty<string>();
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height)
                || width <= 0 || height <= 0 || (long)width * height > MaxPixels)
                return null;
            var output = Path.Combine(directory.FullName, "preview.webp");
            // -map_metadata -1 drops EXIF such as GPS; autorotate applies the orientation; first frame only for animations.
            var (ok, _) = await AttachmentVideoMedia.RunAsync("ffmpeg", [
                "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-max_alloc", "67108864",
                "-i", input, "-map", "0:v:0", "-map_metadata", "-1", "-frames:v", "1", "-threads", "1",
                "-vf", $"scale='min({MaxSide},iw)':'min({MaxSide},ih)':force_original_aspect_ratio=decrease",
                "-c:v", "libwebp", "-q:v", "80", "-f", "webp", output
            ], directory, MaxPreviewBytes, token);
            var preview = new FileInfo(output);
            return ok && preview.Exists && preview.Length is > 0 and <= MaxPreviewBytes
                ? await File.ReadAllBytesAsync(output, token)
                : null;
        }
        finally
        {
            Slots.Release();
            directory?.Delete(true);
        }
    }
}
