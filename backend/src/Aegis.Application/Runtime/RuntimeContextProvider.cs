// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Runtime;

public sealed class RuntimeContextProvider(TimeProvider? clock = null) : IRuntimeContextProvider
{
    public const string ReferenceTimeZoneId = "America/Sao_Paulo";
    internal static readonly TimeZoneInfo BrasiliaTimeZone = ResolveBrasiliaTimeZone();

    public Task<string> GetRuntimeContextAsync(CancellationToken cancellationToken = default)
    {
        var utcNow = (clock ?? TimeProvider.System).GetUtcNow();
        var brasiliaNow = TimeZoneInfo.ConvertTime(utcNow, BrasiliaTimeZone);

        var context = $"""
            Operational context, for background only:
            I am currently available through chat.
            Current Brasilia timestamp: {brasiliaNow:O}
            Current UTC timestamp: {utcNow:O}
            Reference timezone for date/time questions: {BrasiliaTimeZone.Id}
            If the conversation requires another timezone, convert from the Brasilia reference time.
            Use operational details only when directly relevant.
            Do not announce status or implementation details by default.
            """;

        return Task.FromResult(context);
    }

    // Only when the device is somewhere whose clock differs from Brasilia right now; otherwise the prompt stays as it was.
    // An unknown or malformed zone id is ignored, and the id is only ever echoed after the host resolved it.
    public static string? DeviceZoneNote(string? zoneId, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(zoneId) || zoneId.Length > 64) return null;
        var zone = TryFindTimeZone(zoneId.Trim());
        if (zone is null || zone.GetUtcOffset(utcNow) == BrasiliaTimeZone.GetUtcOffset(utcNow)) return null;
        return $"O aparelho dele está em {zone.Id}; lá são {TimeZoneInfo.ConvertTime(utcNow, zone):yyyy-MM-dd HH:mm}. Use essa hora para os pedidos dele e envie timeZoneId nos lembretes.";
    }

    private static TimeZoneInfo ResolveBrasiliaTimeZone()
    {
        return TryFindTimeZone(ReferenceTimeZoneId)
            ?? TryFindTimeZone("E. South America Standard Time")
            ?? throw new InvalidOperationException("Brasilia timezone could not be resolved on this host.");
    }

    private static TimeZoneInfo? TryFindTimeZone(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }
}
