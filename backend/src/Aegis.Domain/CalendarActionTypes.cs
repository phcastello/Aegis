// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

namespace Aegis.Domain;

public static class CalendarActionTypes
{
    public const string Create = "create";
    public const string Update = "update";
    public const string Delete = "delete";
    public static bool IsKnown(string value) => value is Create or Update or Delete;
}
