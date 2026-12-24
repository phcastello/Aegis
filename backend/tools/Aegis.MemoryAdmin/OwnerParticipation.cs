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
        { "em", "no", "na", "nos", "nas", "desde", "durante", "ate", "ao", "aos", "por", "entre", "apos", "antes", "depois", "para", "segundo", "naquele", "naquela" };
    // Words that may fill a frame written without a comma ("Em junho de 2026 <owner> ...").
    private static readonly HashSet<string> TimeWords = new(StringComparer.Ordinal)
    {
        "janeiro", "fevereiro", "marco", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro", "novembro", "dezembro",
        "de", "do", "da", "e", "a", "o", "ano", "mes", "fim", "final", "comeco", "inicio", "meados", "virada",
    };
    private static readonly HashSet<string> Links = new(StringComparer.Ordinal)
        { "em", "no", "na", "nos", "nas", "durante", "depois", "antes", "quando", "ao", "por", "para", "com", "se", "desde", "ate", "entre" };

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
        // "<owner> se descreveu como ...": he speaks of himself.
        if (Fold(words[at]) == "se" && at + 1 < words.Count) return new(OwnerLink.Linked, Subject);
        var verb = words[at];
        if (Auxiliaries.Contains(Fold(verb)) && at + 1 < words.Count && Telling.Contains(Fold(words[at + 1]))) { at++; verb = words[at]; }
        if (!Telling.Contains(Fold(verb)))
            return IsOpenWord(verb) ? new(OwnerLink.Linked, Subject) : new(OwnerLink.Undetermined, null);

        var that = at + 1;
        while (that + 1 < words.Count && SmallAdverbs.Contains(Fold(words[that]))) that++;
        // "disse detestar", "relatou ter gastado": the infinitive has the same subject.
        if (that < words.Count && IsOpenWord(words[that]) && Fold(words[that]) is { Length: > 2 } after && (after.EndsWith('r') || after is "te-lo" or "te-la"))
            return new(OwnerLink.Linked, Subject);
        if (that + 1 >= words.Count || Fold(words[that]) != "que") return new(OwnerLink.Undetermined, null);
        var rest = words.Skip(that + 1).ToList();

        var restText = " " + Fold(string.Join(' ', rest)) + " ";

        var first = Fold(rest[0]);
        if (first == "ele" || (first == "os" && rest.Count > 1 && Fold(rest[1]) == "dois")) return new(OwnerLink.Linked, Subject);
        while (rest.Count > 1 && SmallAdverbs.Contains(first)) { rest.RemoveAt(0); first = Fold(rest[0]); }
        // A verb straight after "que" ("contou que jogava") has him as subject, whoever else the rest names.
        if (IsOpenWord(rest[0]) && !Links.Contains(first)) return new(OwnerLink.Linked, Subject);
        if (OtherPersonMarkers.Any(m => restText.Contains(m, StringComparison.Ordinal))) return new(OwnerLink.Undetermined, null);
        if (Links.Contains(first)) return new(OwnerLink.Undetermined, null);
        // Another subject: a determiner or a capitalised name, read from the original casing.
        if (Determiners.Contains(first) || char.IsUpper(rest[0][0])) return new(OwnerLink.NotLinked, null);
        return new(OwnerLink.Linked, Subject); // a verb straight after "que", e.g. "contou que jogava"
    }

    // Drops what comes before the subject in the first sentence ("Em março de 2025, ao planejar a viagem, ") when it cannot hold another subject.
    private static string StripFrame(string text, string ownerName)
    {
        var at = text.IndexOf(ownerName, StringComparison.OrdinalIgnoreCase);
        if (at <= 0) return text;
        var head = text[..at];
        if (head.Contains(". ", StringComparison.Ordinal)) return text;
        var words = Words(head).Select(Fold).ToList();
        if (words.Count == 0 || !FrameStarts.Contains(words[0])) return text;
        var closed = head.TrimEnd().EndsWith(',') || words.Skip(1).All(w => TimeWords.Contains(w) || w.All(char.IsDigit));
        return closed ? text[at..] : text;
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
