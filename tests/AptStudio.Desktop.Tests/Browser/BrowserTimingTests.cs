// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

[CollectionDefinition("BrowserTiming", DisableParallelization = true)]
public sealed class BrowserTimingCollection
{
}

// The static timing configuration is shared with cache and fault-path timing
// call sites, so these tests run in their own non-parallel collection and reset
// the static state in Dispose.
[Collection("BrowserTiming")]
public sealed class BrowserTimingTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "apts-timing-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _directoryLinks = [];
    private readonly List<string> _fileLinks = [];

    public BrowserTimingTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        BrowserTiming.Configure(null, null, null);
        DeleteLinks(_fileLinks, directory: false);
        DeleteLinks(_directoryLinks, directory: true);
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void PathInsideGameIsDisabledAndWritesNothing()
    {
        string gameRoot = NewGameRoot();
        string path = Path.Combine(gameRoot, "timing.log");

        BrowserTiming.Configure(gameRoot, "1", path);

        Assert.NotNull(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("must not be written");
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void FinalFileLinkIsNotFollowed()
    {
        string gameRoot = NewGameRoot();
        string target = Path.Combine(_root, "target.log");
        File.WriteAllText(target, "sentinel");
        string link = Path.Combine(_root, "timing.log");
        RequireFileSymbolicLink(link, target);

        BrowserTiming.Configure(gameRoot, "1", link);

        Assert.NotNull(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("must not be written");
        Assert.Equal("sentinel", File.ReadAllText(target));
    }

    [Fact]
    public void RelativePathIsDisabled()
    {
        string relative = "apts-timing-relative-" + Guid.NewGuid().ToString("N") + ".log";

        BrowserTiming.Configure(NewGameRoot(), "1", relative);

        Assert.NotNull(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("must not be written");
        Assert.False(File.Exists(relative));
        Assert.False(File.Exists(Path.GetFullPath(relative)));
    }

    [Fact]
    public void AbsoluteOutsidePathAppends()
    {
        string path = Path.Combine(_root, "timing.log");

        BrowserTiming.Configure(NewGameRoot(), "1", path);

        Assert.Null(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("first");
        BrowserTiming.Write("second");
        string[] lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.Matches(@"^\d{2}:\d{2}:\d{2}\.\d{3} first$", lines[0]);
        Assert.Matches(@"^\d{2}:\d{2}:\d{2}\.\d{3} second$", lines[1]);
    }

    [Theory]
    [InlineData("0")]
    [InlineData(null)]
    public void DisabledTimingCreatesNoFile(string? enabledValue)
    {
        string path = Path.Combine(_root, "timing.log");

        BrowserTiming.Configure(NewGameRoot(), enabledValue, path);

        Assert.Null(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("must not be written");
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void DisabledByValueHasNoConfigurationError()
    {
        BrowserTiming.Configure(NewGameRoot(), "0", Path.Combine(_root, "timing.log"));

        Assert.Null(BrowserTiming.ConfigurationError);
    }

    [Fact]
    public void ReconfigureSwitchesTheValidatedPath()
    {
        string gameRoot = NewGameRoot();
        string first = Path.Combine(_root, "first.log");
        string second = Path.Combine(_root, "second.log");

        BrowserTiming.Configure(gameRoot, "1", first);
        BrowserTiming.Write("one");
        BrowserTiming.Configure(gameRoot, "1", second);
        BrowserTiming.Write("two");

        Assert.Contains("one", File.ReadAllText(first));
        Assert.DoesNotContain("two", File.ReadAllText(first));
        Assert.Contains("two", File.ReadAllText(second));
        Assert.DoesNotContain("one", File.ReadAllText(second));
    }

    [Fact]
    public void AncestorJunctionIntoTheGameIsDisabled()
    {
        string gameRoot = NewGameRoot();
        string sub = Path.Combine(gameRoot, "sub");
        Directory.CreateDirectory(sub);
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        string path = Path.Combine(outside, "timing.log");
        Directory.Delete(outside);
        RequireJunction(outside, sub);

        BrowserTiming.Configure(gameRoot, "1", path);

        Assert.NotNull(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("must not be written");
        Assert.False(File.Exists(Path.Combine(sub, "timing.log")));
    }

    [Fact]
    public void WriteDoesNotFollowAFinalLinkReplacedAfterConfigure()
    {
        string path = Path.Combine(_root, "timing.log");
        string target = Path.Combine(_root, "target.log");
        File.WriteAllText(target, "sentinel");
        BrowserTiming.Configure(NewGameRoot(), "1", path);
        Assert.Null(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("first");
        File.Delete(path);
        RequireFileSymbolicLink(path, target);

        BrowserTiming.Write("must not reach the link target");

        Assert.Equal("sentinel", File.ReadAllText(target));
        Assert.True((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0);
        Assert.NotNull(BrowserTiming.WriteError);
    }

    [Fact]
    public void WriteDoesNotFollowAnAncestorReplacedWithAGameJunction()
    {
        string gameRoot = NewGameRoot();
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        string path = Path.Combine(outside, "timing.log");
        BrowserTiming.Configure(gameRoot, "1", path);
        Assert.Null(BrowserTiming.ConfigurationError);

        Directory.Delete(outside);
        RequireJunction(outside, gameRoot);
        BrowserTiming.Write("must not be written");

        Assert.False(File.Exists(Path.Combine(gameRoot, "timing.log")));
        Assert.NotNull(BrowserTiming.WriteError);
    }

    [Fact]
    public void SustainedWritesAreRateLimitedAndReportTheSuppressedCount()
    {
        string path = Path.Combine(_root, "timing.log");
        long now = 10_000;
        BrowserTiming.Configure(
            NewGameRoot(), "1", path, () => now, BrowserTiming.DefaultMaxFileBytes);

        for (int index = 0; index < BrowserTiming.MaxWritesPerSecond + 5; index++)
        {
            BrowserTiming.Write($"line {index}");
        }

        string[] limited = File.ReadAllLines(path);
        Assert.Equal(BrowserTiming.MaxWritesPerSecond, limited.Length);
        Assert.DoesNotContain(limited, line => line.Contains("suppressed", StringComparison.Ordinal));

        now += 1000;
        BrowserTiming.Write("after the window");

        string[] resumed = File.ReadAllLines(path);
        Assert.Equal(BrowserTiming.MaxWritesPerSecond + 1, resumed.Length);
        Assert.Contains("[suppressed 5]", resumed[^1], StringComparison.Ordinal);
        Assert.EndsWith("after the window", resumed[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void WritesRotateAtTheConfiguredSizeAndKeepOnePreviousFile()
    {
        string path = Path.Combine(_root, "timing.log");
        long now = 20_000;
        BrowserTiming.Configure(NewGameRoot(), "1", path, () => now, maxFileBytes: 400);
        string message = new('x', 120);

        for (int index = 0; index < 10; index++)
        {
            BrowserTiming.Write(message);
        }

        Assert.True(File.Exists(path));
        Assert.True(File.Exists(path + ".1"));
        Assert.False(File.Exists(path + ".2"));
        Assert.InRange(new FileInfo(path).Length, 1, 400);
        Assert.InRange(new FileInfo(path + ".1").Length, 1, 400);
    }

    [Fact]
    public void FailedAppendIsVisibleWithoutThrowing()
    {
        string nested = Path.Combine(_root, "missing", "timing.log");
        BrowserTiming.Configure(NewGameRoot(), "1", nested);
        Assert.Null(BrowserTiming.ConfigurationError);

        BrowserTiming.Write("missing parent");

        Assert.NotNull(BrowserTiming.WriteError);
        Assert.False(File.Exists(nested));
    }

    [Fact]
    public void OversizedLineIsRefusedAndVisible()
    {
        string path = Path.Combine(_root, "timing.log");
        BrowserTiming.Configure(NewGameRoot(), "1", path, () => 30_000, maxFileBytes: 128);

        BrowserTiming.Write(new string('x', 256));

        Assert.NotNull(BrowserTiming.WriteError);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ThrowingTraceListenerDoesNotEscapeConfigurationOrWrite()
    {
        string marker = "timing-listener-" + Guid.NewGuid().ToString("N");
        ThrowingTraceListener listener = new(marker);
        Trace.Listeners.Add(listener);
        try
        {
            BrowserTiming.Configure(NewGameRoot(), "1", "relative-" + marker);
            Assert.NotNull(BrowserTiming.ConfigurationError);

            string missing = Path.Combine(_root, "missing-" + marker, "timing.log");
            BrowserTiming.Configure(NewGameRoot(), "1", missing);
            Assert.Null(BrowserTiming.ConfigurationError);
            BrowserTiming.Write("probe");
            Assert.NotNull(BrowserTiming.WriteError);
        }
        finally
        {
            Trace.Listeners.Remove(listener);
            listener.Dispose();
        }

        Assert.True(listener.Invocations > 0, "the throwing listener was not invoked");
    }

    [Fact]
    public void RotationKeepsCompleteLinesInEachGeneration()
    {
        string path = Path.Combine(_root, "timing.log");
        long now = 25_000;
        BrowserTiming.Configure(NewGameRoot(), "1", path, () => now, maxFileBytes: 400);
        string message = new('x', 120);

        for (int index = 0; index < 10; index++)
        {
            BrowserTiming.Write(message);
        }

        string[] live = File.ReadAllLines(path);
        string[] previous = File.ReadAllLines(path + ".1");
        Assert.Equal(2, live.Length);
        Assert.Equal(2, previous.Length);
        Assert.All(live.Concat(previous), line =>
            Assert.Matches(@"^\d{2}:\d{2}:\d{2}\.\d{3} x{120}$", line));
    }

    [Fact]
    public void DanglingFinalLinkIsDisabled()
    {
        string missingTarget = Path.Combine(_root, "missing-target.log");
        string link = Path.Combine(_root, "timing.log");
        RequireFileSymbolicLink(link, missingTarget);

        BrowserTiming.Configure(NewGameRoot(), "1", link);

        Assert.NotNull(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("must not be written");
        Assert.False(File.Exists(missingTarget));
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NullOrWhitespaceRootIsDisabled(string? gameRoot)
    {
        string path = Path.Combine(_root, "timing.log");

        BrowserTiming.Configure(gameRoot, "1", path);

        Assert.NotNull(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("must not be written");
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void MalformedRootOrFilePathIsDisabled()
    {
        string path = Path.Combine(_root, "timing.log");
        string malformedRoot = Path.Combine(_root, "bad\0root");

        BrowserTiming.Configure(malformedRoot, "1", path);
        Assert.NotNull(BrowserTiming.ConfigurationError);
        BrowserTiming.Configure(NewGameRoot(), "1", path + "\0");
        Assert.NotNull(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("must not be written");
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ExistingDirectoryIsDisabled()
    {
        string directory = Path.Combine(_root, "timing.log");
        Directory.CreateDirectory(directory);

        BrowserTiming.Configure(NewGameRoot(), "1", directory);

        Assert.NotNull(BrowserTiming.ConfigurationError);
        BrowserTiming.Write("must not be written");
        Assert.True(Directory.Exists(directory));
        Assert.Empty(Directory.EnumerateFiles(directory));
    }

    [Fact]
    public void PublicEnvDisabledCreatesNoFile()
    {
        string? oldEnabled = Environment.GetEnvironmentVariable("APTSTUDIO_TIMING");
        string? oldFile = Environment.GetEnvironmentVariable("APTSTUDIO_TIMING_FILE");
        string path = Path.Combine(_root, "timing.log");
        try
        {
            Environment.SetEnvironmentVariable("APTSTUDIO_TIMING", "0");
            Environment.SetEnvironmentVariable("APTSTUDIO_TIMING_FILE", path);

            BrowserTiming.Configure(NewGameRoot());

            Assert.Null(BrowserTiming.ConfigurationError);
            BrowserTiming.Write("must not be written");
            Assert.False(File.Exists(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("APTSTUDIO_TIMING", oldEnabled);
            Environment.SetEnvironmentVariable("APTSTUDIO_TIMING_FILE", oldFile);
            BrowserTiming.Configure(null, null, null);
        }
    }

    [Fact]
    public void MissingFileIsCreatedByAppend()
    {
        string path = Path.Combine(_root, "timing.log");

        BrowserTiming.Configure(NewGameRoot(), "1", path);

        Assert.Null(BrowserTiming.ConfigurationError);
        Assert.False(File.Exists(path));
        BrowserTiming.Write("created");
        Assert.True(File.Exists(path));
        Assert.Contains("created", File.ReadAllText(path));

        string nested = Path.Combine(_root, "nested", "timing.log");
        BrowserTiming.Configure(NewGameRoot(), "1", nested);
        Assert.Null(BrowserTiming.ConfigurationError);
        Assert.False(Directory.Exists(Path.Combine(_root, "nested")));
        BrowserTiming.Write("missing parent");
        Assert.False(File.Exists(nested));
    }

    private string NewGameRoot()
    {
        string gameRoot = Path.Combine(_root, "game-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(gameRoot);
        return gameRoot;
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

        links.Clear();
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
        Assert.True(
            process.ExitCode == 0 && Directory.Exists(path),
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

    private sealed class ThrowingTraceListener : TraceListener
    {
        private readonly string _marker;
        private int _invocations;

        public ThrowingTraceListener(string marker) => _marker = marker;

        public int Invocations => Volatile.Read(ref _invocations);

        public override void Write(string? message)
        {
            if (message is not null && message.Contains(_marker, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _invocations);
                throw new InvalidOperationException("trace listener exploded");
            }
        }

        public override void WriteLine(string? message) => Write(message);
    }
}
