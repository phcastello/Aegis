// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Application.Email;

// Reads the text of a PDF attached to a Gmail message. The permission already granted (gmail.modify) is enough.
public interface IEmailAttachmentReader
{
    // `attachment` is the attachmentId or the file name listed by email_read. Throws ArgumentException when it is not a readable PDF of that message.
    Task<string> ReadPdfTextAsync(string emailId, string attachment, CancellationToken cancellationToken = default);
}
