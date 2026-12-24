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
    };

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
        var words = Words(text);
        var ownerWords = Words(ownerName);
        if (words.Count <= ownerWords.Count) return new(OwnerLink.Undetermined, null);
        for (var i = 0; i < ownerWords.Count; i++)
            if (Fold(words[i]) != Fold(ownerWords[i])) return new(OwnerLink.Undetermined, null);

        var verb = words[ownerWords.Count];
        if (!Telling.Contains(Fold(verb)))
            return IsOpenWord(verb) ? new(OwnerLink.Linked, Subject) : new(OwnerLink.Undetermined, null);

        var that = ownerWords.Count + 1;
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
