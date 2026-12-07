// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Assets;

/// <summary>
/// Logical occurrence identity: name hash, physical body, owning archive,
/// stored row extent and the captured source revision. The physical part uses
/// <see cref="BodyKey.PhysicalComparer"/>; archive spellings compare ordinally,
/// matching the physical-source rule. Class hash is deliberately not part of
/// the key because the established browser contract shares one key rule across
/// texture, mesh and skin rows; callers that need a class selector keep it
/// beside the key.
/// </summary>
public readonly struct AssetOccurrenceKey : IEquatable<AssetOccurrenceKey>
{
    private readonly BodyKey _body;
    private readonly string? _archivePath;

    private AssetOccurrenceKey(
        ulong nameHash,
        BodyKey body,
        string archivePath,
        long extent,
        SourceRevision? revision)
    {
        NameHash = nameHash;
        _body = body;
        _archivePath = archivePath;
        Extent = extent;
        Revision = revision;
    }

    public ulong NameHash { get; }

    public BodyKey Body => _body;

    /// <summary>
    /// Full lexical archive path that owns the catalog row. This is the
    /// metadata archive, not necessarily the body source.
    /// </summary>
    public string ArchivePath => _archivePath ?? string.Empty;

    /// <summary>Stored row extent in bytes, from the catalog row.</summary>
    public long Extent { get; }

    public SourceRevision? Revision { get; }

    public static bool TryCreate(
        AssetEntry entry,
        out AssetOccurrenceKey key,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return TryCreate(
            entry.NameHash,
            entry.ArchivePath,
            entry.BodyArchivePath,
            entry.Row.BodyOffset,
            entry.Row.CompressedSize,
            entry.Revision,
            out key,
            out error);
    }

    public static bool TryCreate(
        ulong nameHash,
        string archivePath,
        string bodyArchivePath,
        long bodyOffset,
        long extent,
        SourceRevision? revision,
        out AssetOccurrenceKey key,
        out string? error)
    {
        key = default;
        if (extent < 0)
        {
            error = $"Occurrence extent {extent} is negative.";
            return false;
        }

        if (!TryNormalize(archivePath, out string fullArchive, out error)
            || !TryNormalize(bodyArchivePath, out string fullBody, out error))
        {
            return false;
        }

        if (!BodyKey.TryCreate(fullBody, bodyOffset, out BodyKey body, out error))
        {
            return false;
        }

        key = new AssetOccurrenceKey(nameHash, body, fullArchive, extent, revision);
        error = null;
        return true;
    }

    public bool Equals(AssetOccurrenceKey other) =>
        NameHash == other.NameHash
        && Extent == other.Extent
        && Revision == other.Revision
        && BodyKey.PhysicalComparer.Equals(Body, other.Body)
        && StringComparer.Ordinal.Equals(ArchivePath, other.ArchivePath);

    public override bool Equals(object? obj) =>
        obj is AssetOccurrenceKey other && Equals(other);

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(NameHash);
        hash.Add(Body, BodyKey.PhysicalComparer);
        hash.Add(ArchivePath, StringComparer.Ordinal);
        hash.Add(Extent);
        hash.Add(Revision);
        return hash.ToHashCode();
    }

    public static bool operator ==(AssetOccurrenceKey left, AssetOccurrenceKey right) =>
        left.Equals(right);

    public static bool operator !=(AssetOccurrenceKey left, AssetOccurrenceKey right) =>
        !left.Equals(right);

    /// <summary>
    /// Lookup identity without the captured extent or revision. Navigation
    /// state can name the archive, body and offset without carrying the row
    /// extent or a revision, so index lookups use this comparer while preview
    /// and export keys keep the full value.
    /// </summary>
    public static IEqualityComparer<AssetOccurrenceKey> LookupComparer { get; } =
        LookupKeyComparer.Instance;

    private sealed class LookupKeyComparer : IEqualityComparer<AssetOccurrenceKey>
    {
        public static readonly LookupKeyComparer Instance = new();

        public bool Equals(AssetOccurrenceKey x, AssetOccurrenceKey y) =>
            x.NameHash == y.NameHash
            && BodyKey.PhysicalComparer.Equals(x.Body, y.Body)
            && StringComparer.Ordinal.Equals(x.ArchivePath, y.ArchivePath);

        public int GetHashCode(AssetOccurrenceKey obj)
        {
            HashCode hash = new();
            hash.Add(obj.NameHash);
            hash.Add(obj.Body, BodyKey.PhysicalComparer);
            hash.Add(obj.ArchivePath, StringComparer.Ordinal);
            return hash.ToHashCode();
        }
    }

    /// <summary>
    /// Stable textual form for preview keys. Components cannot contain '|' in
    /// a Windows file name, so the separator is unambiguous.
    /// </summary>
    public override string ToString()
    {
        string revision = Revision is { } captured
            ? $"{captured.Length}@{captured.LastWriteTimeUtc.Ticks}"
            : "-";
        return $"{NameHash:X16}|{ArchivePath}|{Body.FullPath}|{Body.Offset}|{Extent}|{revision}";
    }

    private static bool TryNormalize(string? path, out string fullPath, out string? error)
    {
        fullPath = string.Empty;
        if (string.IsNullOrEmpty(path))
        {
            error = "Occurrence path is empty.";
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(path);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException)
        {
            error = $"Occurrence path '{path}' is invalid: {ex.Message}";
            return false;
        }
    }
}
