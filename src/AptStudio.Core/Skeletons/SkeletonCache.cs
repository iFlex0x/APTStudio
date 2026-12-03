// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.IO;

namespace AptStudio.Core.Skeletons;

public static class SkeletonCache
{
    // 3: the shared envelope stores the full archive path. Older envelopes are
    // ignored and replaced in place under the same historical file name.
    private const uint FormatVersion = 3;
    private const int RecordSize = 40;
    private const int CancellationRowChunk = 4096;
    private static readonly byte[] Magic = "APTSKELCACHE"u8.ToArray();

    public static string DefaultRoot => CatalogCacheFile.DefaultRoot;

    public static IReadOnlyList<SkeletonHit> LoadOrScan(
        string archivePath,
        bool rebuild,
        out bool fromCache,
        string? cacheRoot = null,
        CancellationToken cancellationToken = default)
    {
        return LoadOrScan(
            archivePath, rebuild, out fromCache, cacheRoot, cancellationToken, afterScan: null);
    }

    // Deterministic seam for the post-scan observation. The hook runs after
    // SkeletonScanner.Scan and before the post-scan stat. Production passes null.
    internal static IReadOnlyList<SkeletonHit> LoadOrScan(
        string archivePath,
        bool rebuild,
        out bool fromCache,
        string? cacheRoot,
        CancellationToken cancellationToken,
        Action<string>? afterScan)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(archivePath);
        string cachePath = CachePath(cacheRoot ?? DefaultRoot, fullPath);
        FileInfo before = new(fullPath);

        // Force the pre-scan observation before any cache read. FileInfo caches
        // its first stat, so reading it only after the scan would compare the
        // post-scan file with itself and authorize caching bytes that were not
        // scanned.
        long beforeLength = before.Length;
        DateTime beforeWrite = before.LastWriteTimeUtc;
        if (!rebuild
            && TryRead(
                cachePath, fullPath, before, cancellationToken,
                out IReadOnlyList<SkeletonHit> cached))
        {
            fromCache = true;
            return cached;
        }

        IReadOnlyList<SkeletonHit> hits = SkeletonScanner.Scan(fullPath, cancellationToken);
        afterScan?.Invoke(fullPath);
        FileInfo after = new(fullPath);
        if (beforeLength == after.Length && beforeWrite == after.LastWriteTimeUtc)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Write(cachePath, fullPath, after, hits, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        fromCache = false;
        return hits;
    }

    private static string CachePath(string root, string archivePath) =>
        CatalogCacheFile.PathFor(root, archivePath, ".skel");

    private static bool TryRead(
        string cachePath,
        string archivePath,
        FileInfo archive,
        CancellationToken cancellationToken,
        out IReadOnlyList<SkeletonHit> hits)
    {
        hits = Array.Empty<SkeletonHit>();
        if (!CatalogCacheFile.TryRead(
            cachePath,
            archivePath,
            archive,
            Magic,
            FormatVersion,
            SkeletonScanner.ParserVersion,
            RecordSize,
            SkeletonScanner.MaxHits,
            cancellationToken,
            out int count,
            out CachePayload payload))
        {
            return false;
        }

        ReadOnlySpan<byte> records = payload.Span;
        List<SkeletonHit> rows = new(count);
        for (int index = 0; index < count; index++)
        {
            if ((index & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ReadOnlySpan<byte> record = records.Slice(index * RecordSize, RecordSize);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(record);
            uint bodySize = BinaryPrimitives.ReadUInt32LittleEndian(record[24..]);
            uint storedSize = BinaryPrimitives.ReadUInt32LittleEndian(record[28..]);
            uint linkSize = BinaryPrimitives.ReadUInt32LittleEndian(record[32..]);
            long total = SkeletonHead.HeaderSize + (long)linkSize
                + SkeletonHead.ExtraSize + storedSize;
            if (offset < 0 || bodySize is 0 or > SkeletonHead.MaxBodySize
                || storedSize <= 8 || linkSize > SkeletonHead.MaxLinkSize
                || total > uint.MaxValue
                || offset > archive.Length || total > archive.Length - offset)
            {
                return false;
            }

            rows.Add(new SkeletonHit(
                offset,
                BinaryPrimitives.ReadUInt64LittleEndian(record[8..]),
                BinaryPrimitives.ReadUInt64LittleEndian(record[16..]),
                bodySize,
                storedSize,
                linkSize,
                BinaryPrimitives.ReadUInt16LittleEndian(record[36..]),
                (uint)total));
        }

        hits = rows;
        return true;
    }

    private static void Write(
        string cachePath,
        string archivePath,
        FileInfo archive,
        IReadOnlyList<SkeletonHit> hits,
        CancellationToken cancellationToken)
    {
        if (hits.Count > SkeletonScanner.MaxHits)
        {
            throw new InvalidDataException(
                $"Skeleton cache write has {hits.Count} rows, above the "
                + $"{SkeletonScanner.MaxHits}-row scanner policy.");
        }

        byte[] payload = new byte[hits.Count * RecordSize];
        for (int index = 0; index < hits.Count; index++)
        {
            SkeletonHit hit = hits[index];
            Span<byte> record = payload.AsSpan(index * RecordSize, RecordSize);
            BinaryPrimitives.WriteInt64LittleEndian(record, hit.Offset);
            BinaryPrimitives.WriteUInt64LittleEndian(record[8..], hit.NameHash);
            BinaryPrimitives.WriteUInt64LittleEndian(record[16..], hit.LinkHash);
            BinaryPrimitives.WriteUInt32LittleEndian(record[24..], hit.BodySize);
            BinaryPrimitives.WriteUInt32LittleEndian(record[28..], hit.StoredSize);
            BinaryPrimitives.WriteUInt32LittleEndian(record[32..], hit.LinkSize);
            BinaryPrimitives.WriteUInt16LittleEndian(record[36..], hit.Version);
        }

        CatalogCacheFile.TryWrite(
            cachePath,
            archivePath,
            archive,
            Magic,
            FormatVersion,
            SkeletonScanner.ParserVersion,
            RecordSize,
            hits.Count,
            payload,
            cancellationToken);
    }
}
