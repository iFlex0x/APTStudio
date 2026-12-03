// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;

namespace AptStudio.Desktop.Tests;

public sealed class PoseScreenshotModeTests
{
    [Fact]
    public void FlagAfterPoseshotIsNotTheOutputPath()
    {
        WithFolder(folder =>
        {
            (int code, string _, string error) = Run(
                folder, "--poseshot", "--game", folder, "--skin", "1");

            Assert.Equal(1, code);
            Assert.False(File.Exists(Path.Combine(folder, "--game")));
            Assert.False(File.Exists(Path.Combine(folder, "--game.log")));
            Assert.Contains("Resonance.exe", error);
            Assert.False(File.Exists(Path.Combine(folder, "pose.png")));
            Assert.False(File.Exists(Path.Combine(folder, "pose.png.log")));
            Assert.Empty(Directory.GetFiles(folder));
        });
    }

    [Fact]
    public void ExistingImageSurvivesAFailedRun()
    {
        WithFolder(folder =>
        {
            string image = Path.Combine(folder, "keep.png");
            byte[] original = [0x89, 0x50, 0x4E, 0x47, 0x01];
            File.WriteAllBytes(image, original);

            (int code, string _, string error) = Run(
                folder, "--poseshot", "keep.png", "--game", folder, "--skin", "1");

            Assert.Equal(1, code);
            Assert.Equal(original, File.ReadAllBytes(image));
            Assert.Contains("Resonance.exe", error);
            Assert.False(File.Exists(image + ".log"));
            Assert.Equal([image], Directory.GetFiles(folder));
        });
    }

    [Fact]
    public void InvalidGameRootWithOutputInsideItWritesNothing()
    {
        WithFolder(fakeGame =>
        {
            // A partial install fails detection before the guard would run.
            string executable = Path.Combine(fakeGame, "Resonance.exe");
            File.WriteAllText(executable, "");

            WithFolder(work =>
            {
                string output = Path.Combine(fakeGame, "capture", "pose.png");
                (int code, string _, string error) = Run(
                    work, "--poseshot", output, "--game", fakeGame, "--skin", "1");

                Assert.Equal(1, code);
                Assert.Contains("DATAS", error);
                Assert.False(File.Exists(output));
                Assert.False(File.Exists(output + ".log"));
                Assert.False(Directory.Exists(Path.Combine(fakeGame, "capture")));
                Assert.Equal([executable], Directory.GetFileSystemEntries(fakeGame));
                Assert.Empty(Directory.GetFiles(work));
            });
        });
    }

    [Fact]
    public void RefusesOutputInsideTheGameFolderBeforeWritingAnything()
    {
        WithFolder(fakeGame =>
        {
            File.WriteAllText(Path.Combine(fakeGame, "Resonance.exe"), "");
            foreach (string name in new[] { "DATAS", "FONT", "LEVELS" })
            {
                Directory.CreateDirectory(Path.Combine(fakeGame, name));
            }

            WithFolder(work =>
            {
                string output = Path.Combine(fakeGame, "capture", "pose.png");
                (int code, string _, string error) = Run(
                    work, "--poseshot", output, "--game", fakeGame, "--skin", "1");

                Assert.Equal(1, code);
                Assert.Contains("inside the game folder", error);
                Assert.False(File.Exists(output));
                Assert.False(File.Exists(output + ".log"));
                Assert.False(Directory.Exists(Path.Combine(fakeGame, "capture")));
                Assert.Empty(Directory.GetFiles(work));
            });
        });
    }

    [Fact]
    public void SidecarFileLinkOutsideIsReplacedNotFollowed()
    {
        WithFolder(fakeGame =>
        {
            CreateFakeGame(fakeGame);
            WithFolder(work =>
            {
                string target = Path.Combine(work, "target.log");
                File.WriteAllText(target, "sentinel");
                string output = Path.Combine(work, "pose.png");
                RequireFileSymbolicLink(output + ".log", target);

                (int code, string _, string error) = Run(
                    work, "--poseshot", output, "--game", fakeGame);

                Assert.Equal(1, code);
                Assert.Equal(string.Empty, error);
                Assert.Equal("sentinel", File.ReadAllText(target));
                Assert.Equal(
                    "Pass --skin <hash>." + Environment.NewLine,
                    File.ReadAllText(output + ".log"));
                Assert.True(
                    (File.GetAttributes(output + ".log") & FileAttributes.ReparsePoint) == 0);
                Assert.False(File.Exists(output));
                Assert.Equal(2, Directory.GetFiles(work).Length);
            });
        });
    }

