// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Aegis.Domain.Entities;

// One line of a task with several things to do ("Dar sachê pras gatas"). Stored as ItemsJson on the task and on its series.
public sealed record ReminderItem(string Text, bool Done);

public static class ReminderItems
{
    public const int MaxItems = 20, MaxLength = 80, MaxShoppingItems = 60;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<ReminderItem> Parse(string? json) =>
        string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<ReminderItem>>(json, Json) ?? [];
    public static string? Serialize(IReadOnlyList<ReminderItem> items) => items.Count == 0 ? null : JsonSerializer.Serialize(items, Json);

    // 1 to 20 texts of 1 to 80 characters; an empty list removes the items.
    public static List<string> Validate(IEnumerable<string> texts, int max = MaxItems)
    {
        var list = texts.Select(t => t?.Trim() ?? "").ToList();
        if (list.Count > max || list.Any(t => t.Length is < 1 or > MaxLength))
            throw new ArgumentException($"Use até {max} itens, de 1 a 80 caracteres cada.");
        return list;
    }

    // Unchanged texts keep their mark; a repeated text reuses one old mark at a time.
    public static List<ReminderItem> Replace(IReadOnlyList<ReminderItem> old, IEnumerable<string> texts, int max = MaxItems)
    {
        var pool = old.ToList();
        return Validate(texts, max).Select(t =>
        {
            var at = pool.FindIndex(o => o.Text == t); var done = at >= 0 && pool[at].Done; if (at >= 0) pool.RemoveAt(at);
            return new ReminderItem(t, done);
        }).ToList();
    }

    // The spoken and written text: the title alone, or the title and what is still missing ("Tarefas de casa: estender as roupas e dar uma geral").
    public static string Announcement(string text, IReadOnlyList<ReminderItem> items)
    {
        var pending = items.Where(i => !i.Done).Select(i => i.Text).ToList();
        if (pending.Count == 0) return text;
        var list = pending.Count == 1 ? pending[0] : string.Join(", ", pending.Take(pending.Count - 1)) + " e " + pending[^1];
        return $"{text}: {list}";
    }

    // Case, accents and extra spaces do not make two items different ("Café" is "cafe").
    public static string Normalize(string text)
    {
        var d = text.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in d) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        return string.Join(' ', sb.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    // Stored text is read back to the model and shown on screen: one line, no control characters.
    public static string Clean(string? text) => string.Join(' ', new string((text ?? "").Where(c => !char.IsControl(c) || char.IsWhiteSpace(c)).ToArray()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // The same text, else the one item that contains it ("leite" finds "2 leites"); -1 when none or when it is ambiguous.
    public static int Find(IReadOnlyList<ReminderItem> items, string text, bool exactOnly = false)
    {
        var q = Normalize(text);
        if (q.Length == 0) return -1;
        var exact = items.Select((i, n) => (n, k: Normalize(i.Text))).Where(x => x.k == q).Select(x => x.n).FirstOrDefault(-1);
        if (exact >= 0 || exactOnly) return exact;
        var near = items.Select((i, n) => (n, k: Normalize(i.Text))).Where(x => x.k.Contains(q, StringComparison.Ordinal)).Select(x => x.n).ToList();
        return near.Count == 1 ? near[0] : -1;
    }
}
