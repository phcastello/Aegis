// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aegis.Domain.Entities;
namespace Aegis.Application.Memory;

// Names as people write them: whole names and aliases, and the parts of a compound name ("Lia" for "Lia Fernanda").
// A part only makes an entity a candidate; it never says who it is.
public sealed class MemoryNameIndex
{
    // A part shared by more names than this ("projeto", "monitor") tells nothing apart.
    private const int MaxHolders = 6;
    private readonly List<(MemoryEntity Entity, string[] Words, string Name)> names = [];
    private readonly Dictionary<string, List<int>> byFirst = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<Guid>> holders = new(StringComparer.Ordinal);

    public MemoryNameIndex(IReadOnlyList<(MemoryEntity Entity, string Name)> source)
    {
        foreach (var (entity, name) in source)
        {
            var words = Words(name);
            if (words.Count == 0) continue;
            var folded = words.Select(x => x.Text).ToArray();
            if (!byFirst.TryGetValue(folded[0], out var list)) byFirst[folded[0]] = list = [];
            list.Add(names.Count);
            names.Add((entity, folded, name));
            foreach (var word in words.Where(x => x.Capital && x.Text.Length >= 3))
            {
                if (!holders.TryGetValue(word.Text, out var set)) holders[word.Text] = set = [];
                set.Add(entity.Id);
            }
        }
        Entities = names.Select(x => x.Entity).DistinctBy(x => x.Id).ToDictionary(x => x.Id);
    }

    public IReadOnlyDictionary<Guid, MemoryEntity> Entities { get; }

    public IEnumerable<string> NamesOf(Guid entityId) => names.Where(x => x.Entity.Id == entityId).Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase);

    public sealed record Word(string Text, int Start, int Length, bool Capital);
    public sealed record Match(IReadOnlyList<Guid> Entities, int First, int Count);

    // Accents, case and punctuation do not tell names apart.
    public static List<Word> Words(string? text)
    {
        var words = new List<Word>();
        if (string.IsNullOrEmpty(text)) return words;
        for (var i = 0; i < text.Length;)
        {
            if (!char.IsLetterOrDigit(text[i])) { i++; continue; }
            var start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || CharUnicodeInfo.GetUnicodeCategory(text[i]) == UnicodeCategory.NonSpacingMark)) i++;
            var plain = new string(text[start..i].Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
            words.Add(new(plain, start, i - start, char.IsUpper(text[start])));
        }
        return words;
    }

    // Whole names, the longest at each position. Homonyms come together.
    public List<Match> Whole(IReadOnlyList<Word> words)
    {
        var found = new List<Match>();
        for (var i = 0; i < words.Count; i++)
        {
            if (!byFirst.TryGetValue(words[i].Text, out var list)) continue;
            var fits = list.Where(n => Fits(names[n].Words, words, i)).ToArray();
            if (fits.Length == 0) continue;
            var length = fits.Max(n => names[n].Words.Length);
            found.Add(new(fits.Where(n => names[n].Words.Length == length).Select(n => names[n].Entity.Id).Distinct().ToArray(), i, length));
            i += length - 1;
        }
        return found;
    }

    // Entities whose compound name has a word of the text that no whole name covers.
    public List<Match> Parts(IReadOnlyList<Word> words)
    {
        var covered = Whole(words).SelectMany(x => Enumerable.Range(x.First, x.Count)).ToHashSet();
        var found = new List<Match>();
        for (var i = 0; i < words.Count; i++)
            if (!covered.Contains(i) && holders.TryGetValue(words[i].Text, out var set) && set.Count <= MaxHolders) found.Add(new(set.ToArray(), i, 1));
        return found.OrderBy(x => x.Entities.Count).ToList();
    }

    // The mention is a whole name of this entity and nobody else carries it, not even inside a longer name.
    public bool Proves(string? mention, Guid entityId)
    {
        var words = Words(mention);
        foreach (var match in Whole(words).Where(x => x.Entities.Contains(entityId)))
        {
            var said = words.Skip(match.First).Take(match.Count).Select(x => x.Text).ToArray();
            if (!names.Any(n => n.Entity.Id != entityId && said.All(n.Words.Contains))) return true;
        }
        return false;
    }

    public bool IsNamePart(string word) => holders.ContainsKey(word);

    private static bool Fits(string[] name, IReadOnlyList<Word> words, int at)
    {
        if (at + name.Length > words.Count) return false;
        for (var k = 0; k < name.Length; k++) if (words[at + k].Text != name[k]) return false;
        return true;
    }
}

// Who a claim is about, as far as its sentence is concerned. Name is null while nobody is known.
public sealed record MemoryClaimTextPerson(string? Name, string? Mention, MemoryParticipantLink Link, string? Kind = null);

// The sentence is never surer than the links: a name appears only for who was identified.
public static class MemoryClaimText
{
    private const string Doubt = " (não confirmado)";

