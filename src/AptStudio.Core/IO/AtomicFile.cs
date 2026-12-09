// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.ExceptionServices;

namespace AptStudio.Core.IO;

// Atomic publish: write and flush a temp file in the destination directory, then move
// it into place. The stream callback must not dispose the stream; a beforeMove permit
// cannot be revoked once granted.
public static class AtomicFile
{
    private const int MaxTempAttempts = 8;
    internal const string CleanupFailureKey = "AtomicFileCleanup";
    internal const string CommittedKey = "AtomicFileCommitted";

    // File.Move with overwrite:false surfaces these Windows HRESULTs when the
    // target already exists.
    private const int ErrorFileExists = unchecked((int)0x80070050);
    private const int ErrorAlreadyExists = unchecked((int)0x800700B7);

    public static void WriteAllBytes(string path, byte[] bytes, bool overwrite = true) =>
        WriteAllBytes(path, bytes, overwrite, SystemFileOperations.Instance);

    internal static void WriteAllBytes(
        string path,
        byte[] bytes,
        bool overwrite,
        IAtomicFileOperations operations,
        Func<int, string>? tempNameFactory = null,
        Action? preCommit = null,
        CancellationToken cancellationToken = default,
        Func<IDisposable?>? beforeMove = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(operations);
        WriteCore(
            path,
            stream => stream.Write(bytes, 0, bytes.Length),
            overwrite,
            operations,
            tempNameFactory,
            preCommit,
            cancellationToken,
            beforeMove);
    }

    public static void Write(string path, Action<Stream> write, bool overwrite = true) =>
        Write(path, write, overwrite, SystemFileOperations.Instance);

