// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Text;
using Humanizer;

namespace Aegis.Infrastructure.Voice;

internal static class PortugueseCardinal
{
    internal const long Maximum = 999_999_999_999_999;
    private static readonly CultureInfo BrazilianPortuguese = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly (long Size, string Singular, string Plural)[] Scales =
    [
        (1_000_000_000_000, "trilhão", "trilhões"),
        (1_000_000_000, "bilhão", "bilhões"),
        (1_000_000, "milhão", "milhões"),
        (1_000, "mil", "mil"),
        (1, "", "")
    ];

    internal static string Format(long value, bool feminine = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Maximum);
        if (value == 0) return "zero";

        var result = new StringBuilder();
        foreach (var (size, singular, plural) in Scales)
        {
            int group = (int)(value / size);
            value %= size;
            if (group == 0) continue;

            if (result.Length > 0)
            {
                bool joinWithAnd = value == 0 && (group < 100 || group % 100 == 0);
                result.Append(joinWithAnd ? " e " : " ");
            }

            if (size == 1_000 && group == 1)
            {
                result.Append("mil");
                continue;
            }

            // Thousands and units agree with the currency. Larger scales are masculine nouns.
            var gender = feminine && size <= 1_000 ? GrammaticalGender.Feminine : GrammaticalGender.Masculine;
            result.Append(group.ToWords(gender, BrazilianPortuguese));
            if (size > 1) result.Append(' ').Append(group == 1 ? singular : plural);
        }
        return result.ToString();
    }
}
