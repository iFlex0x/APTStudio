// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;

namespace AptStudio.Core.Textures;

public static class TextureScanner
{
    // Bump when row selection, block/tail parsing, or header extraction changes; the cache keys on it.
    public const uint ParserVersion = 3;

    private const int CancellationRowChunk = 4096;

    public static IReadOnlyList<TextureEntry> Scan(
        DpcArchive archive, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (archive.BodyLocation != BodyLocation.Local)
        {
            throw new InvalidDataException($"{Path.GetFileName(archive.Path)}: external bitmap bodies are not supported.");
        }

        using FileStream stream = new(archive.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        List<TextureEntry> textures = new();
        // One entry per physical body and name. Logical catalog rows remain in
        // AssetCatalog; this scanner is the physical preview/cache view.
        Dictionary<BodyKey, Dictionary<ulong, uint>> seen = new(BodyKey.PhysicalComparer);
        ScanRows(archive.Entries, "row");
        ScanRows(archive.SecondaryEntries, "resources2 row");
        return textures;

        void ScanRows(IReadOnlyList<DpcEntry> rows, string list)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if ((i & (CancellationRowChunk - 1)) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                DpcEntry row = rows[i];
                if (row.ClassHash != BitmapHead.ClassHash)
                {
                    continue;
                }

                string source = $"{Path.GetFileName(archive.Path)} {list} {i} name 0x{row.NameHash:X16}";
                if (!BodyKey.TryCreate(archive.Path, row.BodyOffset, out BodyKey key, out string? keyError))
                {
                    throw new InvalidDataException($"{source}: {keyError}");
                }

                if (!seen.TryGetValue(key, out Dictionary<ulong, uint>? names))
                {
                    names = new Dictionary<ulong, uint>();
                    seen.Add(key, names);
                }

                if (names.TryGetValue(row.NameHash, out uint compressed))
                {
                    if (compressed != row.CompressedSize)
                    {
                        throw new InvalidDataException(
                            $"{source}: duplicate reference is {row.CompressedSize} bytes, first was {compressed}.");
                    }

                    continue;
                }

                names[row.NameHash] = row.CompressedSize;
                TextureProbeResult probe = TextureProbe.Read(stream, row, archive.Path, source);
                if (probe.Head is null)
                {
                    throw new InvalidDataException(probe.Error);
                }

                textures.Add(new TextureEntry(archive.Path, row, probe.Head));
            }
        }
    }
}

internal readonly record struct TextureProbeResult(BitmapHead? Head, string? Error);

/// <summary>
/// Canonical header and row-extent probe shared by the strict scanner and the
/// tolerant asset catalog. The caller decides whether an error is fatal
/// (<see cref="TextureScanner"/>) or recorded per row (<c>AssetCatalog</c>).
/// External rows are only resolved by the catalog, which owns the COMMON body.
/// </summary>
internal static class TextureProbe
{
    public static TextureProbeResult Read(
        FileStream stream,
        DpcEntry row,
        string bodyPath,
        string source)
    {
        string bodyName = Path.GetFileName(bodyPath);
        if (row.CompressedSize < BitmapHead.HeaderSize)
        {
            return new TextureProbeResult(
                null,
                $"{source}: body is {row.CompressedSize} bytes, need {BitmapHead.HeaderSize}.");
        }

        try
        {
            RowExtent.Check(stream, source, row, BitmapHead.HeaderSize);
            byte[] header = new byte[BitmapHead.HeaderSize];
            stream.Seek(row.BodyOffset, SeekOrigin.Begin);
            stream.ReadExactly(header);
            BitmapHead head = BitmapHead.Parse(header, source);
            if (head.NameHash != row.NameHash)
            {
                return new TextureProbeResult(
                    null,
                    $"{source}: body name 0x{head.NameHash:X16} != row name 0x{row.NameHash:X16}.");
            }

            long payloadSize = head.Storage == BitmapStorage.Raw
                ? head.BodySize
                : head.CompressedSize;
            long rowEnd = row.BodyOffset + row.CompressedSize;
            long payloadEnd = row.BodyOffset + head.PayloadOffset + payloadSize;
            if (payloadEnd != rowEnd)
            {
                return new TextureProbeResult(
                    null,
                    $"{source}: body {bodyName} payload ends at {payloadEnd}, row ends at {rowEnd}.");
            }

            return new TextureProbeResult(head, null);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new TextureProbeResult(null, ex.Message);
        }
    }
}
