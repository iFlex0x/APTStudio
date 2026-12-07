// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.IO;

namespace AptStudio.Core.Games;

// Product export entry points take this type instead of a raw path, so those
// writes cannot run without the game-folder check. This is a path-only check
// against the root's normalized absolute spelling: it does not pin the file
// identity against a concurrent reparse-point replacement between validation
// and the commit, and hardlinks cannot be distinguished by path.
// Unsupported device spellings and unresolved reparse points are refused as
// unverifiable. A final file reparse point whose lexical folder is inside the
// game root is also refused: AtomicFile creates its temp file in that folder
// even when the link target is outside.
//
// WriteAllBytes and WriteStream re-run the path-only guard at their operation
// point, and CreateSibling classifies the composed spelling through Create.
//
// Exact guarantee: an existing reparse point is resolved, unsupported or
// unverifiable spellings are refused, and the classification repeats before
// the temp file is created and writes. This is not file identity. 8.3 short
// names, SUBST/volume aliases, UNC/DFS names and hardlinks are compared by
// spelling, not by volume/file id, and a directory swapped after the final
// check is not observed. AtomicFile commits by replacing the destination
// directory entry, so an existing hardlink's other name is not rewritten by
// the move, but the guard does not prove that from path identity.
public sealed class OutputDestination
{
    private readonly string _gameRoot;

    // The root is stored as its normalized absolute spelling, not as a
    // resolved identity. A malformed root therefore throws from Path.GetFullPath
    // in Create instead of reaching the guard as an indeterminate path.
    private OutputDestination(string gameRoot, string fullPath, bool overwrite)
    {
        _gameRoot = gameRoot;
        FullPath = fullPath;
        Overwrite = overwrite;
    }

    public string FullPath { get; }

    public bool Overwrite { get; }

    // ArgumentException for an empty or malformed path; UnauthorizedAccessException
    // when the destination resolves inside the game, is a final reparse point
    // under the game, or cannot be classified safely. Neither path mutates the
    // disk.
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

        // Pass the caller's spelling, not fullPath: Path.GetFullPath collapses
        // ".." before a reparse point, and the guard must also see the
        // component-wise traversal model it refuses. FullPath is the normalized
        // path the atomic write commits to.
        destination.ThrowIfRefused(outputPath, fullPath);
        return destination;
    }

    public void WriteAllBytes(byte[] bytes, CancellationToken cancellationToken = default) =>
        WriteAllBytes(bytes, beforeCommit: null, cancellationToken);

    // beforeCommit runs after the path guard before the temp file is created and
    // again after it has been written. A throw either time preserves the
    // destination; a throw after the write also removes the temp file. beforeMove
    // runs after the final cancellation check and immediately before the move; the
    // returned authority is released after the move attempt. The move remains the
    // commit point, so cancellation after the final check cannot undo a committed
    // file, and an authority granted before cancellation is not revoked by it.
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

    // Same commit protocol as WriteAllBytes, but the caller writes the temp
    // stream directly. The callback must not dispose the stream; it is closed
    // and flushed by AtomicFile before the second guard and any move.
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

    public OutputDestination CreateSibling(string? suffix, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(suffix);
        if (string.IsNullOrWhiteSpace(suffix)
            || suffix.Contains(Path.DirectorySeparatorChar)
            || suffix.Contains(Path.AltDirectorySeparatorChar)
            || suffix.Contains(':')
            || suffix.Contains('*')
            || suffix.Contains('?')
            || suffix is "." or ".."
            || suffix.EndsWith('.')
            || suffix.EndsWith(' '))
        {
            throw new ArgumentException(
                "The suffix must be a file-name suffix without a directory, reserved "
                + "characters, or a trailing dot or space.",
                nameof(suffix));
        }

        return Create(_gameRoot, FullPath + suffix, overwrite);
    }

    // Deletes the directory entry, never a reparse-point target. A missing file
    // or parent is already the desired state; a refused destination, denied
    // delete or directory entry reports false. Not atomic and not part of any
    // publication result.
    public bool TryDelete()
    {
        try
        {
            ThrowIfRefused(FullPath, FullPath);
            File.Delete(FullPath);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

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

        // The classification follows a final file link to its target, which can
        // be outside while the link's own folder is the game root. AtomicFile
        // creates its temp in the lexical parent, so that shape would write
        // inside the game tree before the move. An intermediate directory
        // junction is still allowed: there the parent classification resolves
        // outside and the temp follows it outside.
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
            // A missing final component cannot be a reparse point. Creating the
            // output directory later is allowed.
            return false;
        }
    }
}
