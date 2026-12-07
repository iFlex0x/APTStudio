// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.ExceptionServices;

namespace AptStudio.Core.IO;

/// <summary>
/// Publishes bytes by writing them to a temp file in the destination directory
/// and moving that file over the destination. On a same-volume destination, a
/// reader sees either the old file or the complete new file, never a partially
/// written one. The bytes are flushed to the stream but not to stable storage,
/// so crash durability is left to the file system.
/// </summary>
/// <remarks>
/// <see cref="WriteAllBytes"/> and <see cref="Write"/> share this path; the
/// stream overload invokes a caller callback with the exclusively opened temp
/// stream. The callback must not dispose that stream. A callback exception is
/// the primary failure: the owned temp is deleted, any existing target is left
/// unchanged, and cleanup failures are recorded on the primary exception.
/// The temp file is created with <see cref="FileMode.CreateNew"/> and
/// <see cref="FileShare.None"/> and is deleted only if this operation created
/// it. Cleanup deletes by pathname and assumes the trusted output directory was
/// not modified by another process after the temp was closed; a hostile temp
/// replacement is not detected. The final cancellation check is cooperative: a
/// token canceled after the check but before or during the move can still
/// publish, because a completed move cannot be rolled back. An optional
/// <c>beforeMove</c> callback runs after that final check and immediately before
/// the move; it returns an authority that is released after the move attempt or
/// failure. Once the authority is granted, cancellation cannot revoke the move.
/// The callback and its authority are release code: they must not throw after
/// granting, because the move may already be committed. If releasing the
/// authority still fails after a successful move, the file remains committed and
/// the cleanup fault is surfaced with <c>AtomicFileCommitted</c> set in its
/// <see cref="Exception.Data"/>; with a primary failure it is attached as
/// <c>AtomicFileCleanup</c> instead.
/// </remarks>
public static class AtomicFile
{
    private const int MaxTempAttempts = 8;
    internal const string CleanupFailureKey = "AtomicFileCleanup";
    internal const string CommittedKey = "AtomicFileCommitted";

    // Windows ERROR_FILE_EXISTS and ERROR_ALREADY_EXISTS as HRESULTs. File.Move
    // with overwrite:false surfaces one of these when the target already exists.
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

        // Refuse before creating a directory or temp file. The callback runs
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
            // immediately before the move. Once granted, cancellation cannot
            // revoke the move; a refusal throws and the temp is cleaned up. A
            // provided callback that returns no authority is a programming error.
            authority = beforeMove is null
                ? null
                : beforeMove() ?? throw new InvalidOperationException(
                    "The commit authority callback returned no authority.");

            // Move is the commit point. With overwrite:false, the same-directory
            // rename fails when the target already exists, so a racing writer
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

            // Release before wrapping a collision so the collision can carry
            // the cleanup diagnostic. A failure-path release never replaces the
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

    // A committed output must stay committed even if releasing its authority
    // fails. With no primary failure the cleanup fault is surfaced with a marker
    // that the move already happened; with a primary failure it is attached as
    // secondary data so the original exception and outcome are preserved.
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
            // 255-char component cap. Production uses a short GUID name.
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
                // The candidate belongs to someone else. Never open, truncate or
                // delete it; try the next name.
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

        // A failure here is the primary failure, not cleanup, and is surfaced.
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
            // check also removes a candidate that another process already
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
