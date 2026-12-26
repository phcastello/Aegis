// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Chat;
using Aegis.Application.Common;

namespace Aegis.Application.Tools;

public sealed record ScriptArtifactFile(string FileName, string FullPath);

public interface IScriptArtifactStore
{
    Task<IReadOnlyDictionary<string, Guid>> StageAsync(IReadOnlyList<ScriptArtifactFile> files, ToolExecutionContext context, CancellationToken ct);
    Task DiscardPendingAsync(IReadOnlyList<Guid> ids);
}

// Each turn owns its staged uploads until its assistant message commits.
public sealed class ScriptArtifacts : IAsyncDisposable
{
    private readonly Dictionary<string, Guid> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, ScriptRecipeReference> recipes = [];
    private readonly List<Guid> reservations = [];
    private IScriptArtifactStore? store;
    private ScriptRecipeReference? latestRecipe;
    private readonly Dictionary<Guid, string> sourceUrls = [];

    private int imageCount;

    /// <summary>Takes one of the image places of this answer before the download starts, so parallel calls cannot pass the limit together.</summary>
    public bool TryReserveImage(int limit) => Interlocked.Increment(ref imageCount) <= limit || Release();

    public void ReleaseImage() => Interlocked.Decrement(ref imageCount);

    private bool Release() { ReleaseImage(); return false; }

    public void CheckFileCount(IEnumerable<string> names)
    {
        if (files.Keys.Union(names, files.Comparer).Count() > ChatUploadLimits.MaxFiles)
            throw new ArgumentException($"O resultado pode conter até {ChatUploadLimits.MaxFiles} arquivos.");
    }

    public void TrackReservation(IScriptArtifactStore owner, Guid uploadId)
    {
        store = owner;
        reservations.Add(uploadId);
    }

    public void Publish(IReadOnlyDictionary<string, Guid> uploads)
    {
        foreach (var (name, id) in uploads) files[name] = id;
    }

    public void PublishImage(string name, Guid uploadId, string? sourceUrl)
    {
        Publish(new Dictionary<string, Guid> { [name] = uploadId });
        if (sourceUrl is not null) sourceUrls[uploadId] = sourceUrl;
    }

    public void RecordRecipe(Guid conversationId, Guid executionId, IEnumerable<Guid> outputUploads)
    {
        var recipe = new ScriptRecipeReference(conversationId, executionId);
        latestRecipe = recipe;
        foreach (var id in outputUploads)
            recipes[id] = recipe;
    }

    public async Task<IReadOnlyList<ChatAttachmentResponse>?> AttachAsync(IAegisDbContext db, Guid messageId, CancellationToken ct)
    {
        if (files.Count == 0)
        {
            ScriptRecipeReferences.SaveDelivery(db, messageId, latestRecipe, []);
            return null;
        }
        var attachments = await db.ResolveChatUploadsAsync(messageId, files.Values.ToArray(), ct);
        foreach (var attachment in attachments)
            if (attachment.Upload is not null && sourceUrls.TryGetValue(attachment.Upload.Id, out var source)) attachment.SetSourceUrl(source);
        db.AddChatAttachments(attachments);
        ScriptRecipeReferences.SaveDelivery(db, messageId, latestRecipe,
            attachments.Where(a => a.Upload is not null && recipes.ContainsKey(a.Upload.Id))
                .Select(a => (a, recipes[a.Upload!.Id])));
        return attachments.Select(a => new ChatAttachmentResponse(a.Id, a.FileName, a.ContentType, a.SizeBytes, null, a.Width, a.Height, a.SourceUrl)).ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        if (store is not null)
            await store.DiscardPendingAsync(reservations);
    }
}
