// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Tests.Games;

// The direct AtomicFile call bypasses OutputDestination's second path check. Keep
// the two product audio-export files on the validated destination API; the
// behavioral revalidation cases live in OutputDestinationTests.
public sealed class ProductWriteBoundaryTests
{
    [Theory]
    [InlineData("src/AptStudio.Cli/Program.cs")]
    [InlineData("src/AptStudio.Desktop/Browser/BrowserForm.cs")]
    public void AudioExportsDoNotBypassDestinationRevalidation(string relativePath)
    {
        string path = Path.Combine(RepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        string source = File.ReadAllText(path);

        Assert.DoesNotContain(
            "AtomicFile.WriteAllBytes(destination.FullPath",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "AtomicFile.Write(destination.FullPath",
            source,
            StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null
            && !File.Exists(Path.Combine(current.FullName, "APTStudio.slnx")))
        {
            current = current.Parent;
        }

        return current?.FullName
            ?? throw new InvalidOperationException("Could not locate the repository root.");
    }
}
