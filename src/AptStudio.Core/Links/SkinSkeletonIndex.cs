// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Links;

public sealed record SkinSkeletonUse(AssetEntry Row, ulong SkeletonRoot, uint Kind)
{
    /// <summary>
    /// Logical rows whose names match and whose declared spans contain
    /// <c>0x33 + head.LinkSize</c> bytes. Sorted by archive path (ordinal-ignore-case),
    /// then input order.
    /// </summary>
    public IReadOnlyList<AssetEntry> Occurrences { get; init; } = Array.Empty<AssetEntry>();

    public ulong NameHash => Row.NameHash;

    public string ArchiveName => Path.GetFileName(Row.ArchivePath);

    public bool HasSkeleton => SkeletonRoot != 0;
}

public sealed record SkinSkeletonIndex(
    IReadOnlyList<SkinSkeletonUse> Entries,
    IReadOnlyDictionary<ulong, IReadOnlyList<SkinSkeletonUse>> BySkeleton,
    IReadOnlyList<CatalogFailure> Failures,
    int NoSkeleton)
{
    public int BoundCount { get; } = Entries.Count(entry => entry.HasSkeleton);

    public static SkinSkeletonIndex Load(
        AssetCatalog catalog,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        SkinSkeletonIndex index = Load(catalog.Entries, progress, cancellationToken);
        return catalog.Failures.Count == 0 ? index : index with
        {
            Failures = catalog.Failures.Concat(index.Failures).Distinct().ToList().AsReadOnly(),
        };
    }

    public static SkinSkeletonIndex Load(
        IEnumerable<AssetEntry> entries,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return LoadWithBodyOpener(entries, OpenFile, progress, cancellationToken);
    }

    internal static SkinSkeletonIndex LoadWithBodyOpener(
        IEnumerable<AssetEntry> entries,
        Func<string, Stream> openBody,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        SkinOccurrenceIndexBuilder.BuildSkeletons(
            entries,
            openBody,
            reportUnsupported: false,
            progress,
            cancellationToken);

    public static SkinSkeletonIndex Build(
        IReadOnlyList<AssetEntry> rows,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return BuildWithBodyOpener(rows, OpenFile, progress, cancellationToken);
    }

    internal static SkinSkeletonIndex BuildWithBodyOpener(
        IEnumerable<AssetEntry> entries,
        Func<string, Stream> openBody,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        SkinOccurrenceIndexBuilder.BuildSkeletons(
            entries,
            openBody,
            reportUnsupported: true,
            progress,
            cancellationToken);

    private static Stream OpenFile(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
}
