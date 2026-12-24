// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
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
