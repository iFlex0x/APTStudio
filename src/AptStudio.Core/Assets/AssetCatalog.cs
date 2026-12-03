// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections;
using System.Collections.ObjectModel;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Assets;

public sealed record AssetArchive(
    string Path,
    bool IsExternal,
    int EntryCount,
    int BitmapCount);

public sealed record AssetClassCount(ulong Hash, string Name, int Count);

/// <summary>
/// Catalog snapshot. Every public construction path, including custom
/// <see cref="IReadOnlyList{T}"/> sources and with-expression assignments,
/// copies the supplied collections so a retained source cannot change the
/// catalog. <see cref="CreateBorrowed"/> is the explicit internal
/// all-collections borrow seam used by the A-owned cancellation regression;
/// <see cref="CreateSnapshot"/> always detaches, including when its input is
/// already a borrowed wrapper.
/// Class counts are derived from <see cref="Entries"/> when none are supplied
/// and whenever Entries is replaced; <see cref="FileCount"/> is an independent
/// scan fact (enumerated archive files, including failed opens).
/// </summary>
public sealed record AssetCatalog
{
    private const int CancellationRowChunk = 4096;

    private IReadOnlyList<AssetArchive> _archives;
    private IReadOnlyList<AssetEntry> _entries;
    private IReadOnlyList<CatalogFailure> _failures;
    private IReadOnlyList<AssetClassCount> _suppliedClasses;
    private IReadOnlyList<AssetClassCount>? _classes;

    public AssetCatalog(
        IReadOnlyList<AssetArchive> Archives,
        IReadOnlyList<AssetEntry> Entries,
        IReadOnlyList<CatalogFailure> Failures,
        IReadOnlyList<AssetClassCount> Classes,
        int FileCount)
        : this(Archives, Entries, Failures, Classes, FileCount, borrowed: false)
    {
    }

    private AssetCatalog(
        IReadOnlyList<AssetArchive> archives,
        IReadOnlyList<AssetEntry> entries,
        IReadOnlyList<CatalogFailure> failures,
        IReadOnlyList<AssetClassCount> classes,
        int fileCount,
        bool borrowed)
    {
        if (borrowed)
        {
            _archives = archives;
            _entries = entries;
            _failures = failures;
            _suppliedClasses = classes;
        }
        else
        {
            _archives = Snapshot(archives);
            _entries = Snapshot(entries);
            _failures = Snapshot(failures);
            _suppliedClasses = Snapshot(classes);
        }

        _classes = _suppliedClasses.Count == 0 && _entries.Count > 0
            ? DeriveClasses(_entries)
            : _suppliedClasses;
        this.FileCount = fileCount;
    }

    public IReadOnlyList<AssetArchive> Archives
    {
        get => _archives;
        init => _archives = Snapshot(value);
    }

    public IReadOnlyList<AssetEntry> Entries
    {
        get => _entries;
        init
        {
            _entries = Snapshot(value);
            _classes = DeriveClasses(_entries);
        }
    }

    public IReadOnlyList<CatalogFailure> Failures
    {
        get => _failures;
        init => _failures = Snapshot(value);
    }

    public IReadOnlyList<AssetClassCount> Classes
    {
        get => _classes ??= _suppliedClasses.Count == 0 && _entries.Count > 0
            ? DeriveClasses(_entries)
            : _suppliedClasses;
        init => _classes = Snapshot(value);
    }

    public int FileCount { get; init; }

    public void Deconstruct(
        out IReadOnlyList<AssetArchive> Archives,
        out IReadOnlyList<AssetEntry> Entries,
        out IReadOnlyList<CatalogFailure> Failures,
        out IReadOnlyList<AssetClassCount> Classes,
        out int FileCount)
    {
        Archives = this.Archives;
        Entries = this.Entries;
        Failures = this.Failures;
        Classes = this.Classes;
        FileCount = this.FileCount;
    }

    // Derived counts are read from the current snapshot so a with-expression
    // that replaces Entries cannot leave construction-time counts behind.
    public int BitmapCount => _entries.Count(entry => entry.IsBitmap);

    public int PreviewableCount => _entries.Count(entry => entry.IsPreviewable);

    public int BodyErrorCount => _entries.Count(entry => entry.BodyError is not null);

