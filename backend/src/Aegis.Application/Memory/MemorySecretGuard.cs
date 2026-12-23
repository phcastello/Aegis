// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using System.Text.RegularExpressions;

namespace Aegis.Application.Memory;

// Memory is not a password manager. The owner vetoed storing credentials, even on request (2026-12-23), so a doubtful
// value is left out: losing "minha senha é fraca" costs little, keeping a real password does not.
public static partial class MemorySecretGuard
{
    private const string Label = @"\b(?:senhas?|passwords?|passwd|passphrase|passcode|(?-i:PIN)|cvv|otp|tokens?|api[ _-]?key|chave\s+(?:de\s+api|secreta|privada)|recovery\s+code|c[oó]digos?\s+de\s+(?:recupera[cç][aã]o|acesso|seguran[cç]a|verifica[cç][aã]o)|session[ _-]?cookie)\b";
    private const string Between = @"(?:\s+[\p{L}\p{N}@._/-]+){0,6}?";

    // Everything stated after the label, up to the end of the sentence, whatever its shape.
    [GeneratedRegex(@"(?i)(?<label>" + Label + Between + @"\s*(?:\b(?:é|era|são|is)\b\s*:?|[=:]))\s*(?<value>(?=\S)(?:(?![.!?;](?:\s|$))[^\r\n])+)", RegexOptions.CultureInvariant)]
    private static partial Regex StatedPattern();

    // No verb or sign: "a senha do wifi abc12345". Only a word that mixes letters and digits counts.
    [GeneratedRegex(@"(?i)(?<label>" + Label + Between + @")\s+(?<value>(?=\S*\d)(?=\S*\p{L})\S{6,})", RegexOptions.CultureInvariant)]
    private static partial Regex BarePattern();

    [GeneratedRegex(@"(?<value>\b(?:sk-[A-Za-z0-9_-]{8,}|ghp_[A-Za-z0-9]{12,}|github_pat_[A-Za-z0-9_]{12,}|AIza[A-Za-z0-9_-]{20,})\b|-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----[\s\S]*|\bBearer\s+[A-Za-z0-9._~+/=-]{12,})", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    public static bool ContainsSecret(string? content) => !string.IsNullOrEmpty(content) &&
        (StatedPattern().IsMatch(content) || BarePattern().IsMatch(content) || TokenPattern().IsMatch(content));

    /// <summary>Drops the values and keeps the rest, so one secret does not hide the whole message from learning.</summary>
    public static string Redact(string text)
    {
        foreach (var pattern in new[] { StatedPattern(), BarePattern(), TokenPattern() })
            text = pattern.Replace(text, m => m.Groups["label"].Value + (m.Groups["label"].Success ? " " : "") + "[removido]");
        return text;
    }

    public static void RejectIfSecret(string content)
    {
        if (ContainsSecret(content))
            throw new MemoryException("memory_secret_not_allowed", "Segredos de autenticação não podem ser guardados na memória.");
    }
}