    [Fact]
    public void SidecarFileLinkIntoTheGameIsNotWritten()
    {
        WithFolder(fakeGame =>
        {
            CreateFakeGame(fakeGame);
            string sentinel = Path.Combine(fakeGame, "DATAS", "sentinel.log");
            File.WriteAllText(sentinel, "game-sentinel");
            WithFolder(work =>
            {
                string output = Path.Combine(work, "pose.png");
                RequireFileSymbolicLink(output + ".log", sentinel);

                (int code, string _, string error) = Run(
                    work, "--poseshot", output, "--game", fakeGame);

                Assert.Equal(1, code);
                Assert.Contains("Pass --skin <hash>.", error);
                Assert.Equal("game-sentinel", File.ReadAllText(sentinel));
                Assert.True(
                    (File.GetAttributes(output + ".log") & FileAttributes.ReparsePoint) != 0);
                Assert.False(File.Exists(output));
                Assert.Empty(Directory.EnumerateFiles(work, ".apts-*.tmp"));
                Assert.Empty(Directory.EnumerateFiles(
                    fakeGame, ".apts-*.tmp", SearchOption.AllDirectories));
            });
        });
    }

    [Fact]
    public void SidecarWriteFailureFallsBackToStderr()
    {
        WithFolder(fakeGame =>
        {
            CreateFakeGame(fakeGame);
            WithFolder(work =>
            {
                string output = Path.Combine(work, "pose.png");
                Directory.CreateDirectory(output + ".log");

                (int code, string _, string error) = Run(
                    work, "--poseshot", output, "--game", fakeGame);

                Assert.Equal(1, code);
                Assert.Contains("Pass --skin <hash>.", error);
                Assert.True(Directory.Exists(output + ".log"));
                Assert.False(File.Exists(output));
                Assert.Empty(Directory.EnumerateFiles(work, ".apts-*.tmp"));
            });
        });
    }

    [Fact]
    public void ImageLinkIntoTheGameIsRefusedBeforeWriting()
    {
        WithFolder(fakeGame =>
        {
            CreateFakeGame(fakeGame);
            string target = Path.Combine(fakeGame, "DATAS", "target.png");
            byte[] original = [9, 9, 9];
            File.WriteAllBytes(target, original);
            WithFolder(work =>
            {
                string output = Path.Combine(work, "pose.png");
                RequireFileSymbolicLink(output, target);

                (int code, string _, string error) = Run(
                    work, "--poseshot", output, "--game", fakeGame);

                Assert.Equal(1, code);
                Assert.Contains("inside the game folder", error);
                Assert.Equal(original, File.ReadAllBytes(target));
                Assert.True((File.GetAttributes(output) & FileAttributes.ReparsePoint) != 0);
                Assert.False(File.Exists(output + ".log"));
                Assert.Empty(Directory.EnumerateFiles(work, ".apts-*.tmp"));
                Assert.Empty(Directory.EnumerateFiles(
                    fakeGame, ".apts-*.tmp", SearchOption.AllDirectories));
            });
        });
    }

    [Fact]
    public void DistinctBodyErrorsReportsUnavailableOccurrencesInMixedSets()
    {
        DpcEntry row = new(1, AssetClass.Skin, 0, 300, 132, 0, 132, 0, 0);
        AssetEntry available = new("A.DPC", "A.DPC", false, row, null, null);
        AssetEntry unavailable = new(
            "B.DPC",
            "COMMON.DPC",
            true,
            row,
            null,
            "B.DPC: COMMON.DPC was not found.");

        List<string> errors = PoseScreenshotMode.DistinctBodyErrors(
            [available, unavailable, unavailable]);

        Assert.Equal(["B.DPC: COMMON.DPC was not found."], errors);
    }

    [Fact]
    public void PublishScreenshotWritesExactBytes()
    {
        WithFolder(root =>
        {
            string gameRoot = NewFakeGameRoot(root);
            string output = Path.Combine(root, "pose.png");
            OutputDestination image = OutputDestination.Create(gameRoot, output, overwrite: true);
            byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

            PoseScreenshotMode.PublishScreenshot(png, image);

            Assert.Equal(png, File.ReadAllBytes(output));
            Assert.False(File.Exists(output + ".log"));
        });
    }

    [Fact]
    public void PublishScreenshotKeepsTheStaleLogWhenTheImageMoveFails()
    {
        WithFolder(root =>
        {
            string gameRoot = NewFakeGameRoot(root);
            string output = Path.Combine(root, "blocked.png");
            Directory.CreateDirectory(output);
            string staleLog = output + ".log";
            File.WriteAllText(staleLog, "stale");
            OutputDestination image = OutputDestination.Create(gameRoot, output, overwrite: true);

            Assert.Throws<UnauthorizedAccessException>(
                () => PoseScreenshotMode.PublishScreenshot([1, 2, 3], image));

            Assert.Equal("stale", File.ReadAllText(staleLog));
            Assert.True(Directory.Exists(output));
            Assert.Empty(Directory.EnumerateFiles(root, ".apts-*.tmp"));
        });
    }

