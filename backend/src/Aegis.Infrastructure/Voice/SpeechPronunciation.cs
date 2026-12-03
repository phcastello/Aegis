using System.Globalization;
using System.Text.RegularExpressions;

namespace Aegis.Infrastructure.Voice;

internal static class SpeechPronunciation
{
    private sealed record Currency(string Singular, string Plural, string Symbols,
        bool Feminine = false, char DecimalSeparator = '.', string? Minor = "centavo", string? Minors = "centavos");

    private static readonly Currency[] Currencies =
    [
        new("real", "reais", "BRL R$", DecimalSeparator: ','),
        new("dólar", "dólares", "USD US$ $"),
        new("euro", "euros", "EUR €", DecimalSeparator: ','),
        new("libra", "libras", "GBP £", Feminine: true, Minor: "pêni", Minors: "pence"),
        new("iene", "ienes", "JPY JP¥ ¥", Minor: null, Minors: null),
        new("yuan", "yuans", "CNY RMB CN¥", Minor: null, Minors: null),
        new("dólar canadense", "dólares canadenses", "CAD CA$ C$"),
        new("dólar australiano", "dólares australianos", "AUD AU$ A$"),
        new("franco suíço", "francos suíços", "CHF"),
        new("rupia indiana", "rupias indianas", "INR ₹", Feminine: true, Minor: null, Minors: null),
        new("won sul-coreano", "wons sul-coreanos", "KRW ₩", Minor: null, Minors: null),
        new("peso mexicano", "pesos mexicanos", "MXN MX$"),
        new("peso argentino", "pesos argentinos", "ARS AR$", DecimalSeparator: ',')
    ];

    private static readonly Dictionary<string, Currency> BySymbol = Currencies
        .SelectMany(currency => currency.Symbols.Split(' ').Select(symbol => (symbol, currency)))
        .ToDictionary(entry => entry.symbol, entry => entry.currency, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> SpokenWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Steam"] = "Stím",
        ["hardware"] = "rárduér",
        ["hardwares"] = "rárduérs",
        ["software"] = "sóftuér",
        ["softwares"] = "sóftuérs"
    };

    private static readonly string[] LetterNames =
    [
        "á", "bê", "cê", "dê", "é", "éfe", "gê", "agá", "i", "jota", "cá", "éle", "ême",
        "êne", "ó", "pê", "quê", "érre", "ésse", "tê", "u", "vê", "dáblio", "xis", "ípsilon", "zê"
    ];

    private static readonly Regex Tokens = CreateTokenRegex();