    public static AssetCatalog Load(
        GameProfile profile,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Load(profile, progress, cancellationToken, beforeCommonOpen: null);

    internal static AssetCatalog Load(
        GameProfile profile,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken,
        Action<string>? beforeCommonOpen,
        Action<int>? rowChunkEntering = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        List<CatalogFailure> failures = new();
        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            profile.Root,
            profile.AssetRoots,
            failures,
            cancellationToken);

        string commonPath = Path.Combine(profile.Root, "DATAS", "COMMON.DPC");
        beforeCommonOpen?.Invoke(commonPath);
        using FileStream? common = OpenCommon(
            commonPath, out string? commonError, out bool commonUnavailable);
        if (commonUnavailable)
        {
            failures.Add(new CatalogFailure(
                commonPath,
                commonError ?? "COMMON.DPC could not be opened.")
            {
                Kind = CatalogFailureKind.Unavailable,
            });
        }

        SourceRevision? commonRevision = common is null
            ? null
            : CaptureRevision(common, commonPath);

        List<AssetArchive> archives = new(files.Count);
        List<AssetEntry> entries = new();
        Dictionary<ulong, int> classCounts = new();
        Dictionary<(string Path, uint Offset, ulong Name, uint Size), TextureProbeResult> probes = new();

        for (int i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[i];
            progress?.Report(new CatalogProgress(i + 1, files.Count, file));
            cancellationToken.ThrowIfCancellationRequested();
            if (common is null
                && string.Equals(file, commonPath, StringComparison.OrdinalIgnoreCase))
            {
                // COMMON was already classified as optional/unavailable. Opening
                // it again would duplicate the diagnostic or turn an optional
                // body into a generic archive read failure.
                continue;
            }

            try
            {
                DpcArchive archive = DpcArchive.Open(file, cancellationToken);
                bool external = archive.BodyLocation == BodyLocation.External;
                string bodyPath = external ? commonPath : file;
                using FileStream? localBody = external ? null : OpenRead(file);
                FileStream? bodyStream = localBody ?? common;

                // One capture per opened body stream, shared by every row of
                // that body. External rows use the opened COMMON handle; local
                // rows use this archive's own read handle.
                SourceRevision? bodyRevision = localBody is not null
                    ? CaptureRevision(localBody, file)
                    : commonRevision;
                int bitmapCount = 0;

                AddRows(archive.Entries, "row");
                AddRows(archive.SecondaryEntries, "resources2 row");

                archives.Add(new AssetArchive(
                    file,
                    external,
                    archive.Entries.Count + archive.SecondaryEntries.Count,
                    bitmapCount));

                void AddRows(IReadOnlyList<DpcEntry> rows, string label)
                {
                    for (int index = 0; index < rows.Count; index++)
                    {
                        if ((index & (CancellationRowChunk - 1)) == 0)
                        {
                            // Deterministic test boundary for cancellation inside
                            // one large archive; production passes null.
                            rowChunkEntering?.Invoke(index);
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        DpcEntry row = rows[index];
                        BitmapHead? bitmap = null;
                        string? bodyError = null;
                        string rowSource =
                            $"{Path.GetFileName(file)} {label} {index} name 0x{row.NameHash:X16}";
                        if (external)
                        {
                            bodyError = bodyStream is null
                                ? $"{rowSource}: {commonError ?? "COMMON.DPC was not found."}"
                                : ValidateBodyRow(bodyStream, row, bodyPath, rowSource);
                        }

                        if (row.ClassHash == AssetClass.Bitmap)
                        {
                            bitmapCount++;
                            if (bodyError is null && bodyStream is not null)
                            {
                                (string Path, uint Offset, ulong Name, uint Size) key =
                                    (bodyPath, row.Offset, row.NameHash, row.CompressedSize);
                                TextureProbeResult probe;
                                if (probes.TryGetValue(key, out TextureProbeResult cached))
                                {
                                    probe = cached;
                                }
                                else
                                {
                                    probe = TextureProbe.Read(bodyStream, row, bodyPath, rowSource);
                                    probes[key] = probe;
                                }

                                bitmap = probe.Head;
                                bodyError = probe.Error;
                            }
                        }

                        entries.Add(new AssetEntry(
                            file,
                            bodyPath,
                            external,
                            row,
                            bitmap,
                            bodyError)
                        {
                            Revision = bodyRevision,
                        });
                        classCounts[row.ClassHash] = classCounts.GetValueOrDefault(row.ClassHash) + 1;
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                failures.Add(new CatalogFailure(file, ex.Message));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        List<AssetClassCount> classes = classCounts
            .Select(pair => new AssetClassCount(pair.Key, AssetClass.Name(pair.Key), pair.Value))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToList();

        cancellationToken.ThrowIfCancellationRequested();
        return new AssetCatalog(
            new OwnedSnapshot<AssetArchive>(archives),
            new OwnedSnapshot<AssetEntry>(entries),
            new OwnedSnapshot<CatalogFailure>(failures),
            new OwnedSnapshot<AssetClassCount>(classes),
            files.Count);
    }

    /// <summary>
    /// Detached catalog construction. Every source, including a custom
    /// <see cref="IReadOnlyList{T}"/>, is copied before the catalog is published.
    /// </summary>
    public static AssetCatalog CreateSnapshot(
        IReadOnlyList<AssetArchive> archives,
        IReadOnlyList<AssetEntry> entries,
        IReadOnlyList<CatalogFailure> failures,
        IReadOnlyList<AssetClassCount> classes,
        int fileCount)
    {
        ArgumentNullException.ThrowIfNull(archives);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(classes);

        return new AssetCatalog(
            Snapshot(archives),
            Snapshot(entries),
            Snapshot(failures),
            Snapshot(classes),
            fileCount);
    }

    /// <summary>
    /// Borrowed catalog construction for cancellation-aware sources. The public
    /// constructor always detaches; here every supplied collection is retained
    /// live and must not be mutated while the catalog is in use. This is the
    /// explicit test seam for the A-owned GameSession cancellation regression.
    /// </summary>
    internal static AssetCatalog CreateBorrowed(
        IReadOnlyList<AssetArchive> archives,
        IReadOnlyList<AssetEntry> entries,
        IReadOnlyList<CatalogFailure> failures,
        IReadOnlyList<AssetClassCount> classes,
        int fileCount)
    {
        ArgumentNullException.ThrowIfNull(archives);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(classes);

        return new AssetCatalog(
            Borrow(archives),
            Borrow(entries),
            Borrow(failures),
            Borrow(classes),
            fileCount,
            borrowed: true);
    }

    private static string? ValidateBodyRow(
        FileStream body,
        DpcEntry row,
        string bodyPath,
        string source)
    {
        long length = body.Length;
        if (row.BodyOffset > length || row.CompressedSize > length - row.BodyOffset)
        {
            return $"{source}: body {Path.GetFileName(bodyPath)} is {length} bytes; " +
                $"row {row.BodyOffset}+{row.CompressedSize} is outside it.";
        }

        return null;
    }

    private static FileStream? OpenCommon(string path, out string? error, out bool unavailable)
    {
        unavailable = false;
        try
        {
            error = null;
            return OpenRead(path);
        }
        catch (FileNotFoundException)
        {
            error = "COMMON.DPC was not found.";
        }
        catch (DirectoryNotFoundException)
        {
            error = "COMMON.DPC was not found.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"COMMON.DPC could not be opened: {ex.Message}";
            unavailable = true;
        }

        return null;
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    private static SourceRevision? CaptureRevision(FileStream stream, string path) =>
        SourceRevision.TryCapture(stream, path, out SourceRevision revision) ? revision : null;

    private static IReadOnlyList<T> Snapshot<T>(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        // OwnedSnapshot is already a detached, read-only wrapper produced by
        // this class. Every other source is copied, including a borrowed view
        // from CreateBorrowed, so a with-expression or CreateSnapshot cannot
        // inherit hidden mutability from its input.
        return items switch
        {
            OwnedSnapshot<T> owned => owned,
            T[] array => Owned((T[])array.Clone()),
            IList<T> list => Owned(list.ToArray()),
            _ => Owned(items.ToArray()),
        };
    }

    private static ReadOnlyListView<T> Borrow<T>(IReadOnlyList<T> items) => new(items);

    private static IReadOnlyList<AssetClassCount> DeriveClasses(IReadOnlyList<AssetEntry> entries)
    {
        Dictionary<ulong, int> counts = new();
        for (int index = 0; index < entries.Count; index++)
        {
            ulong hash = entries[index].ClassHash;
            counts[hash] = counts.GetValueOrDefault(hash) + 1;
        }

        return Owned(counts
            .Select(pair => new AssetClassCount(pair.Key, AssetClass.Name(pair.Key), pair.Value))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToArray());
    }

    private static OwnedSnapshot<T> Owned<T>(IReadOnlyList<T> items) => new(items);

    private sealed class OwnedSnapshot<T>(IReadOnlyList<T> items) : IReadOnlyList<T>, IList<T>
    {
        public T this[int index]
        {
            get => items[index];
            set => throw new NotSupportedException();
        }

        public int Count => items.Count;

        public bool IsReadOnly => true;

        public int IndexOf(T item)
        {
            for (int index = 0; index < items.Count; index++)
            {
                if (EqualityComparer<T>.Default.Equals(items[index], item))
                {
                    return index;
                }
            }

            return -1;
        }

        public bool Contains(T item) => IndexOf(item) >= 0;

        public void CopyTo(T[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            for (int index = 0; index < items.Count; index++)
            {
                array[arrayIndex + index] = items[index];
            }
        }

        public IEnumerator<T> GetEnumerator() => items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void Add(T item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public void Insert(int index, T item) => throw new NotSupportedException();

        public bool Remove(T item) => throw new NotSupportedException();

        public void RemoveAt(int index) => throw new NotSupportedException();
    }

    private sealed class ReadOnlyListView<T>(IReadOnlyList<T> items) : IReadOnlyList<T>
    {
        public T this[int index] => items[index];

        public int Count => items.Count;

        public IEnumerator<T> GetEnumerator() => items.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }
}
