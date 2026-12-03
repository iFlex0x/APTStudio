// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Core.IO;

namespace AptStudio.Core.Tests.Games;

// Junction fixtures use `mklink /J` and need no elevation. Directory and file
// symbolic-link fixtures need the Windows symlink privilege (an elevated
// process or Developer Mode); on a host without it the fixture throws and the
// test fails rather than being skipped.
public sealed class GameFolderGuardTests : IDisposable
{
    private readonly string _scratch = Path.Combine(
        Path.GetTempPath(), "apts-guard-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _directoryLinks = [];
    private readonly List<string> _fileLinks = [];

    public GameFolderGuardTests()
    {
        Directory.CreateDirectory(_scratch);
    }

    public void Dispose()
    {
        try
        {
            CleanupScratch();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [InlineData("game", "game/DATAS", true)]
    [InlineData("game", "game/DATAS/", true)]
    [InlineData("game", "game2", false)]
    [InlineData("game", "exports", false)]
    public void ClassifiesNestedFolders(string root, string folder, bool expected)
    {
        string gameRoot = NewFolder(root);
        string destination = Path.Combine(_scratch, folder);

        Assert.Equal(expected, GameFolderGuard.IsInside(gameRoot, destination));
    }

    [Fact]
    public void TreatsRelativeRootAsTheRealFolder()
    {
        string gameRoot = NewFolder("game");
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, gameRoot);

        Assert.True(GameFolderGuard.IsInside(relative, Path.Combine(gameRoot, "out.png")));
        Assert.False(GameFolderGuard.IsInside(relative, Path.Combine(_scratch, "out.png")));
    }

    [Fact]
    public void TreatsDriveRootAsAnAncestor()
    {
        string gameRoot = NewFolder("game");
        string driveRoot = Path.GetPathRoot(gameRoot)!;

        Assert.True(GameFolderGuard.IsInside(driveRoot, Path.Combine(gameRoot, "out.png")));
        Assert.False(GameFolderGuard.IsInside(gameRoot, driveRoot));
    }

    [Fact]
    public void RejectsMissingDestinationInsideTheGame()
    {
        string gameRoot = NewFolder("game");

        Assert.True(GameFolderGuard.IsInside(gameRoot, Path.Combine(gameRoot, "not-created", "out.png")));
    }

    [Fact]
    public void AppliesTraversalAfterMissingComponents()
    {
        string gameRoot = NewFolder("game");

        Assert.True(GameFolderGuard.IsInside(
            gameRoot,
            Path.Combine(gameRoot, "not-created", "..", "out.png")));
        Assert.False(GameFolderGuard.IsInside(
            gameRoot,
            Path.Combine(gameRoot, "not-created", "..", "..", "exports", "out.png")));
    }

    [Fact]
    public void ClassifiesMissingRootByItsSpelling()
    {
        string missingRoot = Path.Combine(_scratch, "not-created");

        Assert.True(GameFolderGuard.IsInside(missingRoot, Path.Combine(missingRoot, "out.png")));
        Assert.False(GameFolderGuard.IsInside(missingRoot, Path.Combine(_scratch, "exports", "out.png")));
    }

    [Fact]
    public void RejectsDirectoryAliasToDestinationInsideTheGame()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string link = Path.Combine(outside, "game");
        RequireJunction(link, gameRoot);

        Assert.True(GameFolderGuard.IsInside(gameRoot, Path.Combine(link, "out.png")));
    }

    [Fact]
    public void RejectsAliasAboveTheGameWithTheTailSpelledOut()
    {
        string gameRoot = NewFolder("game");
        string link = Path.Combine(_scratch, "alias");
        RequireJunction(link, _scratch);

        Assert.True(GameFolderGuard.IsInside(gameRoot, Path.Combine(link, "game", "out.png")));
    }

    [Fact]
    public void RejectsParentTraversalAfterAnOutsideJunctionIntoTheGame()
    {
        string gameRoot = NewFolder("game");
        string sub = NewFolder(Path.Combine("game", "sub"));
        string outside = NewFolder("outside");
        string link = Path.Combine(outside, "link");
        RequireJunction(link, sub);

        // A component-wise read traverses the junction to game\sub and then
        // resolves ".." to game. That spelling must be refused even when the
        // DOS-path model would collapse the dots to the outside folder.
        Assert.True(GameFolderGuard.IsInside(
            gameRoot,
            Path.Combine(link, "..", "out.png")));
    }

    [Fact]
    public void AllowsParentTraversalAfterAnOutsideJunctionOutsideTheGame()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = NewFolder("target");
        string link = Path.Combine(outside, "link");
        RequireJunction(link, target);

        Assert.False(GameFolderGuard.IsInside(
            gameRoot,
            Path.Combine(link, "..", "out.png")));
    }

