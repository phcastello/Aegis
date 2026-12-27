// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Nodes;

namespace Aegis.Api.Nodes;

/// <summary>
/// Keeps the numbers of the app's "Teste com música" for the owner to read. The body is numbers and short codes
/// only: audio never reaches this server, so any long text or oversized body is refused instead of stored.
/// </summary>
public sealed class MusicTestStore(IConfiguration configuration)
{
    public const int MaximumBytes = 32 * 1024;
    public const int MaximumTextLength = 40;
    public const int MaximumPerNode = 200;
    private readonly string root = configuration["MusicTest:Directory"] ?? "/var/lib/aegis/music-test";
    private readonly SemaphoreSlim writer = new(1);

    public async Task SaveAsync(Guid node, Guid id, JsonElement body, CancellationToken ct)
    {
        var text = body.GetRawText();
        if (node == Guid.Empty || id == Guid.Empty || body.ValueKind != JsonValueKind.Object ||
            System.Text.Encoding.UTF8.GetByteCount(text) > MaximumBytes ||
            !body.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1 ||
            !Plain(body))
            throw new NodeException("invalid_music_test", "O resultado do teste com música é inválido.");

        var folder = Path.Combine(root, node.ToString("N"));
        var destination = Path.Combine(folder, id.ToString("N") + ".json");
        await writer.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(folder);
            if (File.Exists(destination))
            {
                if (await File.ReadAllTextAsync(destination, ct) != text)
                    throw new NodeException("music_test_conflict", "Este identificador pertence a outro resultado.", 409);
                return;
            }
            if (Directory.EnumerateFiles(folder, "*.json").Count() >= MaximumPerNode)
                throw new NodeException("music_test_full", "Há resultados demais guardados.", 507);
            var temp = destination + ".tmp";
            await File.WriteAllTextAsync(temp, text, ct);
            File.Move(temp, destination, true);
        }
        finally { writer.Release(); }
    }

    // Only numbers, booleans, null and short codes are allowed anywhere in the document.
    private static bool Plain(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().All(p => p.Name.Length <= MaximumTextLength && Plain(p.Value)),
        JsonValueKind.Array => value.GetArrayLength() <= 64 && value.EnumerateArray().All(Plain),
        JsonValueKind.String => value.GetString()!.Length <= MaximumTextLength,
        _ => true
    };
}
