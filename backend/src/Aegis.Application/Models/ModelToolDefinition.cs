// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;

namespace Aegis.Application.Models;

public sealed record ModelToolDefinition(
    string Name,
    string Description,
    JsonElement ParametersSchema);
