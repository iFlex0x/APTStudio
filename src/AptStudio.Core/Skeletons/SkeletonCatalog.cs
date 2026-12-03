// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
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
        _entries = owned ? OwnedList(entries) : SnapshotList(entries);
        _archives = owned ? OwnedList(archives) : SnapshotList(archives);
        _failures = owned ? OwnedList(failures) : SnapshotList(failures);
        Scanned = scanned;
        Cached = cached;
    }

    public IReadOnlyList<SkeletonEntry> Entries
    {
        get => _entries;
        init => _entries = SnapshotList(value);
    }

    public IReadOnlyList<SkeletonArchive> Archives
    {
        get => _archives;
        init => _archives = SnapshotList(value);
    }

    public IReadOnlyList<CatalogFailure> Failures
    {
        get => _failures;
        init => _failures = SnapshotList(value);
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

    private static IReadOnlyList<T> SnapshotList<T>(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        T[] copy = new T[items.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            copy[index] = items[index];
        }

        return Array.AsReadOnly(copy);
    }

    private static IReadOnlyList<T> OwnedList<T>(IReadOnlyList<T> items) =>
        items switch
        {
            List<T> list => list.AsReadOnly(),
            T[] array => Array.AsReadOnly(array),
            _ => SnapshotList(items),
        };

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
        ArgumentNullException.ThrowIfNull(profile);
        List<CatalogFailure> failures = new();
        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            profile.Root,
            profile.AssetRoots,
            failures,
            cancellationToken,
            directoryEntered);
        List<SkeletonEntry> entries = new();
        List<SkeletonArchive> archives = new();
        int scanned = 0;
        int cached = 0;
        for (int index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[index];
            progress?.Report(new CatalogProgress(index + 1, files.Count, file));
            try
            {
                IReadOnlyList<SkeletonHit> hits = SkeletonCache.LoadOrScan(
                    file, rebuild, out bool fromCache, cancellationToken: cancellationToken);
                if (fromCache)
                {
                    cached++;
                }
                else
                {
                    scanned++;
                }

                if (hits.Count == 0)
                {
                    continue;
                }

                archives.Add(new SkeletonArchive(file, hits.Count));
                for (int hitIndex = 0; hitIndex < hits.Count; hitIndex++)
                {
                    if ((hitIndex & 4095) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    entries.Add(new SkeletonEntry(file, hits[hitIndex]));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException)
            {
                failures.Add(new CatalogFailure(file, ex.Message));
            }
        }

        return SkeletonCatalog.FromOwned(entries, archives, failures, scanned, cached);
    }
}
