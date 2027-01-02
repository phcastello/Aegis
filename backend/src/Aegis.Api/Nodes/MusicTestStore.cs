// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Nodes;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Api.Nodes;

/// <summary>
/// Keeps the numbers of the app's "Teste com música" for the owner to read. The body is numbers and short codes
/// only: audio never reaches this server, so any long text or oversized body is refused instead of stored.
/// </summary>
public sealed class MusicTestStore(AegisDbContext db)
{
    public const int MaximumBytes = 32 * 1024;
    public const int MaximumTextLength = 40;
    public const int MaximumPerNode = 200;

    public async Task SaveAsync(Guid node, Guid id, JsonElement body, CancellationToken ct)
    {
        var text = body.GetRawText();
        if (node == Guid.Empty || id == Guid.Empty || body.ValueKind != JsonValueKind.Object ||
            System.Text.Encoding.UTF8.GetByteCount(text) > MaximumBytes ||
            !body.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1 ||
            !Plain(body))
            throw new NodeException("invalid_music_test", "O resultado do teste com música é inválido.");

        var known = await db.NodeMusicTests.AsNoTracking().FirstOrDefaultAsync(x => x.NodeId == node && x.Id == id, ct);
        if (known is not null)
        {
            if (known.Result != text)
                throw new NodeException("music_test_conflict", "Este identificador pertence a outro resultado.", 409);
            return;
        }
        if (await db.NodeMusicTests.CountAsync(x => x.NodeId == node, ct) >= MaximumPerNode)
            throw new NodeException("music_test_full", "Há resultados demais guardados.", 507);
        db.NodeMusicTests.Add(new NodeMusicTest { NodeId = node, Id = id, Result = text, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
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
