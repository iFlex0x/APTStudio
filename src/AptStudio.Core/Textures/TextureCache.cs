// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;

namespace AptStudio.Core.Textures;

public static class TextureCache
{
    // 4: the shared envelope stores the full archive path. Older envelopes are
    // ignored and replaced in place under the same historical file name.
    private const uint FormatVersion = 4;
    private const int RecordSize = 74;
    private const uint MaxHeaderDimension = 65535 * 256 + 255;
    private const int CancellationRowChunk = 4096;
    private static readonly byte[] Magic = "APTEXCACHE"u8.ToArray();

    public static string DefaultRoot => CatalogCacheFile.DefaultRoot;

    public static IReadOnlyList<TextureEntry> LoadOrScan(
        string archivePath,
        bool rebuild,
        out bool fromCache,
        string? cacheRoot = null,
        CancellationToken cancellationToken = default)
    {
        return LoadOrScan(
            archivePath, rebuild, out fromCache, cacheRoot, cancellationToken, afterScan: null);
    }

    // Deterministic seam for the post-scan observation. The hook runs on the calling
    // thread after TextureScanner.Scan and before the post-scan stat, so a test can
    // stage a source change without sleeps or static test state. Production passes null.
    internal static IReadOnlyList<TextureEntry> LoadOrScan(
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
        Observe(before);
        if (!rebuild
            && TryRead(cachePath, fullPath, before, cancellationToken, out IReadOnlyList<TextureEntry> cached))
        {
            fromCache = true;
            return cached;
        }

        return ScanAndCache(
            DpcArchive.Open(fullPath, cancellationToken),
            cachePath,
            fullPath,
            before,
            cancellationToken,
            afterScan,
            out fromCache);
    }

    public static IReadOnlyList<TextureEntry> LoadOrScan(
        DpcArchive archive,
        bool rebuild,
        out bool fromCache,
        string? cacheRoot = null,
        CancellationToken cancellationToken = default)
    {
        return LoadOrScan(
            archive, rebuild, out fromCache, cacheRoot, cancellationToken, afterScan: null);
    }

    internal static IReadOnlyList<TextureEntry> LoadOrScan(
        DpcArchive archive,
        bool rebuild,
        out bool fromCache,
        string? cacheRoot,
        CancellationToken cancellationToken,
        Action<string>? afterScan)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(archive.Path);
        FileInfo before = new(fullPath);
        if (before.Length != archive.Length || before.LastWriteTimeUtc != archive.LastWriteTimeUtc)
        {
            return LoadOrScan(fullPath, rebuild, out fromCache, cacheRoot, cancellationToken, afterScan);
        }

        string cachePath = CachePath(cacheRoot ?? DefaultRoot, fullPath);
        if (!rebuild
            && TryRead(cachePath, fullPath, before, cancellationToken, out IReadOnlyList<TextureEntry> cached))
        {
            fromCache = true;
            return cached;
        }

