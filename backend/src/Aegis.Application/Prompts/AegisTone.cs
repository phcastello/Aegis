using System.Text.RegularExpressions;

namespace Aegis.Application.Prompts;

public static partial class AegisTone
{
    public const string NeutralStyle =
        "Use tom neutro, reservado e sem emoção. Escreva com naturalidade e pontuação sóbria. " +
        "Evite empolgação, felicidade, decepção, sarcasmo, elogios, interjeições, exclamações e emojis.";

    // Guard authored openings against common attention calls and celebrations. Quoted user text is handled separately.
    public static bool HasEmotiveOpening(string text) => EmotiveOpening().IsMatch(text);

    public static string NormalizeAnnouncementPunctuation(string text) => ExclamatoryPunctuation().Replace(text, ".");

    [GeneratedRegex(@"^\s*(?:(?:ei|eita|oba|uau|nossa|opa|olha|olhe|parab[ée]ns|ótimo|excelente|maravilha)(?=\s*[,!.:]|\s+(?:só|o\s+que)\b)|(?:boas? notícias?|que (?:ótima|boa) notícia|fiquei feliz|estou animad[ao])\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmotiveOpening();

    [GeneratedRegex(@"[?？]?[!！][.!！?？…]*(?=\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ExclamatoryPunctuation();
}
