// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Collections;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Materials;

public sealed record MaterialEntry(string ArchivePath, MaterialHit Hit)
{
    // Null means no revision was captured, not that the archive is unchanged.
    public SourceRevision? Revision { get; init; }

    public ulong NameHash => Hit.NameHash;

    public ulong ClassHash => Hit.ClassHash;

    public ulong LinkHash => Hit.LinkHash;

    public long Offset => Hit.Offset;

    public uint TotalSize => Hit.TotalSize;
}

public sealed record MaterialArchive(string Path, int Count);

public sealed record MaterialCatalog
{
    private IReadOnlyList<MaterialEntry> _entries;
    private IReadOnlyList<MaterialArchive> _archives;
    private IReadOnlyList<CatalogFailure> _failures;

    public MaterialCatalog(
        IReadOnlyList<MaterialEntry> Entries,
        IReadOnlyList<MaterialArchive> Archives,
        IReadOnlyList<CatalogFailure> Failures,
        int Scanned,
        int Cached)
        : this(Entries, Archives, Failures, Scanned, Cached, owned: false)
    {
    }

    private MaterialCatalog(
        IReadOnlyList<MaterialEntry> entries,
        IReadOnlyList<MaterialArchive> archives,
        IReadOnlyList<CatalogFailure> failures,
        int scanned,
        int cached,
        bool owned)
    {
        _entries = owned
            ? PublishedList<MaterialEntry>.Take(entries)
            : PublishedList<MaterialEntry>.Copy(entries);
        _archives = owned
            ? PublishedList<MaterialArchive>.Take(archives)
            : PublishedList<MaterialArchive>.Copy(archives);
        _failures = owned
            ? PublishedList<CatalogFailure>.Take(failures)
            : PublishedList<CatalogFailure>.Copy(failures);
        Scanned = scanned;
        Cached = cached;
    }

    public IReadOnlyList<MaterialEntry> Entries
    {
        get => _entries;
        init => _entries = PublishedList<MaterialEntry>.Copy(value);
    }

    public IReadOnlyList<MaterialArchive> Archives
    {
        get => _archives;
        init => _archives = PublishedList<MaterialArchive>.Copy(value);
    }

    public IReadOnlyList<CatalogFailure> Failures
    {
        get => _failures;
        init => _failures = PublishedList<CatalogFailure>.Copy(value);
    }

    public int Scanned { get; init; }

    public int Cached { get; init; }

    internal static MaterialCatalog FromOwned(
        IReadOnlyList<MaterialEntry> entries,
        IReadOnlyList<MaterialArchive> archives,
        IReadOnlyList<CatalogFailure> failures,
        int scanned,
        int cached) =>
        new(entries, archives, failures, scanned, cached, owned: true);

    public static MaterialCatalog Load(
        GameProfile profile,
        bool rebuild = false,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Load(
            profile,
            rebuild,
            progress,
            cancellationToken,
            directoryEntered: null,
            afterArchiveScan: null);

    internal static MaterialCatalog Load(
        GameProfile profile,
        bool rebuild,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken,
        Action<string>? directoryEntered,
        Action<string>? afterArchiveScan = null)
    {
        Dictionary<string, SourceRevision?> revisions =
            new(StringComparer.Ordinal);

        IReadOnlyList<MaterialHit> LoadRows(
            string path,
            bool rebuildArchive,
            out bool fromCache,
            string? cacheRoot,
            CancellationToken token,
            string? gameRoot)
        {
            IReadOnlyList<MaterialHit> rows = MaterialCache.LoadOrScan(
                path,
                rebuildArchive,
                out fromCache,
                cacheRoot,
                token,
                afterArchiveScan,
                gameRoot,
                out SourceRevision? revision);
            revisions[path] = revision;
            return rows;
        }

        ArchiveCatalogLoad<MaterialEntry, MaterialArchive> loaded =
            ArchiveCatalogLoader.Load(
                profile,
                rebuild,
                progress,
                cancellationToken,
                directoryEntered,
                LoadRows,
                (path, hit) => new MaterialEntry(path, hit),
                (path, count) => new MaterialArchive(path, count));

        List<MaterialEntry> entries = new(loaded.Entries.Count);
        foreach (MaterialEntry entry in loaded.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            revisions.TryGetValue(entry.ArchivePath, out SourceRevision? revision);
            entries.Add(revision is { } captured
                ? entry with { Revision = captured }
                : entry);
        }

        return MaterialCatalog.FromOwned(
            entries,
            loaded.Archives,
            loaded.Failures,
            loaded.Scanned,
            loaded.Cached);
    }
}