        return ScanAndCache(
            archive, cachePath, fullPath, before, cancellationToken, afterScan, out fromCache);
    }

    private static IReadOnlyList<TextureEntry> ScanAndCache(
        DpcArchive archive,
        string cachePath,
        string fullPath,
        FileInfo before,
        CancellationToken cancellationToken,
        Action<string>? afterScan,
        out bool fromCache)
    {
        fromCache = false;

        // Force the pre-scan observation. FileInfo caches its first stat, so an
        // unobserved instance read only after the scan would compare the post-scan
        // file with itself and stamp a revision that does not describe the bytes read.
        Observe(before);
        IReadOnlyList<TextureEntry> textures = TextureScanner.Scan(archive, cancellationToken);

        // Deterministic test seam: stage a mutation after the scan and before the
        // post-scan stat so the stability check observes it. Production passes null.
        afterScan?.Invoke(fullPath);
        FileInfo after = new(fullPath);

        // A stable scan authorizes the weak revision claim; a raced scan leaves the
        // revision null rather than attaching a stamp that does not describe the bytes read.
        bool stable = before.Length == after.Length
            && before.LastWriteTimeUtc == after.LastWriteTimeUtc;
        SourceRevision? revision = stable
            && SourceRevision.TryCreate(after.Length, after.LastWriteTimeUtc, out SourceRevision captured)
            ? captured
            : null;
        IReadOnlyList<TextureEntry> stamped = revision is { } value
            ? textures.Select(texture => texture with { Revision = value }).ToArray()
            : textures;

        // Do not cache a scan that raced a file change.
        if (stable)
        {
            // Cache is optional; a read-only disk must not fail the scan.
            try
            {
                Write(cachePath, fullPath, after, stamped, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return stamped;
    }

    private static void Observe(FileInfo file)
    {
        _ = file.Length;
        _ = file.LastWriteTimeUtc;
    }

    private static string CachePath(string root, string archivePath) =>
        CatalogCacheFile.PathFor(root, archivePath, ".bin");

    // Identity is the full ordinal path, length, last-write timestamp and the
    // parser/cache versions. The stored path prevents a copied or colliding file
    // name from serving another archive's rows. This is still a weak same-file
    // hint for non-adversarial read-only installs, not content authenticity: a
    // same-length replacement that also preserves the timestamp is served as
    // current. The checksum detects accidental corruption, and the structural
    // validation in ReadEntry keeps malformed envelopes out of the catalog.
    // Decode and export boundaries re-stat and compare the opened header rather
    // than trusting this stamp.
    private static bool TryRead(
        string cachePath,
        string archivePath,
        FileInfo archive,
        CancellationToken cancellationToken,
        out IReadOnlyList<TextureEntry> textures)
    {
        textures = Array.Empty<TextureEntry>();
        if (!CatalogCacheFile.TryRead(
            cachePath,
            archivePath,
            archive,
            Magic,
            FormatVersion,
            TextureScanner.ParserVersion,
            RecordSize,
            int.MaxValue,
            cancellationToken,
            out int count,
            out CachePayload payload))
        {
            return false;
        }

        try
        {
            // The header stamp was just validated against the current file, so it is a
            // captured revision for every entry in this envelope.
            SourceRevision? revision = SourceRevision.TryCreate(
                archive.Length, archive.LastWriteTimeUtc, out SourceRevision captured)
                ? captured
                : null;
            using MemoryStream entryStream = new(
                payload.Bytes, payload.Offset, payload.Length, writable: false);
            using BinaryReader entryReader = new(entryStream, Encoding.UTF8, leaveOpen: true);
            List<TextureEntry> list = new(count);
            for (int i = 0; i < count; i++)
            {
                if ((i & (CancellationRowChunk - 1)) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                list.Add(ReadEntry(entryReader, archivePath, archive.Length, revision, i));
            }

            textures = list;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidDataException)
        {
            return false;
        }
    }

    private static TextureEntry ReadEntry(
        BinaryReader reader,
        string archivePath,
        long archiveLength,
        SourceRevision? revision,
        int index)
    {
        ulong name = reader.ReadUInt64();
        ulong rowLink = reader.ReadUInt64();
        ulong headLink = reader.ReadUInt64();
        uint offset = reader.ReadUInt32();
        uint compressed = reader.ReadUInt32();
        uint flags = reader.ReadUInt32();
        uint decompressed = reader.ReadUInt32();
        ushort u2 = reader.ReadUInt16();
        ushort u3 = reader.ReadUInt16();
        BitmapKind kind = (BitmapKind)reader.ReadByte();
        uint widthRaw = reader.ReadUInt32();
        uint heightRaw = reader.ReadUInt32();
        uint surfacesRaw = reader.ReadUInt32();
        ushort mips = reader.ReadUInt16();
        BitmapStorage storage = (BitmapStorage)reader.ReadByte();
        uint stored = reader.ReadUInt32();
        uint body = reader.ReadUInt32();
        uint headCompressed = reader.ReadUInt32();
        ushort formatKey = reader.ReadUInt16();

        TextureFormat format = TextureFormats.FromKey(formatKey);
        long payloadSize = storage == BitmapStorage.Raw ? body : headCompressed;
        if (kind > BitmapKind.Cube
            || storage is not (BitmapStorage.Raw or BitmapStorage.Lz4)
            || widthRaw is 0 or > MaxHeaderDimension
            || (kind != BitmapKind.Volume && (heightRaw is 0 or > MaxHeaderDimension))
            || surfacesRaw is 0 or > MaxHeaderDimension
            || stored == 0
            || mips is < 1 or > 32
            || (ulong)stored + 4 != body
            || (storage == BitmapStorage.Raw && headCompressed != 0)
            || (storage == BitmapStorage.Lz4 && headCompressed <= 8)
            || (kind is BitmapKind.Flat or BitmapKind.Cube && format.Family == TextureFamily.Volume)
            || (long)offset * DpcArchive.SectorSize + compressed > archiveLength
            || BitmapHead.HeaderSize + payloadSize != compressed)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(archivePath)}: cache entry {index} is invalid.");
        }

        int width = (int)widthRaw;
        int height = (int)heightRaw;
        int surfaces = (int)surfacesRaw;

        // The envelope only stored the reconstructed fields, so reapply the canonical
        // known-family size policy. The aggregate check above already established the
        // helper's preconditions.
        BitmapHead.ValidateStoredChain(
            kind,
            width,
            height,
            surfaces,
            mips,
            stored,
            format,
            $"{Path.GetFileName(archivePath)}: cache entry {index}");

        DpcEntry row = new(name, BitmapHead.ClassHash, rowLink, offset, compressed, flags, decompressed, u2, u3);
        BitmapHead head = new(
            name, headLink, kind, width, height, surfaces, mips, storage,
            stored, body, headCompressed, BitmapHead.LinkHeaderSize, formatKey,
            format, BitmapHead.HeaderSize);
        return new TextureEntry(archivePath, row, head) { Revision = revision };
    }

    internal static void Write(
        string cachePath,
        string archivePath,
        FileInfo archive,
        IEnumerable<TextureEntry> textures,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int maxPayloadBytes = CatalogCacheFile.MaxPayloadBytes(archivePath, Magic.Length);
        if (maxPayloadBytes == 0)
        {
            return;
        }

        byte[] entries;
        int count = 0;
        using (MemoryStream entryBuffer = new())
        {
            using (BinaryWriter entryWriter = new(entryBuffer, Encoding.UTF8, leaveOpen: true))
            {
                foreach (TextureEntry texture in textures)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (count >= maxPayloadBytes / RecordSize)
                    {
                        return;
                    }

                    WriteEntry(entryWriter, texture);
                    count++;
                }
            }

            entries = entryBuffer.ToArray();
        }

        cancellationToken.ThrowIfCancellationRequested();
        CatalogCacheFile.TryWrite(
            cachePath,
            archivePath,
            archive,
            Magic,
            FormatVersion,
            TextureScanner.ParserVersion,
            RecordSize,
            count,
            entries,
            cancellationToken);
    }

    private static void WriteEntry(BinaryWriter writer, TextureEntry texture)
    {
        BitmapHead head = texture.Head;
        writer.Write(head.NameHash);
        writer.Write(texture.Row.LinkHash);
        writer.Write(head.LinkHash);
        writer.Write(texture.Row.Offset);
        writer.Write(texture.Row.CompressedSize);
        writer.Write(texture.Row.Flags);
        writer.Write(texture.Row.DecompressedSize);
        writer.Write(texture.Row.U2);
        writer.Write(texture.Row.U3);
        writer.Write((byte)head.Kind);
        writer.Write((uint)head.Width);
        writer.Write((uint)head.Height);
        writer.Write((uint)head.Surfaces);
        writer.Write((ushort)head.MipCount);
        writer.Write((byte)head.Storage);
        writer.Write(head.StoredSize);
        writer.Write(head.BodySize);
        writer.Write(head.CompressedSize);
        writer.Write(head.FormatKeyRaw);
    }
}
