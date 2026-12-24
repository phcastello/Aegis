// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
namespace Aegis.Application.Tests;
// Scale measurements go to stdout and to a file in the test output folder, since the test runner hides passing output.
internal static class ScaleReport
{
    public static void Line(string line)
    {
        Console.WriteLine(line);
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "memgroups-scale.txt"), line + Environment.NewLine);
    }
}
