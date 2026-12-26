// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Domain.Entities;

public sealed class ChatAttachment
{
    private ChatAttachment() { }

    public ChatAttachment(Guid messageId, int position, string fileName, string contentType, byte[] data)
    {
        Id = Guid.NewGuid();
        MessageId = messageId;
        Position = position;
        FileName = fileName;
        ContentType = contentType;
        Data = data;
        SizeBytes = data.Length;
    }

    public ChatAttachment(Guid messageId, int position, UploadedChatFile upload)
        : this(messageId, position, upload.FileName, upload.ContentType, [])
    {
        SizeBytes = upload.SizeBytes;
        Upload = upload;
    }

    public UploadedChatFile? Upload { get; private set; }
    public void SetContentType(string contentType) => ContentType = contentType;

    public Guid Id { get; private set; }
    public Guid MessageId { get; private set; }
    public ChatMessage Message { get; private set; } = null!;
    public int Position { get; private set; }

    // An edit moves the replaced message's files to its replacement, after the replacement's own files.
    public void MoveTo(Guid messageId, int positionShift)
    {
        MessageId = messageId;
        Position += positionShift;
    }
    public string FileName { get; private set; } = "";
    public string ContentType { get; private set; } = "";
    public int SizeBytes { get; private set; }
    public byte[] Data { get; private set; } = [];
    // Null until known: filled at upload for new images and on the first preview for older ones.
    public int? Width { get; private set; }
    public int? Height { get; private set; }
    public string? SourceUrl { get; private set; }
    public void SetImageSize(int width, int height) { Width = width; Height = height; }
    public void SetSourceUrl(string? sourceUrl) => SourceUrl = sourceUrl;
}
