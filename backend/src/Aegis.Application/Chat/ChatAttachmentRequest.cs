// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Chat;

public sealed record ChatAttachmentRequest(string FileName, string? ContentType, string DataBase64);
public sealed record ChatAttachmentResponse(Guid Id, string FileName, string ContentType, int SizeBytes,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? LinkUrl = null, int? Width = null, int? Height = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? SourceUrl = null)
{
    public bool IsImage => AttachmentImagePreview.IsRaster(ContentType);
}
