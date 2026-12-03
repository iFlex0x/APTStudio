// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Text;
using AptStudio.Core.Games;

namespace AptStudio.Desktop.Browser;

// Timing is opt-in and best effort. Configure validates the destination once,
// and every accepted write revalidates it before opening the append stream:
// a final link or an ancestor that now resolves inside the game is refused
// instead of redirecting the write. The check is still path-only, so a
// replacement between that check and the append is not detected; see
// GameFolderGuard. The live log is capped and one previous generation is
// retained, and sustained bursts are rate limited so a UI or worker path
// cannot append without bound.
internal static class BrowserTiming
{
    internal const int MaxWritesPerSecond = 120;
    internal const long DefaultMaxFileBytes = 4 * 1024 * 1024;

    private const string DefaultFileName = "aptstudio-browser-timing.log";

    private static readonly object Gate = new();
    private static bool _enabled;
    private static string? _gameRoot;
    private static string? _filePath;
    private static long _maxFileBytes = DefaultMaxFileBytes;
    private static Func<long> _clock = static () => Environment.TickCount64;
    private static long _windowStart;
    private static int _writesInWindow;
    private static int _suppressedWrites;
    private static bool _writeErrorReported;

    internal static string? ConfigurationError { get; private set; }

    // A failed append does not throw into the instrumented path. The latest
    // failure is retained here and reported once through Trace so it is visible
    // without turning optional timing into a product failure.
    internal static string? WriteError { get; private set; }

    public static void Configure(string? gameRoot) =>
        Configure(
            gameRoot,
            Environment.GetEnvironmentVariable("APTSTUDIO_TIMING"),
            Environment.GetEnvironmentVariable("APTSTUDIO_TIMING_FILE"));

    internal static void Configure(
        string? gameRoot,
        string? enabledValue,
        string? fileValue,
        Func<long>? clock = null,
        long maxFileBytes = DefaultMaxFileBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);

        lock (Gate)
        {
            _enabled = false;
            _gameRoot = null;
            _filePath = null;
            _maxFileBytes = maxFileBytes;
            _clock = clock ?? (static () => Environment.TickCount64);
            _windowStart = 0;
            _writesInWindow = 0;
            _suppressedWrites = 0;
            _writeErrorReported = false;
            ConfigurationError = null;
            WriteError = null;

            if (enabledValue != "1")
            {
                // Explicitly disabled by configuration, not a failure.
                return;
            }

            if (string.IsNullOrWhiteSpace(gameRoot))
            {
                SetConfigurationError("Timing needs a loaded game folder.");
                return;
            }

            try
            {
                string path = string.IsNullOrWhiteSpace(fileValue)
                    ? Path.Combine(Path.GetTempPath(), DefaultFileName)
                    : fileValue;
                if (!Path.IsPathFullyQualified(path))
                {
                    SetConfigurationError($"Timing file path is not absolute: '{path}'.");
                    return;
                }

                string root = Path.GetFullPath(gameRoot);
                OutputDestination destination = ValidateDestination(root, path);
                _gameRoot = root;
                _filePath = destination.FullPath;
                _enabled = true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException
                or IOException or NotSupportedException)
            {
                SetConfigurationError(ex.Message);
            }
        }
    }

    public static void Write(string message)
    {
        lock (Gate)
        {
            if (!_enabled || _gameRoot is null || _filePath is null)
            {
                return;
            }

            if (!TryAcquireRate(_clock()))
            {
                return;
            }

            try
            {
                // Append follows a final link and an ancestor junction, so the
                // validated path must still classify outside the game and stay
                // an ordinary file before each write.
                OutputDestination destination = ValidateDestination(_gameRoot, _filePath);
                AppendBounded(destination.FullPath, FormatLine(message));
                WriteError = null;
                _writeErrorReported = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                WriteError = ex.Message;
                ReportWriteError(ex);
            }
        }
    }

    private static OutputDestination ValidateDestination(string gameRoot, string path)
    {
        OutputDestination destination = OutputDestination.Create(
            gameRoot, path, overwrite: true);

        // Append does not replace a final link, so accepting one would follow
        // its target. FileInfo reports a dangling link's target too; using
        // File.ResolveLinkTarget here would instead throw for a missing path.
        if (new FileInfo(destination.FullPath).LinkTarget is not null)
        {
            throw new UnauthorizedAccessException(
                $"Timing file is a reparse point: '{destination.FullPath}'.");
        }

        if (Directory.Exists(destination.FullPath))
        {
            throw new UnauthorizedAccessException(
                $"Timing file path is a directory: '{destination.FullPath}'.");
        }

        return destination;
    }

    private static bool TryAcquireRate(long now)
    {
        if (_windowStart == 0 || now < _windowStart || now - _windowStart >= 1000)
        {
            _windowStart = now;
            _writesInWindow = 0;
        }

        if (_writesInWindow >= MaxWritesPerSecond)
        {
            _suppressedWrites++;
            return false;
        }

        _writesInWindow++;
        return true;
    }

    private static string FormatLine(string message)
    {
        StringBuilder line = new(64 + message.Length);
        line.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ');
        if (_suppressedWrites > 0)
        {
            line.Append("[suppressed ").Append(_suppressedWrites).Append("] ");
            _suppressedWrites = 0;
        }

        return line.Append(message).Append(Environment.NewLine).ToString();
    }

    private static void AppendBounded(string path, string line)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line);
        if (bytes.Length > _maxFileBytes)
        {
            throw new IOException(
                $"Timing line is {bytes.Length} bytes, above the "
                + $"{_maxFileBytes}-byte log policy.");
        }

        long length = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (length > 0 && length + bytes.Length > _maxFileBytes)
        {
            Rotate(path);
        }

        using FileStream stream = new(
            path, FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(bytes);
    }

    private static void Rotate(string path)
    {
        // One previous generation is enough for opt-in timing. This bounds the
        // live file to the configured size; a locked or replaced destination
        // surfaces through WriteError.
        File.Move(path, path + ".1", overwrite: true);
    }

    private static void SetConfigurationError(string message)
    {
        ConfigurationError = message;
        TryTraceError($"APTStudio timing disabled: {message}");
    }

    private static void ReportWriteError(Exception error)
    {
        if (_writeErrorReported)
        {
            return;
        }

        _writeErrorReported = true;
        TryTraceError($"APTStudio timing write failed: {error.Message}");
    }

    private static void TryTraceError(string message)
    {
        try
        {
            Trace.TraceError(message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A custom listener is a diagnostic sink. It must not fault the
            // instrumented path or the configuration call that reports to it.
        }
    }
}
