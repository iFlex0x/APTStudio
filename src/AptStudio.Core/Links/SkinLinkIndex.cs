// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Links;

public sealed record SkinLinkEntry(AssetEntry Row, SkinLinkData Links)
{
    /// <summary>
    /// Valid logical catalog rows that reference the decoded physical body:
    /// the row name matches the probed header, its declared extent holds
    /// <c>head.TotalSize</c>, and its declared span fits the opened body
    /// stream. Ordered by archive name (ordinal-ignore-case) then input
    /// ordinal. Unavailable aliases are excluded; a wholly unavailable body
    /// is diagnosed without an entry. This is not the set of physical aliases
    /// of the body.
    /// </summary>
    /// <remarks>
    /// This init property participates in record equality, <c>GetHashCode</c>
    /// and <c>ToString</c>. List equality is reference equality.
    /// </remarks>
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
        return Load(catalog.Entries, progress, cancellationToken);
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