    [Fact]
    public void RejectsParentTraversalAfterAnInsideJunctionOutsideTheGame()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string link = Path.Combine(gameRoot, "link");
        RequireJunction(link, outside);

        // Windows collapses ".." lexically before following the junction, so
        // this write lands on game\out.png. The guard must not allow it just
        // because a component-wise walk would reach the outside folder.
        Assert.True(GameFolderGuard.IsInside(
            gameRoot,
            Path.Combine(link, "..", "out.png")));
    }

    [Fact]
    public void RejectsLinkAfterRestoringAPathFromAMissingComponent()
    {
        string gameRoot = NewFolder("game");
        string sub = NewFolder(Path.Combine("game", "sub"));
        string outside = NewFolder("outside");
        string link = Path.Combine(outside, "link");
        RequireJunction(link, sub);

        Assert.True(GameFolderGuard.IsInside(
            gameRoot,
            Path.Combine(outside, "missing", "..", "link", "out.png")));
    }

    [Fact]
    public void AllowsLinkAfterRestoringAPathFromAMissingComponentOutsideTheGame()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = NewFolder("target");
        string link = Path.Combine(outside, "link");
        RequireJunction(link, target);

        Assert.False(GameFolderGuard.IsInside(
            gameRoot,
            Path.Combine(outside, "missing", "..", "link", "out.png")));
    }

    [Fact]
    public void RejectsGamePathReachedThroughALinkedRoot()
    {
        string gameRoot = NewFolder("game");
        string link = Path.Combine(_scratch, "rootlink");
        RequireJunction(link, gameRoot);

        Assert.True(GameFolderGuard.IsInside(link, Path.Combine(gameRoot, "out.png")));
    }

    [Fact]
    public void RejectsRootSpelledThroughAncestorJunction()
    {
        string real = NewFolder("real");
        string gameRoot = NewFolder(Path.Combine("real", "game"));
        string alias = Path.Combine(_scratch, "alias");
        RequireJunction(alias, real);

        Assert.True(GameFolderGuard.IsInside(
            Path.Combine(alias, "game"),
            Path.Combine(gameRoot, "out.png")));
    }

    [Fact]
    public void RejectsRootSpelledThroughAncestorSymbolicLink()
    {
        string real = NewFolder("real");
        string gameRoot = NewFolder(Path.Combine("real", "game"));
        string alias = Path.Combine(_scratch, "symlink");
        RequireDirectorySymbolicLink(alias, real);

        Assert.True(GameFolderGuard.IsInside(
            Path.Combine(alias, "game"),
            Path.Combine(gameRoot, "out.png")));
    }

    [Fact]
    public void RejectsExtendedLengthDestination()
    {
        string gameRoot = NewFolder("game");
        string outside = @"\\?\" + Path.Combine(_scratch, "exports", "out.png");

        Assert.True(GameFolderGuard.IsInside(
            gameRoot,
            @"\\?\" + Path.Combine(gameRoot, "out.png")));
        Assert.False(GameFolderGuard.IsInside(gameRoot, outside));
        Assert.Equal(GameFolderClassification.Outside, GameFolderGuard.Classify(gameRoot, outside));
    }

    [Fact]
    public void RejectsExtendedLengthRoot()
    {
        string gameRoot = NewFolder("game");
        string extendedRoot = @"\\?\" + gameRoot;

        Assert.True(GameFolderGuard.IsInside(extendedRoot, Path.Combine(gameRoot, "out.png")));
        Assert.False(GameFolderGuard.IsInside(
            extendedRoot,
            Path.Combine(_scratch, "exports", "out.png")));
    }

    [Fact]
    public void RejectsAlternateSeparatorExtendedLengthSpellings()
    {
        string gameRoot = NewFolder("game");
        string extendedRoot = "//?/" + gameRoot.Replace('\\', '/');

        Assert.True(GameFolderGuard.IsInside(
            gameRoot,
            extendedRoot + "/out.png"));
        Assert.True(GameFolderGuard.IsInside(
            extendedRoot,
            Path.Combine(gameRoot, "out.png")));
        Assert.False(GameFolderGuard.IsInside(
            gameRoot,
            "//?/" + _scratch.Replace('\\', '/') + "/exports/out.png"));
    }

    [Fact]
    public void RefusesDevicePathDestination()
    {
        string gameRoot = NewFolder("game");
        string device = @"\\.\" + Path.Combine(gameRoot, "out.png");

        Assert.Equal(
            GameFolderClassification.Indeterminate,
            GameFolderGuard.Classify(gameRoot, device));
        Assert.True(GameFolderGuard.IsInside(gameRoot, device));
        Assert.True(GameFolderGuard.IsInside(
            @"\\.\" + gameRoot,
            Path.Combine(gameRoot, "out.png")));
        Assert.True(GameFolderGuard.IsInside(
            gameRoot,
            "//./" + gameRoot.Replace('\\', '/') + "/out.png"));
    }

    [Fact]
    public void RefusesNtObjectPathDestination()
    {
        string gameRoot = NewFolder("game");
        string destination = @"\??\" + Path.Combine(gameRoot, "out.png");

        Assert.Equal(
            GameFolderClassification.Indeterminate,
            GameFolderGuard.Classify(gameRoot, destination));
        Assert.True(GameFolderGuard.IsInside(gameRoot, destination));
    }

    [Fact]
    public void RefusesNtObjectPathRoot()
    {
        string gameRoot = NewFolder("game");
        string ntRoot = @"\??\" + gameRoot;

        Assert.Equal(
            GameFolderClassification.Indeterminate,
            GameFolderGuard.Classify(ntRoot, Path.Combine(gameRoot, "out.png")));
        Assert.True(GameFolderGuard.IsInside(ntRoot, Path.Combine(gameRoot, "out.png")));
    }

    [Fact]
    public void RefusesUnsupportedExtendedPrefixes()
    {
        string gameRoot = NewFolder("game");
        string volume =
            @"\\?\Volume{00000000-0000-0000-0000-000000000000}\out.png";
        string globalRoot = @"\\?\GLOBALROOT\Device\HarddiskVolume1\game\out.png";

        Assert.Equal(
            GameFolderClassification.Indeterminate,
            GameFolderGuard.Classify(gameRoot, volume));
        Assert.True(GameFolderGuard.IsInside(gameRoot, volume));
        Assert.Equal(
            GameFolderClassification.Indeterminate,
            GameFolderGuard.Classify(gameRoot, globalRoot));
        Assert.True(GameFolderGuard.IsInside(gameRoot, globalRoot));
    }

    [Fact]
    public void RefusesInvalidDestinationInsteadOfThrowing()
    {
        string gameRoot = NewFolder("game");
        string invalid = gameRoot + Path.DirectorySeparatorChar + "bad\0name.png";

        Assert.True(GameFolderGuard.IsInside(gameRoot, invalid));
    }

    [Fact]
    public void RejectsFileSymbolicLinkToGameFile()
    {
        string gameRoot = NewFolder("game");
        string gameFile = Path.Combine(gameRoot, "capture.png");
        File.WriteAllText(gameFile, "game");
        string outside = NewFolder("outside");
        string link = Path.Combine(outside, "capture.png");
        RequireFileSymbolicLink(link, gameFile);

        Assert.True(GameFolderGuard.IsInside(gameRoot, link));
    }

    [Fact]
    public void AllowsFileSymbolicLinkToUnrelatedFile()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string outsideFile = Path.Combine(outside, "capture.png");
        File.WriteAllText(outsideFile, "outside");
        string link = Path.Combine(outside, "link.png");
        RequireFileSymbolicLink(link, outsideFile);

        Assert.False(GameFolderGuard.IsInside(gameRoot, link));
    }

    [Fact]
    public void RefusesFileSymbolicLinkWriteUnderTheGameRoot()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "capture.png");
        File.WriteAllText(target, "outside");
        string link = Path.Combine(gameRoot, "capture.png");
        RequireFileSymbolicLink(link, target);

        // Resolution alone sees the outside target. AtomicFile would still
        // create its temp file in the link's folder (the game root), so the
        // write path must be refused before it starts.
        Assert.Equal(GameFolderClassification.Outside, GameFolderGuard.Classify(gameRoot, link));

        UnauthorizedAccessException error = Assert.Throws<UnauthorizedAccessException>(() =>
        {
            OutputDestination destination = OutputDestination.Create(
                gameRoot, link, overwrite: true);
            AtomicFile.WriteAllBytes(
                destination.FullPath, [1, 2, 3], destination.Overwrite);
        });

        Assert.Contains("reparse point", error.Message);
        Assert.Equal("outside", File.ReadAllText(target));
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Assert.Single(Directory.EnumerateFiles(gameRoot));
        Assert.Empty(Directory.EnumerateFiles(gameRoot, ".apts-*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void RefusesAnUnresolvableExistingReparsePoint()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = NewFolder("target");
        string blocked = Path.Combine(outside, "blocked");
        RequireJunction(blocked, target);
        int resolverCalls = 0;

        GameFolderClassification result = GameFolderGuard.Classify(
            gameRoot,
            Path.Combine(blocked, "out.png"),
            (_, _) =>
            {
                resolverCalls++;
                throw new IOException("simulated reparse-point failure");
            });

        Assert.Equal(GameFolderClassification.Indeterminate, result);
        Assert.Equal(1, resolverCalls);
        Assert.Equal(
            GameFolderClassification.Indeterminate,
            GameFolderGuard.Classify(
                gameRoot,
                Path.Combine(blocked, "out.png"),
                (_, _) => null));
    }

    [Fact]
    public void AllowsInsideLinkThatResolvesOutsideTheGame()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string link = Path.Combine(gameRoot, "link");
        RequireJunction(link, outside);
        string destination = Path.Combine(link, "out.png");

        // The write reaches the resolved object outside the game folder, not
        // the link location, so the path policy classifies it as outside.
        Assert.Equal(
            GameFolderClassification.Outside,
            GameFolderGuard.Classify(gameRoot, destination));
        Assert.False(GameFolderGuard.IsInside(gameRoot, destination));
    }

    [Fact]
    public void AllowsDirectoryAliasToUnrelatedDestination()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string link = Path.Combine(_scratch, "other");
        RequireJunction(link, outside);

        Assert.False(GameFolderGuard.IsInside(gameRoot, Path.Combine(link, "out.png")));
    }

    [Fact]
    public void AllowsOrdinarySiblingFolder()
    {
        string gameRoot = NewFolder("game");
        string destination = NewFolder("exports");

        Assert.False(GameFolderGuard.IsInside(gameRoot, Path.Combine(destination, "out.png")));
    }

    [Fact]
    public void CleansUpNestedJunctionFixtures()
    {
        string real = NewFolder("real");
        string nested = NewFolder(Path.Combine("real", "nested"));
        string link = Path.Combine(nested, "alias");
        RequireJunction(link, real);

        CleanupScratch();

        Assert.False(Directory.Exists(_scratch));
        Directory.CreateDirectory(_scratch);
    }

    private string NewFolder(string relative)
    {
        string full = Path.Combine(_scratch, relative);
        Directory.CreateDirectory(full);
        return full;
    }

    private void CleanupScratch()
    {
        DeleteLinks(_directoryLinks, directory: true);
        DeleteLinks(_fileLinks, directory: false);
        _directoryLinks.Clear();
        _fileLinks.Clear();

        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    private static void DeleteLinks(List<string> links, bool directory)
    {
        for (int index = links.Count - 1; index >= 0; index--)
        {
            try
            {
                if (directory)
                {
                    Directory.Delete(links[index]);
                }
                else
                {
                    File.Delete(links[index]);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void RequireJunction(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("directory junctions need Windows");
        }

        using System.Diagnostics.Process process = new()
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            },
        };
        process.StartInfo.ArgumentList.Add("/c");
        process.StartInfo.ArgumentList.Add("mklink");
        process.StartInfo.ArgumentList.Add("/J");
        process.StartInfo.ArgumentList.Add(path);
        process.StartInfo.ArgumentList.Add(target);
        process.Start();
        process.WaitForExit(10_000);
        _directoryLinks.Add(path);
        Assert.True(process.ExitCode == 0 && Directory.Exists(path),
            $"mklink /J failed for {path}: {process.StandardError.ReadToEnd()}");
    }

    private void RequireDirectorySymbolicLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("directory symbolic links need Windows");
        }

        try
        {
            Directory.CreateSymbolicLink(path, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            throw new InvalidOperationException(
                $"directory symbolic link creation failed for {path}: {ex.Message}", ex);
        }

        _directoryLinks.Add(path);
    }

    private void RequireFileSymbolicLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("file symbolic links need Windows");
        }

        try
        {
            File.CreateSymbolicLink(path, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            throw new InvalidOperationException(
                $"file symbolic link creation failed for {path}: {ex.Message}", ex);
        }

        _fileLinks.Add(path);
    }
}
