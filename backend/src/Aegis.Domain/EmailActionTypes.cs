// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Domain;

public static class EmailActionTypes
{
    public const string MarkRead = "mark_read";
    public const string MarkUnread = "mark_unread";
    public const string Star = "star";
    public const string Unstar = "unstar";
    public const string MarkImportant = "mark_important";
    public const string UnmarkImportant = "unmark_important";
    public const string MarkSpam = "mark_spam";
    public const string BlockSender = "block_sender";
    public const string UnblockSender = "unblock_sender";

    public static bool IsKnown(string actionType)
    {
        return actionType is MarkRead
            or MarkUnread
            or Star
            or Unstar
            or MarkImportant
            or UnmarkImportant
            or MarkSpam
            or BlockSender
            or UnblockSender;
    }
}

public static class GmailSenderRuleModes
{
    // Block: silent and moved to spam when new. Mute: silent only.
    public const string Block = "block";
    public const string Mute = "mute";
}
