// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.Json;

namespace Aegis.Application.Tools;

public sealed record AegisToolResult(
    bool Success,
    string Content,
    string? ErrorCode = null,
    string? AuditMetadataJson = null,
    JsonElement? ModelOutput = null);
