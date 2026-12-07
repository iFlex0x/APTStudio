// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Skeletons;

namespace AptStudio.Desktop.Browser;

internal static class BrowserKeys
{
    public static string Texture(AssetEntry entry) => Entry(entry);

    public static string Texture(TextureOccurrence occurrence) =>
        Create(
            occurrence.Hash,
            occurrence.ArchivePath,
            occurrence.BodyArchivePath,
            occurrence.BodyOffset,
            occurrence.Extent,
            occurrence.Revision);

    public static string Mesh(AssetEntry entry) => Entry(entry);

    public static string Skin(AssetEntry entry) => Entry(entry);

    public static string Skeleton(SkeletonEntry entry) =>
        Create(
            entry.NameHash,
            entry.ArchivePath,
            entry.ArchivePath,
            entry.Offset,
            entry.Hit.TotalSize,
            revision: null);

    public static string? HashText(object? tag) => tag switch
    {
        AssetEntry entry => $"0x{entry.NameHash:X16}",
        SkeletonEntry entry => $"0x{entry.NameHash:X16}",
        _ => null,
    };

    private static string Entry(AssetEntry entry)
    {
        if (AssetOccurrenceKey.TryCreate(entry, out AssetOccurrenceKey key, out _))
        {
            return key.ToString();
        }

        // Invalid catalog rows still need a stable, distinct preview key.
        return $"{entry.NameHash:X16}|{entry.ArchivePath}|{entry.BodyArchivePath}|"
            + $"{entry.Row.BodyOffset}|{entry.Row.CompressedSize}|invalid";
    }

    private static string Create(
        ulong hash,
        string archivePath,
        string bodyArchivePath,
        long bodyOffset,
        long extent,
        SourceRevision? revision)
    {
        if (AssetOccurrenceKey.TryCreate(
            hash,
            archivePath,
            bodyArchivePath,
            bodyOffset,
            extent,
            revision,
            out AssetOccurrenceKey key,
            out _))
        {
            return key.ToString();
        }

        return $"{hash:X16}|{archivePath}|{bodyArchivePath}|{bodyOffset}|{extent}|invalid";
    }
}
