// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Assets;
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
        CancellationToken cancellationToken = default,
        string? gameRoot = null)
    {
        return LoadOrScan(
            archivePath,
            rebuild,
            out fromCache,
            cacheRoot,
            cancellationToken,
            afterScan: null,
            gameRoot);
    }

    // Deterministic seam for the post-scan observation. The hook runs after
    // MaterialScanner.Scan and before the post-scan stat. Production passes null.
    internal static IReadOnlyList<MaterialHit> LoadOrScan(
        string archivePath,
        bool rebuild,
        out bool fromCache,
        string? cacheRoot,
        CancellationToken cancellationToken,
        Action<string>? afterScan,
        string? gameRoot = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(archivePath);
        string cachePath = CachePath(cacheRoot ?? DefaultRoot, fullPath);
        return ScanCache<MaterialHit>.LoadOrScan(
            fullPath,
            rebuild,
            out fromCache,
            cancellationToken,
            scan: MaterialScanner.Scan,
            tryRead: (FileInfo archive, CancellationToken token,
                out IReadOnlyList<MaterialHit> rows) =>
                TryRead(cachePath, fullPath, archive, token, out rows),
            write: (FileInfo archive, IReadOnlyList<MaterialHit> rows, CancellationToken token) =>
                Write(cachePath, fullPath, archive, rows, token, gameRoot),
            afterScan);
    }

    /// <summary>
    /// Brackets one archive cache/scan observation with weak revisions. The
    /// returned revision is usable only when the source observation was stable;
    /// a change before, during or after the observation yields null so callers
    /// cannot treat old rows as reusable current evidence.
    /// </summary>
    internal static IReadOnlyList<MaterialHit> LoadOrScan(
        string archivePath,
        bool rebuild,
        out bool fromCache,
        string? cacheRoot,
        CancellationToken cancellationToken,
        Action<string>? afterScan,
        string? gameRoot,
        out SourceRevision? revision)
    {
        SourceRevision? before = CaptureRevision(archivePath);
        IReadOnlyList<MaterialHit> rows = LoadOrScan(
            archivePath,
            rebuild,
            out fromCache,
            cacheRoot,
            cancellationToken,
            afterScan,
            gameRoot);
        SourceRevision? after = CaptureRevision(archivePath);
        revision = before is { IsUsable: true }
            && after is { IsUsable: true }
            && before == after
            ? before
            : null;
        return rows;
    }

    private static SourceRevision? CaptureRevision(string archivePath)
    {
        try
        {
            string fullPath = Path.GetFullPath(archivePath);
            using FileStream stream = new(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            return SourceRevision.TryCapture(stream, fullPath, out SourceRevision revision)
                ? revision
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return null;
        }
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
        CancellationToken cancellationToken,
        string? gameRoot)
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
            cancellationToken,
            gameRoot);
    }
}
