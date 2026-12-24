// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Globalization;
using System.Text;

namespace Aegis.MemoryAdmin;

public enum OwnerLink { Linked, NotLinked, Undetermined }

public sealed record OwnerDecision(OwnerLink Link, string? Role);

// Decides whether the owner takes part in a claim. The teller is never a participant; a name in the text proves nothing.
public static class OwnerParticipation
{
    // shortcut: small verb list in its usual forms, not a morphological analyser; a new verb of telling needs a line here.
    private static readonly HashSet<string> Telling = new(StringComparer.Ordinal)
    {
        "conta", "contou", "contava", "contaram", "contam", "contei",
        "diz", "disse", "disseram", "dizia",
        "relata", "relatou", "explica", "explicou", "informa", "informou",
        "descreve", "descreveu", "comenta", "comentou", "esclarece", "esclareceu",
        "identifica", "identificou", "menciona", "mencionou", "lembra", "lembrou",
        "afirma", "afirmou", "declara", "declarou", "pergunta", "perguntou",
        // participles and infinitives, for compound tenses ("tinha contado", "vai dizer")
        "contado", "dito", "relatado", "explicado", "informado", "descrito", "comentado", "esclarecido", "identificado",
        "mencionado", "lembrado", "afirmado", "declarado", "perguntado",
        "contar", "dizer", "relatar", "explicar", "informar", "descrever", "comentar", "esclarecer", "identificar",
        "mencionar", "lembrar", "afirmar", "declarar", "perguntar",
    };

    // Auxiliaries that carry the tense in front of a participle or infinitive; negation and similar small adverbs are skipped.
    private static readonly HashSet<string> Auxiliaries = new(StringComparer.Ordinal)
    {
        "tinha", "tinham", "tem", "havia", "haviam", "ha", "teria", "tenha", "vinha", "vem", "vai", "foi", "queria", "quer",
        "costuma", "costumava", "pode", "podia", "deve", "devia", "estava", "esta",
    };

    private static readonly HashSet<string> SmallAdverbs = new(StringComparer.Ordinal)
        { "nao", "ja", "tambem", "sempre", "nunca", "ainda", "apenas", "so" };

    // A leading frame ("Em março de 2025, ...") before the subject.
    private static readonly HashSet<string> FrameStarts = new(StringComparer.Ordinal)
        { "em", "no", "na", "nos", "nas", "desde", "durante", "ate", "ao", "aos", "por" };

    private static readonly HashSet<string> Determiners = new(StringComparer.Ordinal)
    {
        "o", "a", "os", "as", "um", "uma", "uns", "umas", "meu", "minha", "seu", "sua",
        "esse", "essa", "este", "esta", "isso", "aquele", "aquela", "nosso", "nossa",
        "do", "da", "dos", "das", "no", "na", "de", "em",
    };

    // Possessive or dative markers that tie the rest of a sentence to someone else's life: undetermined, never linked.
    private static readonly string[] OtherPersonMarkers = { " com ele", " dele", " o ajudou", " seu ", " sua " };

    private const string Subject = "sujeito";

    public static OwnerDecision Decide(string ownerName, string text, string? relationRole, int otherParticipants, bool firstPerson)
    {
        // a: a relation of this claim has the owner at one end.
        if (relationRole is not null) return new(OwnerLink.Linked, relationRole);

        var foldedText = Fold(text);
        // b: nothing else in the claim and the owner is in it: a purely personal memory.
        if (otherParticipants == 0 && (firstPerson || foldedText.Contains(Fold(ownerName), StringComparison.Ordinal)))
            return new(OwnerLink.Linked, Subject);

        // c: the sentence starts with "<owner> <verb>".
        var words = Words(StripFrame(text, ownerName));
        var ownerWords = Words(ownerName);
        if (words.Count <= ownerWords.Count) return new(OwnerLink.Undetermined, null);
        for (var i = 0; i < ownerWords.Count; i++)
            if (Fold(words[i]) != Fold(ownerWords[i])) return new(OwnerLink.Undetermined, null);

        var at = ownerWords.Count;
        // "<owner> e X ...": the owner takes part with someone else.
        if (Fold(words[at]) == "e") return new(OwnerLink.Linked, Subject);
        while (at + 1 < words.Count && SmallAdverbs.Contains(Fold(words[at]))) at++;
        var verb = words[at];
        if (Auxiliaries.Contains(Fold(verb)) && at + 1 < words.Count && Telling.Contains(Fold(words[at + 1]))) { at++; verb = words[at]; }
        if (!Telling.Contains(Fold(verb)))
            return IsOpenWord(verb) ? new(OwnerLink.Linked, Subject) : new(OwnerLink.Undetermined, null);

        var that = at + 1;
        if (that + 1 >= words.Count || Fold(words[that]) != "que") return new(OwnerLink.Undetermined, null);
        var rest = words.Skip(that + 1).ToList();

        var restText = " " + Fold(string.Join(' ', rest)) + " ";
        if (OtherPersonMarkers.Any(m => restText.Contains(m, StringComparison.Ordinal))) return new(OwnerLink.Undetermined, null);

        var first = Fold(rest[0]);
        if (first == "ele" || (first == "os" && rest.Count > 1 && Fold(rest[1]) == "dois")) return new(OwnerLink.Linked, Subject);
        // Another subject: a determiner or a capitalised name, read from the original casing.
        if (Determiners.Contains(first) || char.IsUpper(rest[0][0])) return new(OwnerLink.NotLinked, null);
        return new(OwnerLink.Linked, Subject); // a verb straight after "que", e.g. "contou que jogava"
    }

    // Drops "Em março de 2025," when it comes before the subject and does not name the owner.
    private static string StripFrame(string text, string ownerName)
    {
        var comma = text.IndexOf(',');
        if (comma <= 0) return text;
        var head = Words(text[..comma]);
        if (head.Count == 0 || !FrameStarts.Contains(Fold(head[0])) || Fold(text[..comma]).Contains(Fold(ownerName), StringComparison.Ordinal))
            return text;
        return text[(comma + 1)..];
    }

    private static bool IsOpenWord(string word) =>
        word.Length > 0 && !char.IsUpper(word[0]) && !Determiners.Contains(Fold(word));

    private static List<string> Words(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim(',', '.', ';', ':', '!', '?', '"')).Where(w => w.Length > 0).ToList();

    private static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }
}
