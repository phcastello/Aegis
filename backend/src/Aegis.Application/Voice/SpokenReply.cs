// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.RegularExpressions;

namespace Aegis.Application.Voice;

/// <summary>Direct voice reply: only the text the model writes inside &lt;fala&gt;…&lt;/fala&gt; is spoken.</summary>
public static class SpokenReply
{
    public const string OpenTag = "<fala>";
    public const string CloseTag = "</fala>";
    public const string Guidance =
        "Formato da fala: escreva a resposta final dentro de <fala>…</fala>, em texto corrido. O que está dentro de <fala> é dito em voz alta, frase a frase, assim que cada frase termina; nada fora de <fala> é dito. " +
        "Abra <fala> para a resposta final, depois de concluir as ferramentas necessárias, e também para a única frase de intenção antes de um trabalho demorado; quando não precisar de ferramenta, comece direto por <fala>, sem escrever nada antes. " +
        "Depois de fechar </fala>, escreva <continua/> somente quando esperar uma resposta do proprietário; caso contrário, não escreva mais nada.";

    private static readonly Regex SpokenBlock = new("<fala>(.*?)(?:</fala>|\\z)", RegexOptions.Singleline);
    private static readonly Regex AnyTag = new("</?fala>|<continua\\s*/?>");
    private static readonly Regex Spaces = new(@"\s+");

    /// <summary>True when the reply asks to keep listening: the mark after the last spoken block, or inside it when the model misplaces it.</summary>
    public static bool Continues(string text) =>
        text[(text.LastIndexOf(OpenTag, StringComparison.Ordinal) + 1)..].Contains("<continua", StringComparison.Ordinal);

    /// <summary>Text to speak or persist from a whole reply: the tagged parts when there are tags, else the text.</summary>
    public static string Strip(string text)
    {
        var matches = SpokenBlock.Matches(text);
        var body = matches.Count > 0 ? string.Join(" ", matches.Select(match => match.Groups[1].Value)) : text;
        return Spaces.Replace(AnyTag.Replace(body, ""), " ").Trim();
    }
}

/// <summary>Turns the streamed text of one model round into speech units. One instance per round.</summary>
public sealed class SpokenReplyReader
{
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    { "sr", "sra", "srta", "dr", "dra", "prof", "profa", "av" };
    private static readonly char[] ClosingMarks = ['"', '”', '\'', ')', '»'];
    private static readonly Regex Mark = new(@"<continua\s*/?>");
    private static readonly Regex Spaces = new(@"\s+");

    private string pending = "";
    private bool speaking;
    private bool finished;

    public bool Opened { get; private set; }

    public IReadOnlyList<string> Append(string delta)
    {
        var units = new List<string>();
        if (finished) return units;
        pending += delta;
        while (true)
        {
            if (!speaking)
            {
                var open = pending.IndexOf(SpokenReply.OpenTag, StringComparison.Ordinal);
                if (open < 0)
                {
                    // Keep only what could be the start of the open tag.
                    pending = pending[Math.Max(0, pending.Length - (SpokenReply.OpenTag.Length - 1))..];
                    return units;
                }
                pending = pending[(open + SpokenReply.OpenTag.Length)..];
                speaking = Opened = true;
            }

            var close = pending.IndexOf(SpokenReply.CloseTag, StringComparison.Ordinal);
            if (close >= 0)
            {
                units.AddRange(Cut(pending[..close], final: true).Units);
                pending = pending[(close + SpokenReply.CloseTag.Length)..];
                speaking = false;
                continue;
            }

            var hold = PartialCloseTag(pending);
            var safe = pending.Length - hold;
            var cut = Cut(pending[..safe], final: false);
            units.AddRange(cut.Units);
            pending = cut.Remaining + pending[safe..];
            return units;
        }
    }

    public IReadOnlyList<string> Complete()
    {
        if (finished) return [];
        finished = true;
        if (!speaking) return [];
        return Cut(pending[..(pending.Length - PartialCloseTag(pending))], final: true).Units;
    }

    /// <summary>Length of the end of the text that could be the beginning of the close tag.</summary>
    private static int PartialCloseTag(string text)
    {
        for (var length = Math.Min(SpokenReply.CloseTag.Length - 1, text.Length); length > 0; length--)
            if (text.EndsWith(SpokenReply.CloseTag[..length], StringComparison.Ordinal)) return length;
        return 0;
    }

    private static (List<string> Units, string Remaining) Cut(string text, bool final)
    {
        var units = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('.' or '!' or '?' or '…')) continue;
            var end = i + 1;
            while (end < text.Length && Array.IndexOf(ClosingMarks, text[end]) >= 0) end++;
            bool boundary;
            if (end == text.Length)
            {
                if (!final) break;
                boundary = true;
            }
            else
            {
                var next = end;
                while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
                if (next == end) boundary = false;
                else if (next == text.Length)
                {
                    if (!final) break;
                    boundary = true;
                }
                else boundary = !char.IsLower(text[next]) && !(text[i] == '.' && IsAbbreviation(text, i));
            }
            if (!boundary) continue;
            units.AddRange(Clean(text[start..end]));
            start = end;
            i = end - 1;
        }
        if (!final) return (units, text[start..]);
        units.AddRange(Clean(text[start..]));
        return (units, "");
    }

    /// <summary>A dot after an abbreviation or a lone initial ("Dr.", "J.") does not end a sentence.</summary>
    private static bool IsAbbreviation(string text, int dot)
    {
        var start = dot;
        while (start > 0 && char.IsLetter(text[start - 1])) start--;
        var word = text[start..dot];
        return word.Length == 1 || Abbreviations.Contains(word);
    }

    private static IEnumerable<string> Clean(string text)
    {
        // A misplaced keep-listening mark inside the block is never spoken.
        var collapsed = Spaces.Replace(Mark.Replace(text, ""), " ").Trim();
        return collapsed.Length == 0 ? [] : FinalSpeechSegments.SplitText(collapsed);
    }
}
