// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.IO;

namespace AptStudio.Core.Games;

// Checks the path before temporary-file creation and before the move.
// It does not pin filesystem identity; see docs/build.md.
public sealed class OutputDestination
{
    private readonly string _gameRoot;

    private OutputDestination(string gameRoot, string fullPath, bool overwrite)
    {
        _gameRoot = gameRoot;
        FullPath = fullPath;
        Overwrite = overwrite;
    }

    public string FullPath { get; }

    public bool Overwrite { get; }

    public static OutputDestination Create(string gameRoot, string outputPath, bool overwrite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameRoot);
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Output path is empty.", nameof(outputPath));
        }

        string fullPath = Path.GetFullPath(outputPath);
        string root = Path.GetFullPath(gameRoot);
        OutputDestination destination = new(root, fullPath, overwrite);

        // Path.GetFullPath can collapse ".." across a reparse point. Check the original spelling too.
        destination.ThrowIfRefused(outputPath, fullPath);
        return destination;
    }

    public void WriteAllBytes(byte[] bytes, CancellationToken cancellationToken = default) =>
        WriteAllBytes(bytes, beforeCommit: null, cancellationToken);

    // beforeCommit follows both path checks. beforeMove grants a permit after the
    // final cancellation check; AtomicFile releases it after the move attempt.
    public void WriteAllBytes(
        byte[] bytes,
        Action? beforeCommit,
        CancellationToken cancellationToken = default,
        Func<IDisposable?>? beforeMove = null) =>
        AtomicFile.WriteAllBytes(
            FullPath,
            bytes,
            Overwrite,
            SystemFileOperations.Instance,
            tempNameFactory: null,
            preCommit: () =>
            {
                ThrowIfRefused(FullPath, FullPath);
                beforeCommit?.Invoke();
            },
            cancellationToken: cancellationToken,
            beforeMove: beforeMove);

    // AtomicFile owns and flushes the stream before the second path check.
    public void WriteStream(
        Action<Stream> write,
        Action? beforeCommit = null,
        CancellationToken cancellationToken = default,
        Func<IDisposable?>? beforeMove = null)
    {
        ArgumentNullException.ThrowIfNull(write);
        AtomicFile.Write(
            FullPath,
            write,
            Overwrite,
            SystemFileOperations.Instance,
            tempNameFactory: null,
            preCommit: () =>
            {
                ThrowIfRefused(FullPath, FullPath);
                beforeCommit?.Invoke();
            },
            cancellationToken: cancellationToken,
            beforeMove: beforeMove);
    }

    public OutputDestination CreateInFolder(
        string folderName, string fileName, bool overwrite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderName);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (IsUnsafeName(folderName))
        {
            throw new ArgumentException(
                "The folder must be a single directory name without reserved characters.",
                nameof(folderName));
        }

        if (IsUnsafeName(fileName))
        {
            throw new ArgumentException(
                "The file name must not contain a directory or reserved characters.",
                nameof(fileName));
        }

        string? parent = Path.GetDirectoryName(FullPath);
        if (parent is null)
        {
            throw new ArgumentException("The destination has no parent folder.", nameof(folderName));
        }

        return Create(
            _gameRoot, Path.Combine(parent, folderName, fileName), overwrite);
    }

    public OutputDestination CreateSibling(string? suffix, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(suffix);
        if (string.IsNullOrWhiteSpace(suffix) || IsUnsafeName(suffix))
        {
            throw new ArgumentException(
                "The suffix must be a file-name suffix without a directory, reserved "
                + "characters, or a trailing dot or space.",
                nameof(suffix));
        }

        return Create(_gameRoot, FullPath + suffix, overwrite);
    }

    private static bool IsUnsafeName(string value) =>
        value.Contains(Path.DirectorySeparatorChar)
        || value.Contains(Path.AltDirectorySeparatorChar)
        || value.Contains(':')
        || value.Contains('*')
        || value.Contains('?')
        || value is "." or ".."
        || value.EndsWith('.')
        || value.EndsWith(' ');

    private void ThrowIfRefused(string spelling, string fullPath)
    {
        GameFolderClassification classification = GameFolderGuard.Classify(_gameRoot, spelling);
        if (classification == GameFolderClassification.Inside)
        {
            throw new UnauthorizedAccessException(
                $"Refusing to write inside the game folder: '{fullPath}'.");
        }

        if (classification == GameFolderClassification.Indeterminate)
        {
            throw new UnauthorizedAccessException(
                "Refusing to write: cannot verify the destination (unsupported device path "
                + $"or unresolved reparse point): '{fullPath}'.");
        }

        // An outward final file link can still place the temporary file inside the game.
        string? parent = Path.GetDirectoryName(fullPath);
        if (parent is not null
            && IsReparsePoint(fullPath)
            && GameFolderGuard.Classify(_gameRoot, parent) == GameFolderClassification.Inside)
        {
            throw new UnauthorizedAccessException(
                $"Refusing to write a reparse point inside the game folder: '{fullPath}'. "
                + "The temporary file would be created there.");
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