    [Fact]
    public void PublishScreenshotLeavesADirectoryAtTheSidecarPathUntouched()
    {
        WithFolder(root =>
        {
            string gameRoot = NewFakeGameRoot(root);
            string output = Path.Combine(root, "pose.png");
            Directory.CreateDirectory(output + ".log");
            OutputDestination image = OutputDestination.Create(gameRoot, output, overwrite: true);
            byte[] png = [1, 2, 3];

            PoseScreenshotMode.PublishScreenshot(png, image);

            Assert.Equal(png, File.ReadAllBytes(output));
            Assert.True(Directory.Exists(output + ".log"));
        });
    }

    [Fact]
    public void PublishScreenshotReplacesAnOutsideImageLinkWithoutTouchingItsTarget()
    {
        WithFolder(root =>
        {
            string gameRoot = NewFakeGameRoot(root);
            byte[] original = [9, 9, 9];
            string target = Path.Combine(root, "target.png");
            File.WriteAllBytes(target, original);
            string output = Path.Combine(root, "pose.png");
            RequireFileSymbolicLink(output, target);
            OutputDestination image = OutputDestination.Create(gameRoot, output, overwrite: true);
            byte[] png = [1, 2, 3];

            PoseScreenshotMode.PublishScreenshot(png, image);

            Assert.Equal(png, File.ReadAllBytes(output));
            Assert.Equal(original, File.ReadAllBytes(target));
            Assert.True((File.GetAttributes(output) & FileAttributes.ReparsePoint) == 0);
        });
    }

    [Fact]
    public void PublishScreenshotPreservesAnUnrelatedStaleLogOnSuccess()
    {
        WithFolder(root =>
        {
            string gameRoot = NewFakeGameRoot(root);
            string output = Path.Combine(root, "pose.png");
            File.WriteAllText(output + ".log", "stale");
            OutputDestination image = OutputDestination.Create(gameRoot, output, overwrite: true);
            byte[] png = [1, 2, 3];

            PoseScreenshotMode.PublishScreenshot(png, image);

            Assert.Equal(png, File.ReadAllBytes(output));
            Assert.Equal("stale", File.ReadAllText(output + ".log"));
        });
    }

    [Theory]
    [InlineData("--shot")]
    [InlineData("--SHOT")]
    [InlineData("--Shot")]
    [InlineData("--skeletonshot")]
    [InlineData("--SKELETONSHOT")]
    [InlineData("--SkeletonShot")]
    [InlineData("--animskinshot")]
    [InlineData("--ANIMSKINSHOT")]
    [InlineData("--AnimSkinShot")]
    public void RetiredScreenshotSwitchReturnsUnsupportedCodeWithoutWriting(
        string argument)
    {
        WithFolder(folder =>
        {
            // A modal dialog would keep the process alive until the helper timeout.
            (int code, string output, string error) = Run(folder, argument);

            Assert.Equal(2, code);
            Assert.Equal(string.Empty, output);
            Assert.Equal(ExpectedRetirementMessage(argument), error);
            Assert.Empty(Directory.GetFileSystemEntries(folder));
        });
    }

    [Fact]
    public void RetiredScreenshotSwitchDoesNotFallThroughToPoseMode()
    {
        WithFolder(folder =>
        {
            (int code, string output, string error) = Run(
                folder, "--shot", "--game", folder, "--skin", "1", "pose.png");

            Assert.Equal(2, code);
            Assert.Equal(string.Empty, output);
            Assert.Equal(ExpectedRetirementMessage("--shot"), error);
            Assert.Empty(Directory.GetFileSystemEntries(folder));
        });
    }

    private static string ExpectedRetirementMessage(string argument) =>
        $"{argument} was retired. Use --poseshot [output.png] " +
        "--game \"<game-folder>\" --skin <hash> to capture a skin pose, " +
        "or open APTStudio and capture the window." + Environment.NewLine;

    private static (int Code, string Output, string Error) Run(
        string workingDirectory, params string[] args) =>
        ProcessTestRunner.RunDesktop(workingDirectory, args);

    private static void WithFolder(Action<string> action)
    {
        string folder = Path.Combine(
            Path.GetTempPath(), "aptstudio-poseshot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            action(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static string NewFakeGameRoot(string folder)
    {
        string gameRoot = Path.Combine(folder, "game");
        Directory.CreateDirectory(gameRoot);
        return gameRoot;
    }

    private static void CreateFakeGame(string folder)
    {
        File.WriteAllText(Path.Combine(folder, "Resonance.exe"), "");
        foreach (string name in new[] { "DATAS", "FONT", "LEVELS" })
        {
            Directory.CreateDirectory(Path.Combine(folder, name));
        }
    }

    private static void RequireFileSymbolicLink(string path, string target)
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
    }
}
