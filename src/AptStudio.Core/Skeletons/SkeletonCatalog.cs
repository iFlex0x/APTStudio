// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Collections;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Skeletons;

public sealed record SkeletonEntry(string ArchivePath, SkeletonHit Hit)
{
    public ulong NameHash => Hit.NameHash;

    public long Offset => Hit.Offset;
}

public sealed record SkeletonArchive(string Path, int Count);

public sealed record SkeletonCatalog
{
    private IReadOnlyList<SkeletonEntry> _entries;
    private IReadOnlyList<SkeletonArchive> _archives;
    private IReadOnlyList<CatalogFailure> _failures;

    public SkeletonCatalog(
        IReadOnlyList<SkeletonEntry> Entries,
        IReadOnlyList<SkeletonArchive> Archives,
        IReadOnlyList<CatalogFailure> Failures,
        int Scanned,
        int Cached)
        : this(Entries, Archives, Failures, Scanned, Cached, owned: false)
    {
    }

    private SkeletonCatalog(
        IReadOnlyList<SkeletonEntry> entries,
        IReadOnlyList<SkeletonArchive> archives,
        IReadOnlyList<CatalogFailure> failures,
        int scanned,
        int cached,
        bool owned)
    {
        _entries = owned
            ? PublishedList<SkeletonEntry>.Take(entries)
            : PublishedList<SkeletonEntry>.Copy(entries);
        _archives = owned
            ? PublishedList<SkeletonArchive>.Take(archives)
            : PublishedList<SkeletonArchive>.Copy(archives);
        _failures = owned
            ? PublishedList<CatalogFailure>.Take(failures)
            : PublishedList<CatalogFailure>.Copy(failures);
        Scanned = scanned;
        Cached = cached;
    }

    public IReadOnlyList<SkeletonEntry> Entries
    {
        get => _entries;
        init => _entries = PublishedList<SkeletonEntry>.Copy(value);
    }

    public IReadOnlyList<SkeletonArchive> Archives
    {
        get => _archives;
        init => _archives = PublishedList<SkeletonArchive>.Copy(value);
    }

    public IReadOnlyList<CatalogFailure> Failures
    {
        get => _failures;
        init => _failures = PublishedList<CatalogFailure>.Copy(value);
    }

    // Load facts, not collections derived from Entries.
    public int Scanned { get; init; }

    public int Cached { get; init; }

    public int UniqueNameCount => _entries.Select(entry => entry.NameHash).Distinct().Count();

    public void Deconstruct(
        out IReadOnlyList<SkeletonEntry> Entries,
        out IReadOnlyList<SkeletonArchive> Archives,
        out IReadOnlyList<CatalogFailure> Failures,
        out int Scanned,
        out int Cached)
    {
        Entries = this.Entries;
        Archives = this.Archives;
        Failures = this.Failures;
        Scanned = this.Scanned;
        Cached = this.Cached;
    }

    internal static SkeletonCatalog FromOwned(
        IReadOnlyList<SkeletonEntry> entries,
        IReadOnlyList<SkeletonArchive> archives,
        IReadOnlyList<CatalogFailure> failures,
        int scanned,
        int cached) =>
        new(entries, archives, failures, scanned, cached, owned: true);

    public static SkeletonCatalog Load(
        GameProfile profile,
        bool rebuild = false,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Load(profile, rebuild, progress, cancellationToken, directoryEntered: null);

    internal static SkeletonCatalog Load(
        GameProfile profile,
        bool rebuild,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken,
        Action<string>? directoryEntered)
    {
        ArchiveCatalogLoad<SkeletonEntry, SkeletonArchive> loaded =
            ArchiveCatalogLoader.Load(
                profile,
                rebuild,
                progress,
                cancellationToken,
                directoryEntered,
                SkeletonCache.LoadOrScan,
                (path, hit) => new SkeletonEntry(path, hit),
                (path, count) => new SkeletonArchive(path, count));
        return SkeletonCatalog.FromOwned(
            loaded.Entries,
            loaded.Archives,
            loaded.Failures,
            loaded.Scanned,
            loaded.Cached);
    }
}
