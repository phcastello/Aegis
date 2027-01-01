// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Models;

/// <summary>Public list prices, US$ per million tokens. An estimate: it ignores discounts, taxes and price changes after the date below.
/// Source: https://platform.claude.com/docs/en/about-claude/pricing (read 2026-12-31). Web search: US$ 10 per 1000 searches.
/// A model that matches no prefix has no price: its tokens are still counted, its cost is unknown.</summary>
public static class ModelPricing
{
    public sealed record Rate(decimal Input, decimal Write5m, decimal Write1h, decimal Read, decimal Output);

    // The longest matching prefix wins. Sonnet 5.5 is billed as Sonnet 5.6 (checked against the 2026-12-16..30 measurement).
    private static readonly (string Prefix, Rate Rate)[] Rates =
    [
        ("claude-sonnet-5", new(2m, 2.5m, 4m, 0.10m, 10m)),
        ("claude-opus-5-6", new(4m, 5m, 8m, 0.20m, 20m)),
        ("claude-haiku-5-5", new(0.10m, 0.125m, 0.20m, 0.01m, 0.50m)),
    ];

    private const decimal SearchPrice = 10m / 1000m;

    public static Rate? Find(string? model) => model is null ? null :
        Rates.Where(item => model.StartsWith(item.Prefix, StringComparison.Ordinal)).OrderByDescending(item => item.Prefix.Length)
            .Select(item => item.Rate).FirstOrDefault();

    /// <summary>US$ for one row, or null when the model has no price.</summary>
    public static decimal? Cost(string? model, long input, long read, long write5m, long write1h, long output, long searches)
    {
        if (Find(model) is not { } rate) return null;
        return (input * rate.Input + read * rate.Read + write5m * rate.Write5m + write1h * rate.Write1h + output * rate.Output) / 1_000_000m
            + searches * SearchPrice;
    }
}