    private static Regex CreateTokenRegex()
    {
        var symbols = BySymbol.Keys.OrderByDescending(symbol => symbol.Length).ToArray();
        var symbol = "(?<currency>" + string.Join("|", symbols.Select(Regex.Escape)) + ")";
        // A currency sign also occurs in prose ("preços em R$"). Bare ISO codes like CAD
        // have unrelated meanings in technology, and a standalone $ may refer to shell syntax.
        var signs = symbols.Where(s => s != "$" && s.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol));
        var standalone = "(?<standalone>" + string.Join("|", signs.Select(Regex.Escape)) + ")";
        const string space = @"[\p{Zs}\t]*";
        const string sign = @"(?<sign>[+−-])";
        const string number = @"(?<number>(?>[0-9]+(?:[.,][0-9]+|[ \u00a0\u202f][0-9]{3}(?![0-9]))*|[.,][0-9]+))";
        const string scale = @"(?<scale>trilhões|trilhão|bilhões|bilhão|milhões|milhão|mil|tri|bi|mi|trillion|billion|million|thousand|(?-i:[KMBT]))\b";
        var quantity = $"{number}(?:{space}{scale})?";
        var prefix = $"{symbol}{space}(?:{sign}{space})?{quantity}";
        var suffix = quantity + space + @"(?:de[\p{Zs}\t]+)?" + symbol + @"(?![\p{Zs}\t]*[0-9])";
        var words = string.Join("|", SpokenWords.Keys.Select(Regex.Escape));
        const string identifierNumber = @"(?<version>[0-9]{1,4}(?:\.[0-9]{1,4})*)";
        const string initialisms = @"AMD|CPU|GPU|NPU|TPU|GPT|LLM|SSD";
        // A short consonant cluster followed by a model number (HC1, RTX5090) is spelled
        // out. Names that can be read as words (ARM64, CUDA) keep their original reading.
        var identifier = $@"(?-i: (?<letters>{initialisms})(?:-?{identifierNumber})?
                               | (?<letters>[BCDFGHJKLMNPQRSTVWXYZ]{{1,4}})-?{identifierNumber} )";
        // Consume literal code and links before looking for prices or pronunciation aliases.
        var pattern = $$"""
            (?<!\x60)(?<ticks>\x60+)(?!\x60)[\s\S]*?(?<!\x60)\k<ticks>(?!\x60)
            | (?: \b[a-z][a-z0-9+.-]*:// | \bmailto: | \bwww\. ) [^\s<>]+
            | (?<![\w@/\\\p{Sc}]) (?<![0-9][.,]) {{sign}}? (?: {{prefix}} | {{suffix}} ) (?![\w\p{Sc}]|[.,]+[0-9])
            | (?<![\w@/\\\p{Sc}]) {{standalone}} (?![\w\p{Sc}/\\]|{{space}}[+−-]?[.,]?[0-9])
            | (?<![\w@#/\\.$+:=\x60-]) (?: (?<word>{{words}}) | {{identifier}} ) (?![\w@#/\\+=\x60-]|[.:]\w)
            """;
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant |
            RegexOptions.IgnorePatternWhitespace | RegexOptions.Compiled);
    }

    internal static string ForSpeech(string text) => Tokens.Replace(text, match =>
    {
        if (match.Groups["word"].Success) return SpokenWords[match.Value];
        if (match.Groups["letters"].Success)
        {
            var prefix = match.Groups["letters"].Value;
            var letters = string.Join(" ", prefix.Select(c => LetterNames[c - 'A']));
            var version = match.Groups["version"];
            if (!version.Success) return letters;
            // Feed the selected HC1 reading to the voice within the surrounding sentence.
            if (prefix == "HC" && version.Value == "1") return "aga cê um";
            var separator = prefix.EndsWith('C') && version.Value == "1" ? " número " : " ";
            return letters + separator + string.Join(" ponto ", version.Value.Split('.').Select(ReadModelNumber));
        }
        if (match.Groups["standalone"].Success) return BySymbol[match.Groups["standalone"].Value].Plural;
        if (!match.Groups["currency"].Success) return match.Value;

        var currency = BySymbol[match.Groups["currency"].Value];
        var sign = match.Groups["sign"];
        if (sign.Captures.Count > 1 || !TryReadAmount(match.Groups["number"].Value, currency.DecimalSeparator,
                out var whole, out var fraction))
            return match.Value;

        var spokenSign = sign.Value switch { "-" or "−" => "menos ", "+" => "mais ", _ => "" };
        return spokenSign + SpeakAmount(currency, whole, fraction, match.Groups["scale"].Value);
    });

    private static string ReadModelNumber(string digits) => digits.Length > 1 && digits[0] == '0'
        ? string.Join(" ", digits.Select(c => PortugueseCardinal.Format(c - '0')))
        : PortugueseCardinal.Format(int.Parse(digits, CultureInfo.InvariantCulture));

    private static bool TryReadAmount(string number, char preferredDecimal, out long whole, out string fraction)
    {
        whole = 0;
        fraction = "";
        number = number.Replace('\u00a0', ' ').Replace('\u202f', ' ');
        int last = number.LastIndexOfAny(['.', ',']);
        string integer = number;
        if (last >= 0)
        {
            char separator = number[last];
            // A single separator followed by three digits can denote either thousands or precision.
            // Use the currency convention only for this ambiguous case. 0.005 is always a fraction.
            bool ambiguousGroup = last is >= 1 and <= 3 && number.Length - last == 4 && number[0] != '0';
            if (number.IndexOf(separator) == last && (!ambiguousGroup || separator == preferredDecimal))
            {
                fraction = number[(last + 1)..];
                if (fraction.Length > 12 || !fraction.All(char.IsAsciiDigit)) return false;
                integer = number[..last];
            }
        }

        int firstGroup = integer.IndexOfAny(['.', ',', ' ']);
        if (integer.Length == 0 && last == 0) integer = "0";
        if (firstGroup >= 0)
        {
            var groups = integer.Split(integer[firstGroup]);
            if (firstGroup is < 1 or > 3 || groups.Skip(1).Any(group => group.Length != 3 || !group.All(char.IsAsciiDigit)))
                return false;
            integer = string.Concat(groups);
        }
        fraction = fraction.TrimEnd('0');
        return long.TryParse(integer, NumberStyles.None, CultureInfo.InvariantCulture, out whole)
            && whole <= PortugueseCardinal.Maximum;
    }

    private static string SpeakAmount(Currency currency, long whole, string fraction, string scale)
    {
        scale = scale.ToLowerInvariant() switch
        {
            "thousand" or "k" => "mil",
            "million" or "mi" or "m" => whole <= 1 ? "milhão" : "milhões",
            "billion" or "bi" or "b" => whole <= 1 ? "bilhão" : "bilhões",
            "trillion" or "tri" or "t" => whole <= 1 ? "trilhão" : "trilhões",
            var fullName => fullName
        };
        bool scaled = scale.Length > 0;
        var major = PortugueseCardinal.Format(whole, currency.Feminine && (!scaled || scale == "mil"));
        if (!scaled && whole == 0 && fraction.Length == 3)
        {
            int thousandths = int.Parse(fraction, CultureInfo.InvariantCulture);
            return PortugueseCardinal.Format(thousandths) + (thousandths == 1 ? " milésimo de " : " milésimos de ") + currency.Singular;
        }
        if (scaled || (fraction.Length > 0 && (currency.Minor is null || fraction.Length > 2)))
        {
            if (fraction.Length > 0)
                major += " vírgula " + string.Join(" ", fraction.Select(digit => PortugueseCardinal.Format(digit - '0')));
            if (scale == "mil")
                return (whole == 1 && fraction.Length == 0 ? "mil" : major + " mil") + " " + currency.Plural;
            if (scaled) return major + " " + scale + " de " + currency.Plural;
            return major + " " + (whole <= 1 ? currency.Singular : currency.Plural);
        }

        var majorUnit = whole == 1 ? currency.Singular : currency.Plural;
        var amount = major + (whole > 0 && whole % 1_000_000 == 0 ? " de " : " ") + majorUnit;
        if (fraction.Length == 0) return amount;

        int minor = int.Parse(fraction.PadRight(2, '0'), CultureInfo.InvariantCulture);
        var part = PortugueseCardinal.Format(minor) + " " + (minor == 1 ? currency.Minor : currency.Minors);
        if (whole > 0) return amount + " e " + part;
        return currency.Minor == "centavo" ? part + " de " + currency.Singular : part;
    }
}
