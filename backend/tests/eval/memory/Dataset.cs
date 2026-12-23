// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aegis.Application.Tests.MemoryEval;

// Uma história: mensagens em ordem, gabarito de afirmações e perguntas. Todo dado é fictício.
// Spur: propostas que o extrator de teste erra (não são gabarito; entram como indevidas se forem gravadas).
// ForgetClaim: afirmação que o proprietário pede para esquecer depois da mensagem ForgetAt (ferramentas memory_search e memory_forget).
public sealed record EvalStory(string Id, string Set, string Domain, string Variant, string Group,
    Dictionary<string, string> Ents, List<EvalMessage> Msgs, List<EvalClaim> Claims, List<EvalQuestion> Qs,
    int ForgetAt, List<string> MustNotSend, List<EvalClaim>? Spur = null, string? ForgetClaim = null,
    // Action: forget (memory_forget, padrão) | update (memory_update com UpdateText). Executadas depois da mensagem ForgetAt.
    string? Action = null, string? UpdateText = null);

// Ch: text | voice. At: instante ISO 8601 com deslocamento.
public sealed record EvalMessage(int I, string Conv, string Ch, string At, string Text);

// Rel: lista de [sujeito, predicado, objeto], usando chaves de Ents. Op: create | correct | revise | reinforce.
// Wording: texto que o extrator devolve (paráfrase); Alt: outras formas aceitas como a mesma afirmação.
// Mentions: nome que o extrator escreve para cada chave nesta mensagem (parcial, apelido); Pron: chaves citadas por pronome.
public sealed record EvalClaim(string Id, int Msg, string Content, string Op, string? Old, List<string> Ents,
    List<List<string>> Rel, string Mode, string Cert, string Basis, string Who, string? Vf, string? Vu, string? Effect,
    string? Wording = null, List<string>? Alt = null, Dictionary<string, string>? Mentions = null, List<string>? Pron = null,
    // Current: se a afirmação deve estar vigente no fim da história (true), ou encerrada, substituída ou esquecida (false).
    bool? Current = null);

// Class: indispensavel | complementar | irrelevante | enganosa | insuficiente.
// Req: afirmações necessárias. Ans: chaves de entidade da resposta correta. Forb: chaves que não podem ser apontadas.
// Tool: null (contexto automático, como no chat) | "search" (ferramenta memory_search, com KnownAt opcional).
public sealed record EvalQuestion(string Id, string Conv, string At, string Text, string Class, List<string> Req,
    List<string> Ans, List<string> Forb, bool Insuf, string Ch, string? Tool = null, string? KnownAt = null,
    // When: instante de validade para a leitura por ferramenta (quando a coisa valia), com KnownAt o que se sabia então.
    string? When = null);

public static class EvalDataset
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static string DataDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "backend", "tests", "eval", "memory");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("backend/tests/eval/memory não encontrado acima da saída do teste");
    }

    public static IReadOnlyList<EvalStory> Load(string dataDir) =>
        Directory.GetFiles(Path.Combine(dataDir, "data"), "*.jsonl").OrderBy(f => f, StringComparer.Ordinal)
            .SelectMany(File.ReadAllLines)
            .Where(line => line.Trim().Length > 0)
            .Select(line => JsonSerializer.Deserialize<EvalStory>(line, Json) ?? throw new InvalidDataException("linha vazia"))
            .ToList();
}

public static class EvalText
{
    // Limite de palavra e tamanho mínimo fixo de 3 letras: só para comparar trechos, nunca para decidir sentido.
    public static HashSet<string> Tokens(string? text) =>
        Regex.Matches((text ?? "").ToLowerInvariant(), @"[\p{L}\p{N}]{3,}").Select(m => m.Value).ToHashSet();

    // Instante em UTC: o PostgreSQL só aceita deslocamento zero em timestamptz.
    public static DateTimeOffset Instant(string text) =>
        DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture).ToUniversalTime();

    public static double Jaccard(string a, string b)
    {
        var x = Tokens(a);
        var y = Tokens(b);
        var union = x.Union(y).Count();
        return union == 0 ? 0 : (double)x.Intersect(y).Count() / union;
    }

    // O contexto cobre o conteúdo quando quase todas as palavras dele aparecem no texto entregue.
    public static bool Covers(string? context, string content, double minimum = 0.8)
    {
        var need = Tokens(content);
        if (need.Count == 0) return false;
        var have = Tokens(context);
        return (double)need.Count(have.Contains) / need.Count >= minimum;
    }
}
