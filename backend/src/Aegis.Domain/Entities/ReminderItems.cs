// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;

namespace Aegis.Domain.Entities;

// One line of a task with several things to do ("Dar sachê pras gatas"). Stored as ItemsJson on the task and on its series.
public sealed record ReminderItem(string Text, bool Done);

public static class ReminderItems
{
    public const int MaxItems = 20, MaxLength = 80;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<ReminderItem> Parse(string? json) =>
        string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<ReminderItem>>(json, Json) ?? [];
    public static string? Serialize(IReadOnlyList<ReminderItem> items) => items.Count == 0 ? null : JsonSerializer.Serialize(items, Json);

    // 1 to 20 texts of 1 to 80 characters; an empty list removes the items.
    public static List<string> Validate(IEnumerable<string> texts)
    {
        var list = texts.Select(t => t?.Trim() ?? "").ToList();
        if (list.Count > MaxItems || list.Any(t => t.Length is < 1 or > MaxLength))
            throw new ArgumentException("Use até 20 itens, de 1 a 80 caracteres cada.");
        return list;
    }

    // Unchanged texts keep their mark; a repeated text reuses one old mark at a time.
    public static List<ReminderItem> Replace(IReadOnlyList<ReminderItem> old, IEnumerable<string> texts)
    {
        var pool = old.ToList();
        return Validate(texts).Select(t =>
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
}
