// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text;
using System.Text.RegularExpressions;

namespace Aegis.Application.Chat;

public sealed record ConversationSearchHit(Guid ConversationId, Guid? MessageId, string Title, bool IsPrimary, string? Role,
    DateTimeOffset CreatedAt, string Snippet, int[][] Marks);

public sealed record ConversationSearchResult(IReadOnlyList<ConversationSearchHit> Hits, bool More);

/// <summary>The search took longer than the limit; the caller says so instead of waiting.</summary>
public sealed class ConversationSearchTimeoutException : Exception;

public interface IConversationSearch
{
    /// <param name="all">True: every term must be found (search field). False: one is enough (tool).</param>
    Task<ConversationSearchResult> SearchAsync(IReadOnlyList<string> terms, bool all, int limit, Guid? excludeMessageId, CancellationToken cancellationToken = default);
}

/// <summary>Text rules shared by the database query and the snippet: one character in, one character out, so positions stay valid.</summary>
public static class ConversationSearchText
{
    public const int MaxTerms = 5, MinTermLength = 2, MaxTermLength = 40, SnippetLength = 160;
    private const string Accented = "áàâãäéèêëíìîïóòôõöúùûüçñ";
    private const string Plain = "aaaaaeeeeiiiiooooouuuucn";
    public static readonly string From = "ABCDEFGHIJKLMNOPQRSTUVWXYZ" + Accented + Accented.ToUpperInvariant();
    public static readonly string To = "abcdefghijklmnopqrstuvwxyz" + Plain + Plain;

    public static string Fold(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var at = From.IndexOf(chars[i]);
            if (at >= 0) chars[i] = To[at];
        }
        return new string(chars);
    }

    /// <summary>Folded terms: letters, digits, spaces and hyphens only, 2 to 40 characters, at most 5, a final "s" dropped from long words.</summary>
    public static List<string> Terms(IEnumerable<string?> raw)
    {
        var terms = new List<string>();
        foreach (var item in raw)
        {
            var cleaned = new string(Fold(item ?? "").Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-').ToArray()).Trim();
            if (cleaned.Length is < MinTermLength or > MaxTermLength) continue;
            if (cleaned.Length > 4 && cleaned[^1] == 's') cleaned = cleaned[..^1];
            if (!terms.Contains(cleaned) && terms.Count < MaxTerms) terms.Add(cleaned);
        }
        return terms;
    }

    /// <summary>PostgreSQL regular expression: every letter accepts its accented and capital forms (the database does not fold),
    /// a word start is required, and a word end as well for terms up to 3 letters.</summary>
    public static string Pattern(string term)
    {
        var body = string.Concat(term.Select(c => char.IsLetter(c)
            ? "[" + c + string.Concat(From.Where((_, i) => To[i] == c)) + "]"
            : char.IsDigit(c) ? c.ToString() : "\\" + c));
        return term.Length <= 3 ? @"\m" + body + @"\M" : @"\m" + body;
    }

    /// <summary>Index of the first occurrence at a word start (and word end, for short terms), or -1.</summary>
    public static int Find(string folded, string term)
    {
        var whole = term.Length <= 3;
        for (var at = folded.IndexOf(term, StringComparison.Ordinal); at >= 0; at = folded.IndexOf(term, at + 1, StringComparison.Ordinal))
        {
            var end = at + term.Length;
            if ((at == 0 || !char.IsLetterOrDigit(folded[at - 1])) && (!whole || end == folded.Length || !char.IsLetterOrDigit(folded[end])))
                return at;
        }
        return -1;
    }

    /// <summary>About 160 characters around the first match, plus the highlighted [start, length] ranges inside that text.</summary>
    public static (string Snippet, int[][] Marks) Snippet(string content, IReadOnlyList<string> terms)
    {
        var folded = Fold(content);
        var spans = terms.Select(t => (Start: Find(folded, t), t.Length)).Where(x => x.Start >= 0).ToList();
        spans.Sort();
        var first = spans.Count > 0 ? spans[0].Start : 0;
        var start = Math.Max(0, Math.Min(first - SnippetLength / 3, content.Length - SnippetLength));
        var length = Math.Min(SnippetLength, content.Length - start);
        var marks = spans.Where(s => s.Start >= start && s.Start + s.Length <= start + length).Select(s => new[] { s.Start - start, s.Length }).ToArray();
        return (content.Substring(start, length), marks);
    }
}
