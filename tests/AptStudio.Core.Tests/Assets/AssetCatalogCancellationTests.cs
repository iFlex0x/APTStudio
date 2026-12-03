// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Assets;

public sealed class AssetCatalogCancellationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));

    public AssetCatalogCancellationTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "DATAS"));
        Directory.CreateDirectory(Path.Combine(_root, "FONT"));
        Directory.CreateDirectory(Path.Combine(_root, "LEVELS"));
        File.WriteAllBytes(Path.Combine(_root, "Resonance.exe"), []);
    }

    public void Dispose()
    {
        RemoveJunctions(_root);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void CancellationFromDirectoryEnteredThrowsWithoutReturningFiles()
    {
        string first = CreateDir("FIRST");
        CreateDir("SECOND");
        using CancellationTokenSource cancellation = new();
        List<CatalogFailure> failures = new();
        List<string>? files = null;
        List<string> entered = new();

        Assert.Throws<OperationCanceledException>(() =>
            files = AssetFileEnumeration.EnumerateDpcFiles(
                _root,
                ["FIRST", "SECOND"],
                failures,
                cancellation.Token,
                directory =>
                {
                    entered.Add(directory);
                    cancellation.Cancel();
                }));

        Assert.Null(files);
        Assert.Empty(failures);
        Assert.Equal([first], entered);
    }

    [Fact]
    public void CancellationAfterFinalDirectoryEnteredThrowsWithoutReturningFiles()
    {
        using CancellationTokenSource cancellation = new();
        List<CatalogFailure> failures = new();
        List<string>? files = null;
        int entered = 0;

        Assert.Throws<OperationCanceledException>(() =>
            files = AssetFileEnumeration.EnumerateDpcFiles(
                _root,
                ["DATAS"],
                failures,
                cancellation.Token,
                _ =>
                {
                    entered++;
                    cancellation.Cancel();
                }));

        Assert.Null(files);
        Assert.Empty(failures);
        Assert.Equal(1, entered);
    }

    [Fact]
    public void PreCancelledTokenThrowsBeforeDirectoryEntered()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        List<CatalogFailure> failures = new();
        bool entered = false;

        Assert.Throws<OperationCanceledException>(() => AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["DATAS"],
            failures,
            cancellation.Token,
            _ => entered = true));

        Assert.False(entered);
        Assert.Empty(failures);
    }

    [Fact]
    public void DirectoryEnteredFailurePropagatesAndLeavesFailuresUntouched()
    {
        List<CatalogFailure> failures = [new CatalogFailure("sentinel", "sentinel")];

        Assert.Throws<UnauthorizedAccessException>(() => AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["DATAS"],
            failures,
            CancellationToken.None,
            _ => throw new UnauthorizedAccessException("directory callback failed")));

        CatalogFailure failure = Assert.Single(failures);
        Assert.Equal("sentinel", failure.Path);
        Assert.Equal("sentinel", failure.Message);
    }

    [Fact]
    public void DeletingChildDirectoryInsideCallbackIsSilentSkip()
    {
        string tree = CreateDir("TREE");
        string gone = CreateDir("TREE", "gone");
        File.WriteAllBytes(Path.Combine(gone, "GONE.DPC"), []);
        CreateDir("TREE", "keep");
        string kept = WriteFile("TREE", "keep", "KEEP.DPC");
        CreateDir("SECOND");
        string second = WriteFile("SECOND", "SECOND.DPC");
        List<CatalogFailure> failures = new();

        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["TREE", "SECOND"],
            failures,
            CancellationToken.None,
            directory =>
            {
                if (string.Equals(directory, gone, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Delete(gone, recursive: true);
                }
            });

        Assert.Equal([second, kept], files);
        Assert.Empty(failures);
        Assert.DoesNotContain(
            files,
            file => file.EndsWith("GONE.DPC", StringComparison.OrdinalIgnoreCase));
        Assert.True(Directory.Exists(tree));
    }

    [Fact]
    public void DeletingConfiguredRootAfterInitialProbeIsSilentSkip()
    {
        string first = CreateDir("FIRST");
        File.WriteAllBytes(Path.Combine(first, "FIRST.DPC"), []);
        CreateDir("SECOND");
        string second = WriteFile("SECOND", "SECOND.DPC");
        List<CatalogFailure> failures = new();

        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["FIRST", "SECOND"],
            failures,
            CancellationToken.None,
            directory =>
            {
                if (string.Equals(directory, first, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Delete(first, recursive: true);
                }
            });

        Assert.Equal([second], files);
        Assert.Empty(failures);
    }

    [Fact]
    public void ReplacingChildDirectoryWithFileInsideCallbackReportsOneReadFailure()
    {
        CreateDir("TREE");
        string child = CreateDir("TREE", "child");
        CreateDir("TREE", "keep");
        string kept = WriteFile("TREE", "keep", "KEEP.DPC");
        CreateDir("SECOND");
        string second = WriteFile("SECOND", "SECOND.DPC");
        List<CatalogFailure> failures = new();

        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["TREE", "SECOND"],
            failures,
            CancellationToken.None,
            directory =>
            {
                if (string.Equals(directory, child, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Delete(child, recursive: true);
                    File.WriteAllBytes(child, []);
                }
            });

        Assert.Equal([second, kept], files);
        CatalogFailure failure = Assert.Single(failures);
        Assert.Equal(child, failure.Path);
        Assert.Equal(CatalogFailureKind.Read, failure.Kind);
        Assert.StartsWith($"{child} could not be enumerated:", failure.Message);
    }

    [Fact]
    public void NestedArchivesAcrossRootsSortOrdinalIgnoreCaseAndMatchLowercaseExtension()
    {
        CreateDir("A", "nested");
        CreateDir("B", "nested");
        WriteFile("A", "Zeta.DPC");
        WriteFile("A", "alpha.dpc");
        WriteFile("A", "nested", "Middle.DPC");
        WriteFile("A", "notes.txt");
        WriteFile("B", "beta.DPC");
        WriteFile("B", "nested", "gamma.dpc");
        WriteFile("B", "nested", "data.bin");

        List<CatalogFailure> failures = new();
        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["A", "B"],
            failures,
            CancellationToken.None);

        Assert.Empty(failures);
        Assert.Equal(
            [
                Path.Combine(_root, "A", "alpha.dpc"),
                Path.Combine(_root, "A", "nested", "Middle.DPC"),
                Path.Combine(_root, "A", "Zeta.DPC"),
                Path.Combine(_root, "B", "beta.DPC"),
                Path.Combine(_root, "B", "nested", "gamma.dpc"),
            ],
            files);
    }

    [Fact]
    public void MissingAndFileRootsAreSkippedWithoutFailures()
    {
        CreateDir("PRESENT");
        string archive = WriteFile("PRESENT", "PRESENT.DPC");
        File.WriteAllBytes(Path.Combine(_root, "NOTADIR.DPC"), []);
        List<CatalogFailure> failures = new();

        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["MISSING", "NOTADIR.DPC", "PRESENT"],
            failures,
            CancellationToken.None);

        Assert.Equal([archive], files);
        Assert.Empty(failures);
    }

    [Fact]
    public void StaticReparsePointSubdirectoriesAreSkipped()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("NTFS junctions require Windows.");
        }

        string assets = CreateDir("ASSETS");
        string outside = CreateDir("OUTSIDE");
        string visible = WriteFile("ASSETS", "VISIBLE.DPC");
        WriteFile("OUTSIDE", "HIDDEN.DPC");
        string link = Path.Combine(assets, "link");
        string cycle = Path.Combine(assets, "cycle");
        CreateJunction(link, outside);
        CreateJunction(cycle, assets);

        List<CatalogFailure> failures = new();
        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["ASSETS"],
            failures,
            CancellationToken.None);

        Assert.Equal([visible], files);
        Assert.Equal(2, failures.Count);
        AssertSkipped(failures, link);
        AssertSkipped(failures, cycle);
        Assert.DoesNotContain(
            files,
            file => file.EndsWith("HIDDEN.DPC", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AnchorReparsePointsAreTraversed()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("NTFS junctions require Windows.");
        }

        string game = CreateDir("REAL_GAME");
        CreateDir("REAL_GAME", "DATAS");
        WriteFile("REAL_GAME", "DATAS", "ROOT.DPC");
        string gameLink = Path.Combine(_root, "GAME_LINK");
        CreateJunction(gameLink, game);

        List<CatalogFailure> gameFailures = new();
        List<string> gameFiles = AssetFileEnumeration.EnumerateDpcFiles(
            gameLink,
            ["DATAS"],
            gameFailures,
            CancellationToken.None);

        Assert.Equal([Path.Combine(gameLink, "DATAS", "ROOT.DPC")], gameFiles);
        Assert.Empty(gameFailures);

        string assets = CreateDir("REAL_ASSETS");
        WriteFile("REAL_ASSETS", "ASSET.DPC");
        string assetLink = Path.Combine(_root, "ASSET_LINK");
        CreateJunction(assetLink, assets);
        string outside = CreateDir("ANCHOR_OUTSIDE");
        WriteFile("ANCHOR_OUTSIDE", "HIDDEN.DPC");
        string nested = Path.Combine(assetLink, "nested");
        CreateJunction(nested, outside);

        List<CatalogFailure> assetFailures = new();
        List<string> assetFiles = AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["ASSET_LINK"],
            assetFailures,
            CancellationToken.None);

        Assert.Equal([Path.Combine(assetLink, "ASSET.DPC")], assetFiles);
        CatalogFailure skipped = Assert.Single(assetFailures);
        Assert.Equal(nested, skipped.Path, ignoreCase: true);
        Assert.Equal(CatalogFailureKind.Skipped, skipped.Kind);
        Assert.StartsWith(
            $"Skipped reparse-point directory (not traversed): '{nested}'",
            skipped.Message);
        Assert.DoesNotContain(
            assetFiles,
            file => file.EndsWith("HIDDEN.DPC", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SwappingDirectoryToReparsePointInsideCallbackIsSkipped()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("NTFS junctions require Windows.");
        }

        string assets = CreateDir("ASSETS");
        string swap = CreateDir("ASSETS", "swap");
        WriteFile("ASSETS", "swap", "SWAP.DPC");
        string outside = CreateDir("OUTSIDE");
        WriteFile("OUTSIDE", "HIDDEN.DPC");
        bool swapped = false;
        List<CatalogFailure> failures = new();

        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            _root,
            ["ASSETS"],
            failures,
            CancellationToken.None,
            directory =>
            {
                if (string.Equals(directory, swap, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Delete(swap, recursive: true);
                    CreateJunction(swap, outside);
                    swapped = true;
                }
            });

        Assert.True(swapped);
        Assert.Empty(files);
        CatalogFailure skipped = Assert.Single(failures);
        Assert.Equal(swap, skipped.Path, ignoreCase: true);
        Assert.Equal(CatalogFailureKind.Skipped, skipped.Kind);
        Assert.StartsWith(
            $"Skipped reparse-point directory (not traversed): '{swap}'",
            skipped.Message);
        Assert.DoesNotContain(
            files,
            file => file.EndsWith("HIDDEN.DPC", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            files,
            file => file.EndsWith("SWAP.DPC", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FailureListIsUnchangedWhenCancelledAfterEarlierDirectoryFailure()
    {
        CreateDir("A");
        string bad = CreateDir("A", "bad");
        File.WriteAllBytes(Path.Combine(bad, "BAD.DPC"), []);
        CreateDir("B");
        string later = CreateDir("B", "later");
        using CancellationTokenSource cancellation = new();
        List<CatalogFailure> failures = [new CatalogFailure("sentinel", "sentinel")];
        List<string>? files = null;

        Assert.Throws<OperationCanceledException>(() =>
            files = AssetFileEnumeration.EnumerateDpcFiles(
                _root,
                ["A", "B"],
                failures,
                cancellation.Token,
                directory =>
                {
                    if (string.Equals(directory, bad, StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.Delete(bad, recursive: true);
                        File.WriteAllBytes(bad, []);
                    }
                    else if (string.Equals(directory, later, StringComparison.OrdinalIgnoreCase))
                    {
                        cancellation.Cancel();
                    }
                }));

        Assert.Null(files);
        CatalogFailure sentinel = Assert.Single(failures);
        Assert.Equal("sentinel", sentinel.Path);
        Assert.Equal("sentinel", sentinel.Message);
    }

    [Fact]
    public void ProgressCancellationBeforeMalformedArchiveOpenThrows()
    {
        File.WriteAllBytes(Path.Combine(_root, "DATAS", "BAD.DPC"), new byte[16]);
        using CancellationTokenSource cancellation = new();

        Assert.Throws<OperationCanceledException>(() => AssetCatalog.Load(
            Detect(), new CancellingProgress(cancellation), cancellation.Token));
    }

    private static void AssertSkipped(List<CatalogFailure> failures, string directory)
    {
        CatalogFailure failure = Assert.Single(
            failures,
            item => string.Equals(item.Path, directory, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CatalogFailureKind.Skipped, failure.Kind);
        Assert.StartsWith(
            $"Skipped reparse-point directory (not traversed): '{directory}'",
            failure.Message);
    }

    private static void RemoveJunctions(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (string subdirectory in Directory.EnumerateDirectories(
            directory, "*", SearchOption.TopDirectoryOnly))
        {
            if ((File.GetAttributes(subdirectory) & FileAttributes.ReparsePoint) != 0)
            {
                // Remove the link itself; deleting the root recursively cannot do
                // this reliably when the link targets an ancestor of the link.
                Directory.Delete(subdirectory);
            }
            else
            {
                RemoveJunctions(subdirectory);
            }
        }
    }

    private static void CreateJunction(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("NTFS junctions require Windows.");
        }

        using Process process = new()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/d /c mklink /J \"{linkPath}\" \"{targetPath}\"",
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            },
        };

        process.Start();
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(
            process.ExitCode == 0 && Directory.Exists(linkPath),
            $"mklink /J could not create '{linkPath}' -> '{targetPath}' " +
            $"(exit {process.ExitCode}): {output}");
        FileAttributes attributes = File.GetAttributes(linkPath);
        Assert.True(
            (attributes & FileAttributes.ReparsePoint) != 0,
            $"mklink /J did not create a reparse point at '{linkPath}' " +
            $"(attributes {attributes}): {output}");
    }

    private string CreateDir(params string[] parts) =>
        Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    private string WriteFile(params string[] parts)
    {
        string path = Path.Combine([_root, .. parts]);
        File.WriteAllBytes(path, []);
        return path;
    }

    private GameProfile Detect()
    {
        Assert.True(GameProfile.TryDetect(_root, out GameProfile? profile, out string? error), error);
        return Assert.IsType<GameProfile>(profile);
    }

    private sealed class CancellingProgress : IProgress<CatalogProgress>
    {
        private readonly CancellationTokenSource _cancellation;

        public CancellingProgress(CancellationTokenSource cancellation) =>
            _cancellation = cancellation;

        public void Report(CatalogProgress value) => _cancellation.Cancel();
    }
}
