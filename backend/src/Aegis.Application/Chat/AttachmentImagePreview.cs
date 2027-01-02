// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Globalization;

namespace Aegis.Application.Chat;

// Dimensions are probed before decoding so a huge declared size never reaches the decoder.
public static class AttachmentImagePreview
{
    public const string PreviewContentType = "image/webp";
    private const int MaxSide = 1024;
    // Measured with ffmpeg in a 512 MB container: a 50 Mpx JPEG peaks near 90 MB, a 50 Mpx PNG near 170 MB (one frame of 4 bytes
    // per pixel is held). 64 Mpx covers 50 Mpx phone photos; -max_alloc below makes a larger PNG fail safely and show as a file.
    private const long MaxPixels = 64_000_000;
    private const int MaxInputBytes = 40 * 1024 * 1024;
    private const int MaxPreviewBytes = 8 * 1024 * 1024;
    private static readonly SemaphoreSlim Slots = new(1, 1);
    // Made previews stay in memory so a repeated request does not run ffmpeg again (about 1 s for a 12 Mpx photo).
    // shortcut: the whole cache is dropped when full, and it is lost on restart; use a size-ordered eviction if previews get large.
    private const long CacheBytes = 32 * 1024 * 1024;
    private static readonly Dictionary<Guid, byte[]> Made = [];
    private static long madeBytes;

    public static byte[]? Cached(Guid attachmentId)
    {
        lock (Made) return Made.GetValueOrDefault(attachmentId);
    }

    public static void Remember(Guid attachmentId, byte[] preview)
    {
        lock (Made)
        {
            if (preview.Length > CacheBytes / 4) return;
            if (madeBytes + preview.Length > CacheBytes) { Made.Clear(); madeBytes = 0; }
            if (Made.TryAdd(attachmentId, preview)) madeBytes += preview.Length;
        }
    }

    public static bool IsRaster(string contentType) =>
        contentType is "image/png" or "image/jpeg" or "image/webp" or "image/gif";

    public static async Task<byte[]?> CreateAsync(Stream source, long size, CancellationToken ct, TimeSpan? budget = null)
    {
        if (!OperatingSystem.IsLinux() || size > MaxInputBytes) return null;
        await Slots.WaitAsync(ct);
        DirectoryInfo? directory = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(budget ?? TimeSpan.FromSeconds(20));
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
                "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-max_alloc", "268435456",
                "-i", input, "-map", "0:v:0", "-map_metadata", "-1", "-frames:v", "1", "-threads", "1",
                "-vf", $"scale='min({MaxSide},iw)':'min({MaxSide},ih)':force_original_aspect_ratio=decrease",
                "-c:v", "libwebp", "-q:v", "80", "-f", "webp", output
            ], directory, MaxPreviewBytes, token);
            var preview = new FileInfo(output);
            return ok && preview.Exists && preview.Length is > 0 and <= MaxPreviewBytes
                ? await File.ReadAllBytesAsync(output, token)
                : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // the 20 s budget ran out: no preview, the app shows the file
        }
        finally
        {
            Slots.Release();
            directory?.Delete(true);
        }
    }
}
