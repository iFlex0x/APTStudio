// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Materials;

public sealed record MaterialEntry(string ArchivePath, MaterialHit Hit)
{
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
        _entries = owned ? OwnedList(entries) : SnapshotList(entries);
        _archives = owned ? OwnedList(archives) : SnapshotList(archives);
        _failures = owned ? OwnedList(failures) : SnapshotList(failures);
        Scanned = scanned;
        Cached = cached;
    }

    public IReadOnlyList<MaterialEntry> Entries
    {
        get => _entries;
        init => _entries = SnapshotList(value);
    }

    public IReadOnlyList<MaterialArchive> Archives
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

    public void Deconstruct(
        out IReadOnlyList<MaterialEntry> Entries,
        out IReadOnlyList<MaterialArchive> Archives,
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

    internal static MaterialCatalog FromOwned(
        IReadOnlyList<MaterialEntry> entries,
        IReadOnlyList<MaterialArchive> archives,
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

    public static MaterialCatalog Load(
        GameProfile profile,
        bool rebuild = false,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Load(profile, rebuild, progress, cancellationToken, directoryEntered: null);

    internal static MaterialCatalog Load(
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
        List<MaterialEntry> entries = new();
        List<MaterialArchive> archives = new();
        int scanned = 0;
        int cached = 0;
        for (int index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[index];
            progress?.Report(new CatalogProgress(index + 1, files.Count, file));
            try
            {
                IReadOnlyList<MaterialHit> hits = MaterialCache.LoadOrScan(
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

                archives.Add(new MaterialArchive(file, hits.Count));
                for (int hitIndex = 0; hitIndex < hits.Count; hitIndex++)
                {
                    if ((hitIndex & 4095) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    entries.Add(new MaterialEntry(file, hits[hitIndex]));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException)
            {
                failures.Add(new CatalogFailure(file, ex.Message));
            }
        }

        return MaterialCatalog.FromOwned(entries, archives, failures, scanned, cached);
    }
}
