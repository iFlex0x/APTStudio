// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Links;

public sealed record SkinLinkEntry(AssetEntry Row, SkinLinkData Links)
{
    /// <summary>
    /// Logical rows whose names match and whose declared spans contain the skin
    /// body. Sorted by archive path (ordinal-ignore-case), then input order.
    /// </summary>
    public IReadOnlyList<AssetEntry> Occurrences { get; init; } = Array.Empty<AssetEntry>();

    public ulong NameHash => Row.NameHash;

    public string ArchiveName => Path.GetFileName(Row.ArchivePath);
}

public sealed record SkinLinkIndex(
    IReadOnlyList<SkinLinkEntry> Entries,
    IReadOnlyDictionary<ulong, IReadOnlyList<SkinLinkEntry>> ByMesh,
    IReadOnlyList<CatalogFailure> Failures)
{
    public static SkinLinkIndex Load(
        AssetCatalog catalog,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        SkinLinkIndex index = Load(catalog.Entries, progress, cancellationToken);
        return catalog.Failures.Count == 0 ? index : index with
        {
            Failures = catalog.Failures.Concat(index.Failures).Distinct().ToList().AsReadOnly(),
        };
    }

    public static SkinLinkIndex Load(
        IEnumerable<AssetEntry> entries,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return LoadWithBodyOpener(entries, OpenFile, progress, cancellationToken);
    }

    internal static SkinLinkIndex LoadWithBodyOpener(
        IEnumerable<AssetEntry> entries,
        Func<string, Stream> openBody,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        SkinOccurrenceIndexBuilder.BuildLinks(
            entries,
            openBody,
            reportUnsupported: false,
            progress,
            cancellationToken);

    public static SkinLinkIndex Build(
        IReadOnlyList<AssetEntry> rows,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return BuildWithBodyOpener(rows, OpenFile, progress, cancellationToken);
    }

    internal static SkinLinkIndex BuildWithBodyOpener(
        IEnumerable<AssetEntry> entries,
        Func<string, Stream> openBody,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        SkinOccurrenceIndexBuilder.BuildLinks(
            entries,
            openBody,
            reportUnsupported: true,
            progress,
            cancellationToken);

    private static Stream OpenFile(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
}
