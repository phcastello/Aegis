// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Application.Chat;

public static class ChatUploadLimits
{
    public const int MaxFiles = 20;
    public const int MaxFileBytes = 512 * 1024 * 1024;
    public const long MaxMessageBytes = (long)MaxFiles * MaxFileBytes;
    public const int ChunkSize = 4 * 1024 * 1024;

    public static int ChunkCount(int size) => size == 0 ? 0 : (size - 1) / ChunkSize + 1;
}
