// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class AudioExportJobTests : IDisposable
{
    private readonly string _scratch = Path.Combine(
        Path.GetTempPath(),
        "aptstudio-audio-export-job",
        Guid.NewGuid().ToString("N"));
    private readonly List<string> _junctions = [];

    public AudioExportJobTests()
    {
        Directory.CreateDirectory(_scratch);
    }

    public void Dispose()
    {
        for (int index = _junctions.Count - 1; index >= 0; index--)
        {
            try
            {
                Directory.Delete(_junctions[index]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        try
        {
            Directory.Delete(_scratch, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task WritesBytesOutsideTheGameAndLeavesNoTemp()
    {
        string gameRoot = NewFolder("game");
        string output = NewFolder("output");
        string target = Path.Combine(output, "clip.ogg");
        OutputDestination destination = OutputDestination.Create(
            gameRoot, target, overwrite: true);

        await AudioExportJob.RunAsync(destination, [1, 2, 3, 4]);

        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(target));
        AssertNoTemp(output);
        Assert.Empty(Directory.EnumerateFiles(gameRoot));
    }

    [Fact]
    public async Task PreCanceledTokenDoesNotWriteOrCreateTemp()
    {
        string gameRoot = NewFolder("game");
        string output = NewFolder("output");
        string target = Path.Combine(output, "clip.ogg");
        OutputDestination destination = OutputDestination.Create(
            gameRoot, target, overwrite: true);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AudioExportJob.RunAsync(destination, [1, 2, 3], cancellation.Token));

        Assert.False(File.Exists(target));
        AssertNoTemp(output);
    }

    [Fact]
    public async Task RevalidatesAnAncestorThatBecameAGameJunction()
    {
        string gameRoot = NewFolder("game");
        string gameSub = NewFolder(Path.Combine("game", "sub"));
        string outside = NewFolder("outside");
        string target = Path.Combine(outside, "clip.ogg");
        OutputDestination destination = OutputDestination.Create(
            gameRoot, target, overwrite: true);

        Directory.Delete(outside);
        RequireJunction(outside, gameSub);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => AudioExportJob.RunAsync(destination, [1, 2, 3]));

        Assert.False(File.Exists(Path.Combine(gameSub, "clip.ogg")));
        AssertNoTemp(gameRoot);
        AssertNoTemp(gameSub);
    }

    [Fact]
    public async Task MoveFailurePreservesTheExistingTargetAndCleansTemp()
    {
        string gameRoot = NewFolder("game");
        string output = NewFolder("output");
        string target = Path.Combine(output, "blocked.ogg");
        Directory.CreateDirectory(target);
        OutputDestination destination = OutputDestination.Create(
            gameRoot, target, overwrite: true);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => AudioExportJob.RunAsync(destination, [1, 2, 3]));

        Assert.True(Directory.Exists(target));
        AssertNoTemp(output);
    }

    private string NewFolder(string relative)
    {
        string path = Path.Combine(_scratch, relative);
        Directory.CreateDirectory(path);
        return path;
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
        _junctions.Add(path);
        Assert.True(
            process.ExitCode == 0 && Directory.Exists(path),
            $"mklink /J failed for {path}: {process.StandardError.ReadToEnd()}");
    }

    private static void AssertNoTemp(string folder) =>
        Assert.Empty(Directory.EnumerateFiles(folder, ".apts-*.tmp", SearchOption.AllDirectories));
}
