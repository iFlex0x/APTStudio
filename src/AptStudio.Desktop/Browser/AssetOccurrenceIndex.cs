// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Session-scoped index for exact physical occurrence lookups. The browser
/// otherwise scans the whole catalog for every mesh, skin and texture
/// selection. Keys keep the archive, body path, body offset and logical name;
/// a hash alone is not an occurrence.
/// </summary>
internal sealed class AssetOccurrenceIndex
{
    private readonly Dictionary<LookupKey, AssetEntry> _objects;
    private readonly Dictionary<ulong, List<AssetEntry>> _bitmaps;

    private AssetOccurrenceIndex(
        Dictionary<LookupKey, AssetEntry> objects,
        Dictionary<ulong, List<AssetEntry>> bitmaps)
    {
        _objects = objects;
        _bitmaps = bitmaps;
    }

    public static AssetOccurrenceIndex Empty { get; } =
        new(
            new Dictionary<LookupKey, AssetEntry>(LookupKeyComparer.Instance),
            new Dictionary<ulong, List<AssetEntry>>());

    public static AssetOccurrenceIndex Create(
        IReadOnlyList<AssetEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Dictionary<LookupKey, AssetEntry> objects = new(LookupKeyComparer.Instance);
        Dictionary<ulong, List<AssetEntry>> bitmaps = new();
        for (int index = 0; index < entries.Count; index++)
        {
            if ((index & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            AssetEntry entry = entries[index];
            if (entry.ClassHash is AssetClass.Mesh or AssetClass.Skin)
            {
                if (TryKey(entry, out LookupKey key))
                {
                    objects.TryAdd(key, entry);
                }

                continue;
            }

            if (!entry.IsBitmap || entry.Bitmap is null)
            {
                continue;
            }

            if (!bitmaps.TryGetValue(entry.NameHash, out List<AssetEntry>? rows))
            {
                rows = new List<AssetEntry>();
                bitmaps.Add(entry.NameHash, rows);
            }

            rows.Add(entry);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new AssetOccurrenceIndex(objects, bitmaps);
    }

    public AssetEntry? FindMesh(
        ulong nameHash,
        string archivePath,
        string bodyArchivePath,
        long bodyOffset) =>
        Find(AssetClass.Mesh, nameHash, archivePath, bodyArchivePath, bodyOffset);

    public AssetEntry? FindSkin(
        ulong nameHash,
        string archivePath,
        string bodyArchivePath,
        long bodyOffset) =>
        Find(AssetClass.Skin, nameHash, archivePath, bodyArchivePath, bodyOffset);

    public AssetEntry? FindTexture(
        ulong nameHash,
        string archivePath,
        string bodyArchivePath,
        long bodyOffset)
    {
        if (!_bitmaps.TryGetValue(nameHash, out List<AssetEntry>? rows))
        {
            return null;
        }

        if (!TryKey(
            AssetClass.Bitmap,
            nameHash,
            archivePath,
            bodyArchivePath,
            bodyOffset,
            extent: 0,
            revision: null,
            out LookupKey key))
        {
            return null;
        }

        foreach (AssetEntry entry in rows)
        {
            if (TryKey(entry, out LookupKey candidate)
                && LookupKeyComparer.Instance.Equals(candidate, key))
            {
                return entry;
            }
        }

        return null;
    }

    private static bool TryKey(AssetEntry entry, out LookupKey key)
    {
        if (AssetOccurrenceKey.TryCreate(entry, out AssetOccurrenceKey occurrence, out _))
        {
            key = new LookupKey(entry.ClassHash, occurrence);
            return true;
        }

        key = default;
        return false;
    }

    private static bool TryKey(
        ulong classHash,
        ulong nameHash,
        string archivePath,
        string bodyArchivePath,
        long bodyOffset,
        long extent,
        SourceRevision? revision,
        out LookupKey key)
    {
        if (AssetOccurrenceKey.TryCreate(
            nameHash,
            archivePath,
            bodyArchivePath,
            bodyOffset,
            extent,
            revision,
            out AssetOccurrenceKey occurrence,
            out _))
        {
            key = new LookupKey(classHash, occurrence);
            return true;
        }

        key = default;
        return false;
    }

    /// <summary>
    /// Distinct bitmap occurrences for one name hash, ordered by archive name
    /// then exact archive path and body offset so equal names stay deterministic.
    /// </summary>
    public IReadOnlyList<AssetEntry> TextureCopies(ulong nameHash)
    {
        if (!_bitmaps.TryGetValue(nameHash, out List<AssetEntry>? rows))
        {
            return Array.Empty<AssetEntry>();
        }

        List<AssetEntry> copies = new(rows.Count);
        HashSet<AssetOccurrenceKey> seen = new(AssetOccurrenceKey.LookupComparer);
        foreach (AssetEntry entry in rows)
        {
            if (AssetOccurrenceKey.TryCreate(entry, out AssetOccurrenceKey key, out _)
                && seen.Add(key))
            {
                copies.Add(entry);
            }
        }

        copies.Sort(static (left, right) =>
        {
            int order = string.Compare(
                Path.GetFileName(left.ArchivePath),
                Path.GetFileName(right.ArchivePath),
                StringComparison.OrdinalIgnoreCase);
            if (order != 0)
            {
                return order;
            }

            order = string.Compare(
                left.ArchivePath, right.ArchivePath, StringComparison.Ordinal);
            return order != 0
                ? order
                : left.Row.BodyOffset.CompareTo(right.Row.BodyOffset);
        });
        return copies;
    }

    private AssetEntry? Find(
        ulong classHash,
        ulong nameHash,
        string archivePath,
        string bodyArchivePath,
        long bodyOffset) =>
        TryKey(
            classHash,
            nameHash,
            archivePath,
            bodyArchivePath,
            bodyOffset,
            extent: 0,
            revision: null,
            out LookupKey key)
            ? _objects.GetValueOrDefault(key)
            : null;

    private readonly record struct LookupKey(
        ulong ClassHash,
        AssetOccurrenceKey Occurrence);

    private sealed class LookupKeyComparer : IEqualityComparer<LookupKey>
    {
        public static readonly LookupKeyComparer Instance = new();

        public bool Equals(LookupKey x, LookupKey y) =>
            x.ClassHash == y.ClassHash
            && AssetOccurrenceKey.LookupComparer.Equals(x.Occurrence, y.Occurrence);

        public int GetHashCode(LookupKey obj)
        {
            HashCode hash = new();
            hash.Add(obj.ClassHash);
            hash.Add(
                AssetOccurrenceKey.LookupComparer.GetHashCode(obj.Occurrence));
            return hash.ToHashCode();
        }
    }
}
