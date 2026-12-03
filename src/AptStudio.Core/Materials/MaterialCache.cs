// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.IO;

namespace AptStudio.Core.Materials;

public static class MaterialCache
{
    // 4: the shared envelope stores the full archive path. Older envelopes are
    // ignored and replaced in place under the same historical file name.
    private const uint FormatVersion = 4;
    private const int RecordSize = 36;
    private const int CancellationRowChunk = 4096;
    private static readonly byte[] Magic = "APTMATCACHE"u8.ToArray();

    public static string DefaultRoot => CatalogCacheFile.DefaultRoot;

    public static IReadOnlyList<MaterialHit> LoadOrScan(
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
    // MaterialScanner.Scan and before the post-scan stat. Production passes null.
    internal static IReadOnlyList<MaterialHit> LoadOrScan(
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
                out IReadOnlyList<MaterialHit> cached))
        {
            fromCache = true;
            return cached;
        }

        IReadOnlyList<MaterialHit> hits = MaterialScanner.Scan(fullPath, cancellationToken);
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
        CatalogCacheFile.PathFor(root, archivePath, ".mat");

    private static bool TryRead(
        string cachePath,
        string archivePath,
        FileInfo archive,
        CancellationToken cancellationToken,
        out IReadOnlyList<MaterialHit> hits)
    {
        hits = Array.Empty<MaterialHit>();
        if (!CatalogCacheFile.TryRead(
            cachePath,
            archivePath,
            archive,
            Magic,
            FormatVersion,
            MaterialScanner.ParserVersion,
            RecordSize,
            MaterialScanner.MaxHits,
            cancellationToken,
            out int count,
            out CachePayload payload))
        {
            return false;
        }

        ReadOnlySpan<byte> records = payload.Span;
        List<MaterialHit> rows = new(count);
        for (int index = 0; index < count; index++)
        {
            if ((index & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ReadOnlySpan<byte> record = records.Slice(index * RecordSize, RecordSize);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(record);
            uint total = BinaryPrimitives.ReadUInt32LittleEndian(record[32..]);
            if (offset < 0 || total < MaterialHead.HeaderSize
                || offset > archive.Length || total > archive.Length - offset)
            {
                return false;
            }

            rows.Add(new MaterialHit(
                offset,
                BinaryPrimitives.ReadUInt64LittleEndian(record[8..]),
                BinaryPrimitives.ReadUInt64LittleEndian(record[16..]),
                BinaryPrimitives.ReadUInt64LittleEndian(record[24..]),
                total));
        }

        hits = rows;
        return true;
    }

    private static void Write(
        string cachePath,
        string archivePath,
        FileInfo archive,
        IReadOnlyList<MaterialHit> hits,
        CancellationToken cancellationToken)
    {
        if (hits.Count > MaterialScanner.MaxHits)
        {
            throw new InvalidDataException(
                $"Material cache write has {hits.Count} rows, above the "
                + $"{MaterialScanner.MaxHits}-row scanner policy.");
        }

        byte[] payload = new byte[hits.Count * RecordSize];
        for (int index = 0; index < hits.Count; index++)
        {
            MaterialHit hit = hits[index];
            Span<byte> record = payload.AsSpan(index * RecordSize, RecordSize);
            BinaryPrimitives.WriteInt64LittleEndian(record, hit.Offset);
            BinaryPrimitives.WriteUInt64LittleEndian(record[8..], hit.NameHash);
            BinaryPrimitives.WriteUInt64LittleEndian(record[16..], hit.LinkHash);
            BinaryPrimitives.WriteUInt64LittleEndian(record[24..], hit.ClassHash);
            BinaryPrimitives.WriteUInt32LittleEndian(record[32..], hit.TotalSize);
        }

        CatalogCacheFile.TryWrite(
            cachePath,
            archivePath,
            archive,
            Magic,
            FormatVersion,
            MaterialScanner.ParserVersion,
            RecordSize,
            hits.Count,
            payload,
            cancellationToken);
    }
}
