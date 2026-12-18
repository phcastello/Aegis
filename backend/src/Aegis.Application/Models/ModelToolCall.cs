// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;

namespace Aegis.Application.Models;

public sealed record ModelToolCall(
    string Id,
    string Name,
    JsonElement Arguments);
