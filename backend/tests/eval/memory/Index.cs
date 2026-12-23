// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text;
using Aegis.Application.Memory;

namespace Aegis.Application.Tests.MemoryEval;

// Lugar do Qdrant: índice vetorial exato (força bruta), sem aproximação. Falhas plantadas ficam em NoIndex e Hidden.
public sealed class ExactCosineIndex : IMemoryVectorStore
{
    private readonly Dictionary<Guid, (MemoryVectorPoint Point, float[] Vector)> points = [];

    // Projeção: a memória nunca entra no índice.
    public HashSet<Guid> NoIndex { get; } = [];

    // Busca: a memória está no índice, mas a consulta não a devolve.
    public HashSet<Guid> Hidden { get; } = [];

    public IReadOnlyCollection<Guid> Indexed => points.Keys;

    public Task<bool> EnsureCollectionAsync(CancellationToken ct) => Task.FromResult(true);

    public Task<MemoryVectorPoint?> GetPointAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(points.TryGetValue(id, out var entry) ? entry.Point : (MemoryVectorPoint?)null);

    public Task UpsertAsync(MemoryVectorPoint point, float[] vector, CancellationToken ct)
    {
        if (!NoIndex.Contains(point.MemoryId)) points[point.MemoryId] = (point, vector);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken ct)
    {
        points.Remove(id);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MemoryVectorCandidate>> SearchAsync(float[] vector, int limit, double threshold, CancellationToken ct)
    {
        IReadOnlyList<MemoryVectorCandidate> found = points
            .Where(p => !Hidden.Contains(p.Key))
            .Select(p => new MemoryVectorCandidate(p.Key, Cosine(vector, p.Value.Vector)))
            .Where(c => c.Score >= threshold)
            .OrderByDescending(c => c.Score)
            .Take(limit)
            .ToList();
        return Task.FromResult(found);
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return na == 0 || nb == 0 ? 0 : dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }
}

// Embedding de teste: sacola de palavras com hash FNV-1a, determinística e sem chamada externa.
// shortcut: não capta sinônimo, só sobreposição de palavras; a medição ao vivo usa o embedding real.
public sealed class HashEmbedding : IMemoryEmbeddingClient
{
    public const int Dimensions = 256;

    public Task<float[]> EmbedAsync(string text, CancellationToken ct)
    {
        var vector = new float[Dimensions];
        foreach (var token in EvalText.Tokens(text))
        {
            uint hash = 2166136261;
            foreach (var b in Encoding.UTF8.GetBytes(token))
            {
                hash ^= b;
                hash *= 16777619;
            }
            vector[hash % Dimensions] += 1f;
        }
        var norm = (float)Math.Sqrt(vector.Sum(x => x * x));
        if (norm > 0) for (var i = 0; i < Dimensions; i++) vector[i] /= norm;
        return Task.FromResult(vector);
    }
}

public sealed class EvalClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => Now;
}

// Posição da mensagem atual na história, para o extrator de teste saber o que devolver.
public sealed class EvalCursor
{
    public int Msg { get; set; }

    // Afirmações que apontam para um alvo antigo (efeito, revisão ou correção) cujo alvo não foi oferecido ao extrator.
    public HashSet<string> TargetNotOffered { get; } = [];
}

// Falhas plantadas, por etapa. Uma falha por item, no formato "etapa:id" separados por ';'.
// interpretacao:<claim> (drop: não propõe; swap: inverte direção), validacao:<claim> (ação sem referência),
// projecao:<claim> (não indexa), busca:<claim> (indexada, mas não devolvida), contexto:<question> (contexto vazio),
// resposta:<question> (resposta com entidade errada).
public sealed class EvalFaults
{
    public HashSet<string> Drop { get; } = [];
    public HashSet<string> Swap { get; } = [];
    public HashSet<string> InvalidAction { get; } = [];
    public HashSet<string> NoIndex { get; } = [];
    public HashSet<string> Hidden { get; } = [];
    public HashSet<string> NoContext { get; } = [];
    public HashSet<string> WrongAnswer { get; } = [];

    public static EvalFaults Parse(string? spec)
    {
        var faults = new EvalFaults();
        foreach (var item in (spec ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = item.Split(':', 2);
            if (parts.Length != 2) throw new ArgumentException("Falha mal formada: " + item);
            var target = parts[0] switch
            {
                "drop" => faults.Drop,
                "swap" => faults.Swap,
                "invalid" => faults.InvalidAction,
                "noindex" => faults.NoIndex,
                "hidden" => faults.Hidden,
                "nocontext" => faults.NoContext,
                "wronganswer" => faults.WrongAnswer,
                _ => throw new ArgumentException("Tipo de falha desconhecido: " + parts[0]),
            };
            target.Add(parts[1]);
        }
        return faults;
    }
}
