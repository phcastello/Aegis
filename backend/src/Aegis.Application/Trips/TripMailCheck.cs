// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Aegis.Application.Trips;

// Proof that a fact is written in the e-mail: the model may only copy, never complete. Pure, no model, no cost.
public static class TripMailCheck
{
    private static readonly string[][] MonthNames =
    [
        ["janeiro", "january", "jan"], ["fevereiro", "february", "fev", "feb"], ["marco", "march", "mar"], ["abril", "april", "abr", "apr"],
        ["maio", "may", "mai"], ["junho", "june", "jun"], ["julho", "july", "jul"], ["agosto", "august", "ago", "aug"],
        ["setembro", "september", "set", "sep"], ["outubro", "october", "out", "oct"], ["novembro", "november", "nov"], ["dezembro", "december", "dez", "dec"]
    ];
    private const RegexOptions Opt = RegexOptions.CultureInvariant;

    // Lowercase, no accents, spaces collapsed.
    public static string Normalize(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        return Regex.Replace(sb.ToString(), @"\s+", " ", Opt).Trim();
    }
    private static string Tight(string text) => Normalize(text).Replace(" ", "");
    public static bool Contains(string mail, string fragment) => fragment.Trim().Length > 0 && Tight(mail).Contains(Tight(fragment), StringComparison.Ordinal);

    // Returns the "confira" note (or null). Throws ArgumentException naming the field that is not in the e-mail.
    public static string? Verify(string mail, string? code, string? place, string? details, string? start, string? startQuote, string? end, string? endQuote)
    {
        if (code is not null && !Contains(mail, code)) throw new ArgumentException("O código não está escrito no e-mail. Copie-o como está ou omita.");
        if (place is not null && !Contains(mail, place)) throw new ArgumentException("O endereço ou lugar não está escrito no e-mail. Copie-o como está ou omita.");
        if (details is not null && Regex.Matches(details, @"\d+", Opt).Any(m => !Regex.IsMatch(Tight(mail), "(?<!\\d)" + m.Value + "(?!\\d)", Opt)))
            throw new ArgumentException("Um número de details não está no e-mail. Copie como está ou omita.");
        var a = Moment(mail, start, startQuote, "start"); var b = Moment(mail, end, endQuote, "end");
        return a ?? b;
    }

    private static string? Moment(string mail, string? local, string? quote, string name)
    {
        if (local is null) return null;
        if (quote is null) throw new ArgumentException($"Falta {name}Quote: o trecho do e-mail com o dia, o mês e a hora.");
        if (quote.Length > 300 || !Contains(mail, quote)) throw new ArgumentException($"{name}Quote não está escrito no e-mail (até 300 caracteres, copiado como está).");
        var when = DateTime.ParseExact(local, local.Length == 10 ? "yyyy-MM-dd" : "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
        var text = Normalize(quote);
        if (local.Length == 16)
        {
            text = StripTimes(text, out var times);
            if (!times.Contains((when.Hour, when.Minute))) throw new ArgumentException($"A hora de {name} não aparece em {name}Quote.");
        }
        // A year written in the quote must be the year of the moment: an old booking is not the same trip a year later.
        var years = Regex.Matches(text, @"(?<!\d)20\d{2}(?!\d)", Opt).Select(m => int.Parse(m.Value)).ToList();
        if (years.Count > 0 && !years.Contains(when.Year)) throw new ArgumentException($"O ano de {name} não é o que está em {name}Quote.");
        var named = MonthNames[when.Month - 1].Any(n => Regex.IsMatch(text, @"(?<![a-z])" + n + @"(?![a-z])", Opt));
        if (named)
        {
            if (!Regex.IsMatch(text, @"(?<!\d)0?" + when.Day + @"(?!\d)", Opt)) throw new ArgumentException($"O dia de {name} não aparece em {name}Quote.");
            return null;
        }
        var iso = Regex.IsMatch(text, @"(?<!\d)\d{4}-0?" + when.Month + "-0?" + when.Day + @"(?!\d)", Opt);
        var pair = Regex.Matches(text, @"(?<!\d)(\d{1,2})[/.\-](\d{1,2})(?![\d])", Opt).Select(m => (A: int.Parse(m.Groups[1].Value), B: int.Parse(m.Groups[2].Value)));
        var dayFirst = pair.Any(p => p.A == when.Day && p.B == when.Month); var monthFirst = pair.Any(p => p.A == when.Month && p.B == when.Day);
        if (!iso && !dayFirst && !monthFirst) throw new ArgumentException($"O dia e o mês de {name} não aparecem em {name}Quote.");
        return !iso && when.Day <= 12 && when.Month <= 12 && when.Day != when.Month ? "dia e mês" : null;
    }

    // 8h40, 08:40, 15h, 8:40 pm, 8 pm. The text comes back without them, so an hour is never taken for a day.
    private static string StripTimes(string text, out HashSet<(int, int)> times)
    {
        var found = new HashSet<(int, int)>();
        string Take(string t, string pattern) => Regex.Replace(t, pattern, m =>
        {
            var h = int.Parse(m.Groups[1].Value); var min = m.Groups[2].Success && m.Groups[2].Value != "" ? int.Parse(m.Groups[2].Value) : 0;
            var mer = m.Groups[3].Success ? m.Groups[3].Value : "";
            if (mer != "") h = h % 12 + (mer == "p" ? 12 : 0);
            if (h < 24 && min < 60) found.Add((h, min));
            return " ";
        }, Opt);
        text = Take(text, @"(?<!\d)(\d{1,2}):(\d{2})\s*(?:([ap])\.?m\b\.?)?");
        text = Take(text, @"(?<!\d)(\d{1,2})h(\d{2})?(?![a-z])()");
        text = Take(text, @"(?<!\d)(\d{1,2})()\s*([ap])\.?m\b\.?");
        times = found; return text;
    }
}
