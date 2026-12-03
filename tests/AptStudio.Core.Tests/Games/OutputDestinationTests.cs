// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Core.IO;

namespace AptStudio.Core.Tests.Games;

// Junction fixtures use `mklink /J`; on a host that cannot create the link the
// fixture throws and the test fails rather than being skipped.
public sealed class OutputDestinationTests : IDisposable
{
    private readonly string _scratch = Path.Combine(
        Path.GetTempPath(), "apts-destination-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _directoryLinks = [];
    private readonly List<string> _fileLinks = [];

    public OutputDestinationTests()
    {
        Directory.CreateDirectory(_scratch);
    }

    public void Dispose()
    {
        DeleteFileLinks();
        DeleteDirectoryLinks();
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    [Fact]
    public void RejectsEmptyOutputPath()
    {
        string gameRoot = NewFolder("game");

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => OutputDestination.Create(gameRoot, "  ", overwrite: true));

        Assert.Contains("Output path is empty", error.Message);
    }

    [Fact]
    public void RejectsInvalidOutputPathWithoutCreatingAnything()
    {
        string gameRoot = NewFolder("game");
        string invalid = Path.Combine(_scratch, "bad\0name.png");

        Assert.Throws<ArgumentException>(
            () => OutputDestination.Create(gameRoot, invalid, overwrite: true));

        Assert.False(Directory.Exists(Path.Combine(_scratch, "bad")));
    }

    [Fact]
    public void RejectsDestinationInsideTheGameWithoutCreatingAnything()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(gameRoot, "exports", "out.png");

        Assert.Throws<UnauthorizedAccessException>(
            () => OutputDestination.Create(gameRoot, target, overwrite: true));

        Assert.False(Directory.Exists(Path.Combine(gameRoot, "exports")));
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.EnumerateFiles(gameRoot, ".apts-*.tmp"));
    }

    [Fact]
    public void RejectsNtObjectPathAsUnverifiable()
    {
        string gameRoot = NewFolder("game");
        string target = @"\??\" + Path.Combine(gameRoot, "out.png");

        UnauthorizedAccessException error = Assert.Throws<UnauthorizedAccessException>(
            () => OutputDestination.Create(gameRoot, target, overwrite: true));

        Assert.Contains(
            "cannot verify the destination (unsupported device path or unresolved reparse point)",
            error.Message);
        Assert.DoesNotContain("inside the game folder", error.Message);
        Assert.False(File.Exists(Path.Combine(gameRoot, "out.png")));
    }

    [Fact]
    public void AllowsDestinationOutsideTheGameWithoutCreatingIt()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(_scratch, "exports", "out.png");

        OutputDestination destination = OutputDestination.Create(
            gameRoot, target, overwrite: false);

        Assert.Equal(Path.GetFullPath(target), destination.FullPath);
        Assert.False(destination.Overwrite);
        Assert.False(Directory.Exists(Path.Combine(_scratch, "exports")));
    }

    [Fact]
    public void AllowsExtendedLengthDestinationOutsideTheGameWithoutCreatingIt()
    {
        string gameRoot = NewFolder("game");
        string target = @"\\?\" + Path.Combine(_scratch, "exports", "out.png");

        OutputDestination destination = OutputDestination.Create(
            gameRoot, target, overwrite: false);

        Assert.Equal(Path.GetFullPath(target), destination.FullPath);
        Assert.False(Directory.Exists(Path.Combine(_scratch, "exports")));
    }

    [Fact]
    public void DistinguishesInsideFromUnverifiableDestination()
    {
        string gameRoot = NewFolder("game");
        string inside = Path.Combine(gameRoot, "out.png");
        string unverifiable = @"\??\" + inside;

        UnauthorizedAccessException insideError = Assert.Throws<UnauthorizedAccessException>(
            () => OutputDestination.Create(gameRoot, inside, overwrite: true));
        UnauthorizedAccessException unverifiableError = Assert.Throws<UnauthorizedAccessException>(
            () => OutputDestination.Create(gameRoot, unverifiable, overwrite: true));

        Assert.Contains("inside the game folder", insideError.Message);
        Assert.DoesNotContain("cannot verify the destination", insideError.Message);
        Assert.Contains("cannot verify the destination", unverifiableError.Message);
        Assert.DoesNotContain("inside the game folder", unverifiableError.Message);
        Assert.NotEqual(insideError.Message, unverifiableError.Message);
    }

    [Fact]
    public void AllowsIntermediateJunctionToOutsideForAtomicWrites()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string link = Path.Combine(gameRoot, "link");
        RequireJunction(link, outside);
        string target = Path.Combine(link, "out.png");

        // The final component is an ordinary file; only the parent folder is a
        // junction. AtomicFile creates its temp and commits through that
        // junction, so both land outside the game root.
        OutputDestination destination = OutputDestination.Create(
            gameRoot, target, overwrite: false);
        AtomicFile.WriteAllBytes(destination.FullPath, [1, 2, 3], destination.Overwrite);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(outside, "out.png")));
        Assert.Empty(Directory.EnumerateFiles(gameRoot, ".apts-*.tmp", SearchOption.TopDirectoryOnly));
        Assert.Empty(Directory.EnumerateFiles(outside, ".apts-*.tmp"));
    }

    [Fact]
    public void RejectsJunctionAliasInsideTheGame()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string link = Path.Combine(outside, "game-link");
        RequireJunction(link, gameRoot);

        Assert.Throws<UnauthorizedAccessException>(
            () => OutputDestination.Create(
                gameRoot, Path.Combine(link, "out.png"), overwrite: true));

        Assert.False(File.Exists(Path.Combine(gameRoot, "out.png")));
        Assert.False(File.Exists(Path.Combine(outside, "out.png")));
    }

    [Fact]
    public void RejectsParentTraversalAfterJunctionIntoTheGame()
    {
        string gameRoot = NewFolder("game");
        string sub = NewFolder(Path.Combine("game", "sub"));
        string outside = NewFolder("outside");
        string link = Path.Combine(outside, "link");
        RequireJunction(link, sub);

        // Path.GetFullPath collapses this spelling to outside\out.png before
        // the junction is followed. The guard's component-wise model reaches
        // game\out.png, so the destination is refused.
        Assert.Throws<UnauthorizedAccessException>(
            () => OutputDestination.Create(
                gameRoot, Path.Combine(link, "..", "out.png"), overwrite: true));

        Assert.False(File.Exists(Path.Combine(gameRoot, "out.png")));
    }

    [Fact]
    public void SiblingDestinationSharesTheValidatedPath()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(_scratch, "exports", "out.png");
        OutputDestination image = OutputDestination.Create(gameRoot, target, overwrite: true);

        OutputDestination log = image.CreateSibling(".log", overwrite: true);

        Assert.Equal(image.FullPath + ".log", log.FullPath);
        Assert.True(log.Overwrite);
        Assert.False(File.Exists(log.FullPath));
        Assert.False(Directory.Exists(Path.Combine(_scratch, "exports")));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/x")]
    [InlineData(@"\x")]
    [InlineData(":x")]
    [InlineData("*")]
    [InlineData("?")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("x.")]
    [InlineData("x ")]
    public void SiblingRejectsUnsafeFileNameSuffix(string suffix)
    {
        string gameRoot = NewFolder("game");
        OutputDestination image = OutputDestination.Create(
            gameRoot, Path.Combine(_scratch, "out.png"), overwrite: true);

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => image.CreateSibling(suffix, overwrite: true));

        Assert.Equal("suffix", error.ParamName);
        Assert.False(File.Exists(image.FullPath));
        Assert.Equal([gameRoot], Directory.GetFileSystemEntries(_scratch));
    }

    [Fact]
    public void SiblingRejectsNullSuffix()
    {
        string gameRoot = NewFolder("game");
        OutputDestination image = OutputDestination.Create(
            gameRoot, Path.Combine(_scratch, "out.png"), overwrite: true);

        ArgumentNullException error = Assert.Throws<ArgumentNullException>(
            () => image.CreateSibling(null, overwrite: true));

        Assert.Equal("suffix", error.ParamName);
        Assert.False(File.Exists(image.FullPath));
    }

    [Fact]
    public void TryDeleteRemovesAnExistingFile()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(_scratch, "out.png");
        File.WriteAllBytes(target, [1, 2, 3]);
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);

        Assert.True(destination.TryDelete());

        Assert.False(File.Exists(target));
    }

    [Fact]
    public void TryDeleteSucceedsWhenTheFileIsMissing()
    {
        string gameRoot = NewFolder("game");
        string directory = Path.Combine(_scratch, "exports");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);

        Assert.True(destination.TryDelete());

        Assert.True(Directory.Exists(directory));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void TryDeleteSucceedsWhenTheParentIsMissing()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(_scratch, "missing-parent", "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);

        Assert.True(destination.TryDelete());

        Assert.False(Directory.Exists(Path.Combine(_scratch, "missing-parent")));
    }

    [Fact]
    public void TryDeleteDeletesALinkEntryAndKeepsTheTarget()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "target.bin");
        File.WriteAllBytes(target, [9, 9, 9]);
        string link = Path.Combine(outside, "link.bin");
        RequireFileSymbolicLink(link, target);
        OutputDestination destination = OutputDestination.Create(gameRoot, link, overwrite: true);

        Assert.True(destination.TryDelete());

        Assert.False(File.Exists(link));
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
    }

    [Fact]
    public void TryDeleteRefusesALinkThatNowTargetsTheGame()
    {
        string gameRoot = NewFolder("game");
        string gameFile = Path.Combine(gameRoot, "sentinel.bin");
        File.WriteAllBytes(gameFile, [7, 7, 7]);
        string outside = NewFolder("outside");
        string link = Path.Combine(outside, "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, link, overwrite: true);
        RequireFileSymbolicLink(link, gameFile);

        Assert.False(destination.TryDelete());

        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Assert.Equal([7, 7, 7], File.ReadAllBytes(gameFile));
    }

    [Fact]
    public void TryDeleteReturnsFalseForADirectory()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(NewFolder("outside"), "blocked.png");
        Directory.CreateDirectory(target);
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);

        Assert.False(destination.TryDelete());

        Assert.True(Directory.Exists(target));
    }

    [Fact]
    public void WriteAllBytesPublishesTheCompleteFile()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(_scratch, "exports", "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);

        destination.WriteAllBytes([1, 2, 3, 4]);

        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(
            _scratch, ".apts-*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void WriteAllBytesHonoursNoOverwrite()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(_scratch, "out.png");
        File.WriteAllBytes(target, [9, 9, 9]);
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: false);

        AtomicFileCollisionException error = Assert.Throws<AtomicFileCollisionException>(
            () => destination.WriteAllBytes([1, 2, 3]));

        Assert.Equal(target, error.TargetPath);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_scratch, ".apts-*.tmp"));
    }

    [Fact]
    public void WriteAllBytesRevalidatesAnAncestorThatBecameAGameJunction()
    {
        string gameRoot = NewFolder("game");
        string sub = NewFolder(Path.Combine("game", "sub"));
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);

        Directory.Delete(outside);
        RequireJunction(outside, sub);
        int authorityCalls = 0;

        Assert.Throws<UnauthorizedAccessException>(
            () => destination.WriteAllBytes(
                [1, 2, 3],
                beforeCommit: null,
                beforeMove: () =>
                {
                    authorityCalls++;
                    return null;
                }));

        Assert.Equal(0, authorityCalls);
        Assert.False(File.Exists(Path.Combine(sub, "out.png")));
        Assert.Empty(Directory.EnumerateFiles(gameRoot, ".apts-*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void WriteAllBytesHonoursCancellationBeforeCommit()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        int authorityCalls = 0;

        Assert.Throws<OperationCanceledException>(
            () => destination.WriteAllBytes(
                [1, 2, 3],
                beforeCommit: null,
                beforeMove: () =>
                {
                    authorityCalls++;
                    return null;
                },
                cancellationToken: cancellation.Token));

        Assert.Equal(0, authorityCalls);
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.EnumerateFiles(outside, ".apts-*.tmp"));
    }

    [Fact]
    public void WriteAllBytesGrantsAndReleasesTheMoveAuthority()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);
        bool authorized = false;
        bool released = false;

        destination.WriteAllBytes(
            [1, 2, 3],
            beforeCommit: null,
            beforeMove: () =>
            {
                authorized = true;
                return new DisposeProbe(() => released = true);
            });

        Assert.True(authorized);
        Assert.True(released);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
    }

    [Fact]
    public void RejectsMalformedGameRootAsAnArgument()
    {
        string malformedRoot = Path.Combine(_scratch, "bad\0root");
        string target = Path.Combine(_scratch, "out.png");

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => OutputDestination.Create(malformedRoot, target, overwrite: true));

        Assert.False(File.Exists(target));
    }

    [Fact]
    public void WriteAllBytesReplacesAnOutsideFileLinkWithoutTouchingItsTarget()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "target.bin");
        File.WriteAllBytes(target, [9, 9, 9]);
        string link = Path.Combine(outside, "out.png");
        RequireFileSymbolicLink(link, target);
        OutputDestination destination = OutputDestination.Create(gameRoot, link, overwrite: true);

        destination.WriteAllBytes([1, 2, 3]);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(link));
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0);
    }

    [Fact]
    public void WriteAllBytesReplacesADanglingFileLink()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string missingTarget = Path.Combine(outside, "missing-target.bin");
        string link = Path.Combine(outside, "out.png");
        RequireFileSymbolicLink(link, missingTarget);
        OutputDestination destination = OutputDestination.Create(gameRoot, link, overwrite: true);

        destination.WriteAllBytes([1, 2, 3]);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(link));
        Assert.False(File.Exists(missingTarget));
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0);
    }

    [Fact]
    public void MoveFailureCleansTheOwnedTemp()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string blocked = Path.Combine(outside, "blocked.png");
        Directory.CreateDirectory(blocked);
        OutputDestination destination = OutputDestination.Create(gameRoot, blocked, overwrite: true);

        Assert.Throws<UnauthorizedAccessException>(
            () => destination.WriteAllBytes([1, 2, 3]));

        Assert.True(Directory.Exists(blocked));
        Assert.Empty(Directory.EnumerateFiles(outside, ".apts-*.tmp"));
    }

    [Fact]
    public void WriteStreamPublishesTheCompleteFile()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(_scratch, "exports", "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);

        destination.WriteStream(stream => stream.Write([1, 2, 3, 4]));

        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(
            _scratch, ".apts-*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void WriteStreamRunsBeforeCommitTwiceAndKeepsTheWriterBetweenThem()
    {
        string gameRoot = NewFolder("game");
        string target = Path.Combine(_scratch, "exports", "ordered.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);
        List<string> order = [];
        int checks = 0;

        destination.WriteStream(
            stream =>
            {
                order.Add("write");
                stream.WriteByte(1);
            },
            beforeCommit: () => order.Add($"check{++checks}"),
            beforeMove: () =>
            {
                order.Add("authorize");
                return new DisposeProbe(() => order.Add("release"));
            });

        Assert.Equal(["check1", "write", "check2", "authorize", "release"], order);
        Assert.Equal([1], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_scratch, ".apts-*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void WriteStreamSecondCommitCheckFailurePreservesTheTarget()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "out.png");
        File.WriteAllBytes(target, [9, 9, 9]);
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);
        int checks = 0;

        Assert.Throws<IOException>(
            () => destination.WriteStream(
                stream => stream.WriteByte(1),
                beforeCommit: () =>
                {
                    if (++checks == 2)
                    {
                        throw new IOException("injected commit check failure");
                    }
                }));

        Assert.Equal(2, checks);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(outside, ".apts-*.tmp"));
    }

    [Fact]
    public void WriteStreamWriterFailurePreservesTheTargetAndDeletesTheTemp()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "out.png");
        File.WriteAllBytes(target, [9, 9, 9]);
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);

        Assert.Throws<InvalidOperationException>(
            () => destination.WriteStream(
                _ => throw new InvalidOperationException("injected writer failure")));

        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(outside, ".apts-*.tmp"));
    }

    [Fact]
    public void WriteStreamHonoursNoOverwrite()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "out.png");
        File.WriteAllBytes(target, [9, 9, 9]);
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: false);

        AtomicFileCollisionException error = Assert.Throws<AtomicFileCollisionException>(
            () => destination.WriteStream(stream => stream.WriteByte(1)));

        Assert.Equal(target, error.TargetPath);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(outside, ".apts-*.tmp"));
    }

    [Fact]
    public void WriteStreamHonoursCancellationBeforeTempCreation()
    {
        string gameRoot = NewFolder("game");
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        bool wrote = false;

        Assert.Throws<OperationCanceledException>(
            () => destination.WriteStream(
                _ => wrote = true,
                cancellationToken: cancellation.Token));

        Assert.False(wrote);
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.EnumerateFiles(outside, ".apts-*.tmp"));
    }

    [Fact]
    public void WriteStreamRevalidatesAnAncestorThatBecameAGameJunction()
    {
        string gameRoot = NewFolder("game");
        string sub = NewFolder(Path.Combine("game", "sub"));
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "out.png");
        OutputDestination destination = OutputDestination.Create(gameRoot, target, overwrite: true);

        Directory.Delete(outside);
        RequireJunction(outside, sub);
        bool wrote = false;
        int authorityCalls = 0;

        Assert.Throws<UnauthorizedAccessException>(
            () => destination.WriteStream(
                _ => wrote = true,
                beforeMove: () =>
                {
                    authorityCalls++;
                    return null;
                }));

        Assert.False(wrote);
        Assert.Equal(0, authorityCalls);
        Assert.False(File.Exists(Path.Combine(sub, "out.png")));
        Assert.Empty(Directory.EnumerateFiles(gameRoot, ".apts-*.tmp", SearchOption.AllDirectories));
    }

    private sealed class DisposeProbe : IDisposable
    {
        private readonly Action _onDispose;

        public DisposeProbe(Action onDispose) => _onDispose = onDispose;

        public void Dispose() => _onDispose();
    }

    private string NewFolder(string relative)
    {
        string full = Path.Combine(_scratch, relative);
        Directory.CreateDirectory(full);
        return full;
    }

    private void DeleteDirectoryLinks()
    {
        for (int index = _directoryLinks.Count - 1; index >= 0; index--)
        {
            try
            {
                Directory.Delete(_directoryLinks[index]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        _directoryLinks.Clear();
    }

    private void DeleteFileLinks()
    {
        for (int index = _fileLinks.Count - 1; index >= 0; index--)
        {
            try
            {
                File.Delete(_fileLinks[index]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        _fileLinks.Clear();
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
