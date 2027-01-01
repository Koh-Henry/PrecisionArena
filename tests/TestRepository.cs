using System;
using System.IO;

namespace PrecisionArena.Tests;

internal static class TestRepository
{
    internal static string FindRoot()
    {
        const string solution = "PrecisionArena.sln";
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, solution)))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"Could not find {solution} in or above the test output directory '{AppContext.BaseDirectory}'.");
    }
}