    internal static void Write(
        string path,
        Action<Stream> write,
        bool overwrite,
        IAtomicFileOperations operations,
        Func<int, string>? tempNameFactory = null,
        Action? preCommit = null,
        CancellationToken cancellationToken = default,
        Func<IDisposable?>? beforeMove = null)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(operations);
        WriteCore(
            path,
            write,
            overwrite,
            operations,
            tempNameFactory,
            preCommit,
            cancellationToken,
            beforeMove);
    }

    private static void WriteCore(
        string path,
        Action<Stream> write,
        bool overwrite,
        IAtomicFileOperations operations,
        Func<int, string>? tempNameFactory,
        Action? preCommit,
        CancellationToken cancellationToken,
        Func<IDisposable?>? beforeMove)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Output path is empty.", nameof(path));
        }

        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Output path has no folder.", nameof(path));

        // Refuse before creating a directory or temp file; the callback runs
        // again after the write to catch a destination that changed meanwhile.
        cancellationToken.ThrowIfCancellationRequested();
        preCommit?.Invoke();

        // An empty directory may remain if the write fails; this operation owns
        // only the temp file.
        operations.CreateDirectory(directory);

        string tempPath = string.Empty;
        bool ownsTemp = false;
        bool committing = false;
        IDisposable? authority = null;
        Exception? primary = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Stream temp = CreateTemp(directory, tempNameFactory, operations, out tempPath);
            ownsTemp = true;

            // The token is checked inside WriteAndClose while it still owns the
            // stream, so a cancellation closes the handle before cleanup.
            WriteAndClose(temp, write, cancellationToken);

            preCommit?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();

            // The authority is granted after the final cancellation check and
            // cannot be revoked by cancellation; returning none is a programming
            // error.
            authority = beforeMove is null
                ? null
                : beforeMove() ?? throw new InvalidOperationException(
                    "The beforeMove callback returned no disposable.");

            // Move is the commit point; with overwrite:false a racing writer
            // cannot be clobbered by a pre-check.
            committing = true;
            operations.Move(tempPath, fullPath, overwrite);
            ownsTemp = false;
        }
        catch (Exception ex)
        {
            primary = ex;
            if (ownsTemp)
            {
                TryDeleteOwned(tempPath, operations, ex);
            }

            // Release before wrapping a collision so the collision can carry the
            // cleanup diagnostic; a failure-path release never replaces the
            // primary exception.
            if (authority is not null)
            {
                ReleaseAuthority(authority, ex);
                authority = null;
            }

            if (committing && ex is IOException moveFailure && !overwrite
                && IsAlreadyExists(moveFailure))
            {
                AtomicFileCollisionException collision =
                    new(fullPath, moveFailure);
                if (moveFailure.Data[CleanupFailureKey] is Exception cleanupFailure)
                {
                    collision.Data[CleanupFailureKey] = cleanupFailure;
                }

                throw collision;
            }

            throw;
        }
        finally
        {
            if (authority is not null)
            {
                ReleaseAuthority(authority, primary);
            }
        }
    }

    // A committed output stays committed even if releasing its authority fails;
    // the cleanup fault is surfaced with CommittedKey set, or attached to the
    // primary failure.
    private static void ReleaseAuthority(IDisposable authority, Exception? primary)
    {
        try
        {
            authority.Dispose();
        }
        catch (Exception cleanupFailure)
        {
            if (primary is not null)
            {
                RecordCleanupFailure(primary, cleanupFailure);
                return;
            }

            cleanupFailure.Data[CommittedKey] = true;
            ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        }
    }

    private static Stream CreateTemp(
        string directory,
        Func<int, string>? tempNameFactory,
        IAtomicFileOperations operations,
        out string tempPath)
    {
        IOException? lastCollision = null;
        for (int attempt = 0; attempt < MaxTempAttempts; attempt++)
        {
            // A temp name that inherits a long target name breaks Windows'
            // 255-char component cap.
            string name = tempNameFactory is null
                ? $".apts-{Guid.NewGuid():N}.tmp"
                : tempNameFactory(attempt);
            if (string.IsNullOrWhiteSpace(name)
                || name != Path.GetFileName(name)
                || name.Contains(':', StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "The temp name factory must return a file name without a directory.",
                    nameof(tempNameFactory));
            }

            string candidate = Path.Combine(directory, name);
            try
            {
                Stream stream = operations.CreateNew(candidate);
                tempPath = candidate;
                return stream;
            }
            catch (IOException ex) when (IsAlreadyExists(ex))
            {
                // The candidate belongs to someone else; never open, truncate or
                // delete it, try the next name.
                lastCollision = ex;
            }
        }

        tempPath = string.Empty;
        throw new IOException(
            $"Could not create a unique temp file in '{directory}' after "
            + $"{MaxTempAttempts} attempts.",
            lastCollision);
    }

    private static void WriteAndClose(
        Stream stream,
        Action<Stream> write,
        CancellationToken cancellationToken)
    {
        try
        {
            // Keep the token check inside the try so a cancellation closes the
            // exclusively opened temp before the caller attempts cleanup.
            cancellationToken.ThrowIfCancellationRequested();
            write(stream);
            stream.Flush();
        }
        catch (Exception writeFailure)
        {
            ClosePreservingPrimary(stream, writeFailure);
            ExceptionDispatchInfo.Capture(writeFailure).Throw();
        }

        stream.Dispose();
    }

    private static void ClosePreservingPrimary(Stream stream, Exception primary)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception cleanupFailure)
        {
            RecordCleanupFailure(primary, cleanupFailure);
        }
    }

    private static bool IsAlreadyExists(IOException exception) =>
        exception.HResult is ErrorFileExists or ErrorAlreadyExists;

    private static void TryDeleteOwned(
        string path,
        IAtomicFileOperations operations,
        Exception primary)
    {
        try
        {
            // The temp is ours by construction; deleting without an existence
            // check also covers a candidate that another process already
            // removed. A cleanup failure is recorded on the primary exception
            // instead of replacing it.
            operations.DeleteFile(path);
        }
        catch (Exception cleanupFailure)
        {
            RecordCleanupFailure(primary, cleanupFailure);
        }
    }

    internal static void RecordCleanupFailure(Exception primary, Exception cleanupFailure) =>
        primary.Data[CleanupFailureKey] = cleanupFailure;
}

internal interface IAtomicFileOperations
{
    void CreateDirectory(string path);

    Stream CreateNew(string path);

    void Move(string source, string destination, bool overwrite);

    void DeleteFile(string path);
}

internal sealed class SystemFileOperations : IAtomicFileOperations
{
    public static SystemFileOperations Instance { get; } = new();

    private SystemFileOperations()
    {
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public Stream CreateNew(string path) =>
        new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

    public void Move(string source, string destination, bool overwrite) =>
        File.Move(source, destination, overwrite);

    public void DeleteFile(string path) => File.Delete(path);
}
