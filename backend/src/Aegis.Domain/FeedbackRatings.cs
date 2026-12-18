// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Domain;

public static class FeedbackRatings
{
    public const string Good = "good";
    public const string Bad = "bad";

    public static bool IsKnown(string rating)
    {
        return rating is Good or Bad;
    }
}
