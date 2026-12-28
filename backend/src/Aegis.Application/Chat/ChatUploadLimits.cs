// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public static class ChatUploadLimits
{
    public const int MaxFiles = 20;
    public const int MaxFileBytes = 512 * 1024 * 1024;
    public const long MaxMessageBytes = (long)MaxFiles * MaxFileBytes;
    public const int ChunkSize = 4 * 1024 * 1024;

    public static int ChunkCount(int size) => size == 0 ? 0 : (size - 1) / ChunkSize + 1;

    // Anthropic vision: an image with a side above 8000 px is rejected by the model (HTTP 400).
    // Clients mirror this in packages/aegis-client/src/services/chatAttachments.ts.
    public const int MaxImageSide = 8000;
    public const string ImageTooLargeCode = "attachment_image_too_large";

    public static bool ExceedsImageSide(int? width, int? height) =>
        width is > MaxImageSide || height is > MaxImageSide;
}

// Refused before the message is saved, so the owner sees the file name and the limit.
public sealed class ChatImageTooLargeException(string fileName, int width, int height)
    : ArgumentException($"{fileName} tem {width} × {height} pixels. O limite é {ChatUploadLimits.MaxImageSide} em cada lado. Corte a imagem em partes e anexe de novo.")
{
    public static void ThrowIfTooLarge(string fileName, int? width, int? height)
    {
        // Unknown size: the provider decides.
        if (width is not { } w || height is not { } h) return;
        if (ChatUploadLimits.ExceedsImageSide(w, h)) throw new ChatImageTooLargeException(fileName, w, h);
    }
}