    public static string Reconcile(string text, IReadOnlyList<MemoryClaimTextPerson> people, string message, string recent, string ownerName, MemoryNameIndex names)
    {
        foreach (var person in people.Where(x => x.Mention is not null && x.Name is not null && x.Link != MemoryParticipantLink.Pending))
        {
            // Two people under the same word cannot be told apart in the sentence.
            if (people.Any(o => o.Mention == person.Mention && o.Name != person.Name)) continue;
            text = Quoted(person.Mention!).Replace(text, _ => person.Name + (person.Link == MemoryParticipantLink.Probable ? Doubt : ""));
        }
        var said = MemoryNameIndex.Words(message + " " + ownerName).Select(x => x.Text).ToHashSet(StringComparer.Ordinal);
        foreach (var person in people.Where(x => x.Name is not null && x.Link == MemoryParticipantLink.Resolved))
            foreach (var word in MemoryNameIndex.Words(person.Name)) said.Add(word.Text);
        // A probable person named by the model alone carries the doubt in the sentence.
        foreach (var person in people.Where(x => x.Name is not null && x.Link == MemoryParticipantLink.Probable))
        {
            if (MemoryNameIndex.Words(person.Name).All(x => said.Contains(x.Text))) continue;
            foreach (var word in MemoryNameIndex.Words(person.Name)) said.Add(word.Text);
            var at = text.IndexOf(person.Name!, StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && !text.Contains(person.Name + Doubt, StringComparison.OrdinalIgnoreCase)) text = text.Insert(at + person.Name!.Length, Doubt);
        }
        // A name that this message does not say and no participant explains stands where someone missing from the sentence should be.
        var heard = MemoryNameIndex.Words(recent).Select(x => x.Text).ToHashSet(StringComparer.Ordinal);
        var unsupported = Unsupported(text, said, heard, names);
        // Those names prove nothing: a first name inside one of them is not the person who shares it.
        var rest = unsupported.OrderByDescending(x => x.Start).Aggregate(text, (left, run) => left.Remove(run.Start, run.Length));
        var missing = people.Where(x => x.Mention is not null && !Appears(rest, x)).ToList();
        var swaps = new List<(Run Run, string Stand)>();
        foreach (var run in unsupported)
        {
            // Someone identified takes the place of a name of the same kind only: a city the model spelled out is not a person.
            var person = missing.FirstOrDefault(x => x.Link == MemoryParticipantLink.Pending || run.Kinds.Contains(x.Kind));
            if (person is null) continue;
            missing.Remove(person);
            swaps.Add((run, person.Link == MemoryParticipantLink.Pending || person.Name is null ? $"\"{person.Mention}\""
                : person.Name + (person.Link == MemoryParticipantLink.Probable ? Doubt : "")));
        }
        foreach (var (run, stand) in swaps.OrderByDescending(x => x.Run.Start))
            text = text[..run.Start] + stand + text[(run.Start + run.Length)..];
        return text;
    }

    // Someone identified only afterwards, in a sentence that says neither the name nor the word: the sentence must stand on its own.
    public static string Name(string text, MemoryClaimTextPerson person) =>
        person.Name is null || person.Mention is null || Appears(text, person) ? text
            : $"{text.TrimEnd().TrimEnd('.')} (\"{person.Mention}\": {person.Name}{(person.Link == MemoryParticipantLink.Probable ? Doubt : "")}).";

    private static bool Appears(string text, MemoryClaimTextPerson person)
    {
        if (person.Mention is not null && Quoted(person.Mention).IsMatch(text)) return true;
        if (person.Name is null || person.Link == MemoryParticipantLink.Pending) return false;
        var words = MemoryNameIndex.Words(text).Select(x => x.Text).ToHashSet(StringComparer.Ordinal);
        return MemoryNameIndex.Words(person.Name).Any(x => x.Text.Length >= 3 && words.Contains(x.Text));
    }

    private static Regex Quoted(string mention) => new("[\"“«']" + Regex.Escape(mention.Trim()) + "[\"”»']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private sealed record Run(int Start, int Length, IReadOnlyList<string?> Kinds);

    // Known names first, then other names heard in the conversation. The first word of a sentence counts only when it is part of a known name.
    private static List<Run> Unsupported(string text, HashSet<string> said, HashSet<string> heard, MemoryNameIndex names)
    {
        var words = MemoryNameIndex.Words(text);
        var known = new List<Run>();
        var other = new List<Run>();
        var whole = names.Whole(words).Where(x => Enumerable.Range(x.First, x.Count).Any(i => words[i].Capital)).ToDictionary(x => x.First);
        for (var i = 0; i < words.Count;)
        {
            var count = 1;
            IReadOnlyList<string?> kinds = [];
            var isKnown = whole.TryGetValue(i, out var match);
            if (isKnown)
            {
                count = match!.Count;
                kinds = match.Entities.Select(id => names.Entities[id].EntityType).ToArray();
            }
            else
            {
                if (!words[i].Capital) { i++; continue; }
                while (i + count < words.Count && words[i + count].Capital && !whole.ContainsKey(i + count) && Joined(text, words[i + count - 1], words[i + count])) count++;
                var before = text[..words[i].Start].TrimEnd();
                if (count == 1 && !names.IsNamePart(words[i].Text) && (before.Length == 0 || before[^1] is '.' or '!' or '?')) { i++; continue; }
            }
            if (Enumerable.Range(i, count).Any(k => !said.Contains(words[k].Text)))
            {
                var run = new Run(words[i].Start, words[i + count - 1].Start + words[i + count - 1].Length - words[i].Start, kinds);
                if (isKnown) known.Add(run);
                else if (Enumerable.Range(i, count).All(k => heard.Contains(words[k].Text))) other.Add(run);
            }
            i += count;
        }
        return [.. known, .. other];
    }

    private static bool Joined(string text, MemoryNameIndex.Word left, MemoryNameIndex.Word right) =>
        text[(left.Start + left.Length)..right.Start].All(char.IsWhiteSpace);
}
