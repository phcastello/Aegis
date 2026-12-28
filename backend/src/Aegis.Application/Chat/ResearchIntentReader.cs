// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text;
using System.Text.Json;

namespace Aegis.Application.Chat;

/// <summary>
/// Reads the announcement ("intent") of a delegation call from the streamed arguments, as soon as that
/// string is closed and before the brief that follows it is written. Only a complete string that is the
/// first property of the root object is released, once; anything else (another order, cut or invalid
/// JSON) releases nothing and the finished call is read normally.
/// </summary>
public sealed class ResearchIntentReader
{
    // The announcement is short: if it has not closed by here it is not first, and parsing stops.
    private const int MaximumPrefix = 2048;
    private readonly StringBuilder buffer = new();
    private bool finished;

    public static bool IsDelegationTool(string? name) =>
        name is ResearchDelegation.ToolName or ResearchDelegation.PythonToolName or ResearchDelegation.VideoToolName;

    public static bool TryNormalize(string? raw, out string intent) => ResearchDelegation.TryReadIntent(raw, out intent);

    public string? Append(string delta)
    {
        if (finished) return null;
        buffer.Append(delta);
        if (buffer.Length > MaximumPrefix) { finished = true; return null; }
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(buffer.ToString()), isFinalBlock: false, state: default);
            // A false Read is a token still being written: wait for the next delta.
            if (!reader.Read()) return null;
            if (reader.TokenType != JsonTokenType.StartObject) return Stop();
            if (!reader.Read()) return null;
            if (reader.TokenType != JsonTokenType.PropertyName || reader.GetString() != "intent") return Stop();
            if (!reader.Read()) return null;
            var value = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            finished = true;
            return value;
        }
        catch (JsonException) { return Stop(); }
    }

    private string? Stop()
    {
        finished = true;
        return null;
    }
}
