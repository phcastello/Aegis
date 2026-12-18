// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public static class ChatUploadLimits
{
    public const int MaxFiles = 20;
    public const int MaxFileBytes = 512 * 1024 * 1024;
    public const long MaxMessageBytes = (long)MaxFiles * MaxFileBytes;
    public const int ChunkSize = 4 * 1024 * 1024;

    public static int ChunkCount(int size) => size == 0 ? 0 : (size - 1) / ChunkSize + 1;
}
