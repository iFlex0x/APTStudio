// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.IO;

/// <summary>
/// Shared load, stat, scan and optional cache-write sequence for archive scan
/// caches. Each format keeps its own envelope, row codec and structural
/// validation; this helper owns only the sequence they repeat: observe the
/// source before the cache read, scan on a miss, re-stat after the scan, and
/// publish a cache entry only for a scan that did not race a file change.
/// </summary>
internal static class ScanCache<TEntry>
{
    internal delegate bool CacheReader(
        FileInfo archive,
        CancellationToken cancellationToken,
        out IReadOnlyList<TEntry> rows);

    internal delegate void CacheWriter(
        FileInfo archive,
        IReadOnlyList<TEntry> rows,
        CancellationToken cancellationToken);

    public static IReadOnlyList<TEntry> LoadOrScan(
        string archivePath,
        bool rebuild,
        out bool fromCache,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, IReadOnlyList<TEntry>> scan,
        CacheReader tryRead,
        CacheWriter? write = null,
        Action<string>? afterScan = null,
        Func<IReadOnlyList<TEntry>, FileInfo, IReadOnlyList<TEntry>>? stabilize = null,
        FileInfo? observedArchive = null)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(tryRead);
        cancellationToken.ThrowIfCancellationRequested();

        // FileInfo caches its first stat. Force it before the cache read so the
        // post-scan comparison cannot compare the post-scan file with itself.
        FileInfo before = observedArchive ?? new FileInfo(archivePath);
        long beforeLength = before.Length;
        DateTime beforeWrite = before.LastWriteTimeUtc;
        if (!rebuild && tryRead(before, cancellationToken, out IReadOnlyList<TEntry> cached))
        {
            fromCache = true;
            return cached;
        }

        IReadOnlyList<TEntry> scanned = scan(archivePath, cancellationToken);
        afterScan?.Invoke(archivePath);
        FileInfo after = new(archivePath);
        bool stable = beforeLength == after.Length
            && beforeWrite == after.LastWriteTimeUtc;
        IReadOnlyList<TEntry> result = stable && stabilize is not null
            ? stabilize(scanned, after)
            : scanned;

        // The cache is optional; a read-only or unavailable cache root must not
        // fail the scan. A malformed write payload still surfaces.
        if (stable && write is not null)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                write(after, result, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        fromCache = false;
        return result;
    }
}
