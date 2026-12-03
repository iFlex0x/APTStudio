// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

internal static class GameSessionTestData
{
    public static AssetEntry Entry(
        string archivePath,
        ulong nameHash,
        uint bodyOffset,
        ulong classHash,
        bool bodyAvailable = true,
        bool includeBitmapHeader = true,
        ulong linkHash = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(archivePath);
        if (bodyOffset % 32 != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bodyOffset), "Body offsets are 32-byte aligned.");
        }

        BitmapHead? bitmap = classHash == AssetClass.Bitmap && includeBitmapHeader
            ? Head(nameHash)
            : null;
        DpcEntry row = new(
            nameHash,
            classHash,
            linkHash,
            bodyOffset / 32,
            0,
            0,
            0,
            0,
            0);
        return new AssetEntry(
            archivePath,
            archivePath,
            false,
            row,
            bitmap,
            bodyAvailable ? null : "body unavailable");
    }

    public static AssetArchive Archive(string path, int entryCount = 0, int bitmapCount = 0) =>
        new(path, false, entryCount, bitmapCount);

    public static AssetCatalog Catalog(
        IReadOnlyList<AssetEntry> entries,
        IReadOnlyList<AssetArchive>? archives = null,
        IReadOnlyList<CatalogFailure>? failures = null,
        IReadOnlyList<AssetClassCount>? classes = null,
        int? fileCount = null) =>
        BuildCatalog(entries, archives, failures, classes, fileCount, borrowed: false);

    // Explicit test-only borrow seam. Production catalogs snapshot every source;
    // this keeps the cancellation regression able to reach its custom list.
    public static AssetCatalog BorrowedCatalog(
        IReadOnlyList<AssetEntry> entries,
        IReadOnlyList<AssetArchive>? archives = null,
        IReadOnlyList<CatalogFailure>? failures = null,
        IReadOnlyList<AssetClassCount>? classes = null,
        int? fileCount = null) =>
        BuildCatalog(entries, archives, failures, classes, fileCount, borrowed: true);

    private static AssetCatalog BuildCatalog(
        IReadOnlyList<AssetEntry> entries,
        IReadOnlyList<AssetArchive>? archives,
        IReadOnlyList<CatalogFailure>? failures,
        IReadOnlyList<AssetClassCount>? classes,
        int? fileCount,
        bool borrowed)
    {
        IReadOnlyList<AssetArchive> archiveItems = archives
            ?? entries
                .GroupBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase)
                .Select(group => new AssetArchive(
                    group.Key,
                    false,
                    group.Count(),
                    group.Count(entry => entry.IsBitmap)))
                .ToArray();
        IReadOnlyList<CatalogFailure> failureItems =
            failures ?? Array.Empty<CatalogFailure>();
        IReadOnlyList<AssetClassCount> classItems =
            classes ?? Array.Empty<AssetClassCount>();
        int count = fileCount ?? entries.Count;
        return borrowed
            ? AssetCatalog.CreateBorrowed(
                archiveItems, entries, failureItems, classItems, count)
            : new AssetCatalog(archiveItems, entries, failureItems, classItems, count);
    }

    public static GameSession CreateSession(
        GameProfile profile,
        AssetCatalog catalog,
        int revision = 1,
        CancellationToken cancellationToken = default) =>
        GameSession.Create(profile, catalog, revision, cancellationToken);

    private static BitmapHead Head(ulong nameHash)
    {
        const ushort key = 0x1B;
        return new BitmapHead(
            nameHash,
            0,
            BitmapKind.Flat,
            1,
            1,
            1,
            1,
            BitmapStorage.Raw,
            0,
            0,
            0,
            BitmapHead.LinkHeaderSize,
            key,
            TextureFormats.FromKey(key),
            BitmapHead.HeaderSize);
    }
}
