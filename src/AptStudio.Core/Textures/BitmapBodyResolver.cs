// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;

namespace AptStudio.Core.Textures;

internal sealed record BitmapBodyContent(BitmapHead Head, byte[] Body);

/// <summary>
/// Resolves one bitmap name hash to a physical body. Raw-identical copies are
/// equivalent without decoding; differing copies are equivalent when the
/// decoded stored mip chain and every semantic header field match. Decoding
/// the block codec is unnecessary because the stored chain is the exact input
/// to it. Candidates are read and discarded one comparison at a time, so the
/// working set is bounded by the two bodies being compared rather than by the
/// number of physical copies.
/// </summary>
public sealed class BitmapBodyResolver
{
    private readonly BodyOccurrenceIndex _index;
    private readonly CurrentValueCache<
        (ulong NameHash, string Context),
        BodyOccurrenceResolution> _resolved = new();

    public BitmapBodyResolver(IEnumerable<AssetEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _index = BodyOccurrenceIndex.Create(
            entries.Where(entry => entry.ClassHash == AssetClass.Bitmap));
    }

    public static BitmapBodyResolver Empty { get; } = new(Array.Empty<AssetEntry>());

    public int Count => _index.Count;

    public IReadOnlyList<BodyOccurrence> Find(ulong nameHash) =>
        _index.Find(AssetClass.Bitmap, nameHash);

    public BodyOccurrenceResolution Resolve(
        ulong nameHash,
        CancellationToken cancellationToken = default) =>
        Resolve(nameHash, preferredArchives: null, cancellationToken);

    /// <summary>
    /// Resolves one hash inside the union of the supplied context archives,
    /// then applies the same physical-body equivalence rule. The archives are
    /// a context selector, not proof by themselves: every body in the selected
    /// context still has to agree. A hash with no context copy falls back to
    /// all catalog occurrences. Returned occurrences always cover the full
    /// catalog so callers can show every candidate; only the accepted set is
    /// context-scoped.
    /// </summary>
    public BodyOccurrenceResolution Resolve(
        ulong nameHash,
        IReadOnlyList<string>? preferredArchives,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<BodyOccurrence> occurrences = Find(nameHash);
        IReadOnlyList<BodyOccurrence> selected =
            SelectArchiveContext(occurrences, preferredArchives);
        string context = ContextKey(selected, occurrences);
        (ulong NameHash, string Context) key = (nameHash, context);
        return _resolved.GetOrAdd(
            key,
            cached => BodyOccurrenceResolver.IsCurrent(cached.Occurrences, out _),
            () =>
            {
                ContentCache content = new();
                BodyOccurrenceResolution resolution = BodyOccurrenceResolver.ResolveSequential(
                    AssetClass.Bitmap,
                    nameHash,
                    selected,
                    entry => Probe(entry, content, cancellationToken),
                    (left, right, token) => Equivalent(left, right, token, content),
                    cancellationToken);
                resolution = PreferParsedHead(resolution);
                return ReferenceEquals(selected, occurrences)
                    ? resolution
                    : resolution with { Occurrences = occurrences };
            });
    }

    // A physical body can have several catalog rows. Prefer a row whose
    // catalog scan retained the parsed header so a duplicate alias without a
    // head cannot make an otherwise decodable body look unreadable.
    private static BodyOccurrenceResolution PreferParsedHead(
        BodyOccurrenceResolution resolution)
    {
        if (!resolution.IsResolved || resolution.Representative is not { } occurrence)
        {
            return resolution;
        }

        AssetEntry? parsed = resolution.AcceptedRows.FirstOrDefault(row =>
            row.Bitmap is not null
            && BodyKey.TryCreate(row, out BodyKey key, out _)
            && BodyKey.PhysicalComparer.Equals(key, occurrence.Key));
        return parsed is null || ReferenceEquals(parsed, resolution.RepresentativeRow)
            ? resolution
            : resolution with { SelectedRow = parsed };
    }

    private static IReadOnlyList<BodyOccurrence> SelectArchiveContext(
        IReadOnlyList<BodyOccurrence> occurrences,
        IReadOnlyList<string>? preferredArchives)
    {
        if (preferredArchives is not { Count: > 0 })
        {
            return occurrences;
        }

        List<BodyOccurrence> selected = occurrences
            .Where(occurrence => occurrence.Rows.Any(
                row => preferredArchives.Any(
                    archive => SameArchive(row.ArchivePath, archive))))
            .ToList();
        return selected.Count > 0 ? selected : occurrences;
    }

    private static string ContextKey(
        IReadOnlyList<BodyOccurrence> selected,
        IReadOnlyList<BodyOccurrence> all) =>
        ReferenceEquals(selected, all)
            ? string.Empty
            : string.Join(
                "\n",
                selected.Select(occurrence => occurrence.Key.FullPath + "@" + occurrence.Key.Offset));

    private static bool SameArchive(string left, string right) =>
        BodyPaths.SamePath(left, right);

    private static bool Equivalent(
        AssetEntry left,
        AssetEntry right,
        CancellationToken cancellationToken,
        ContentCache content)
    {
        if (left.NameHash != right.NameHash
            || left.ClassHash != right.ClassHash
            || left.LinkHash != right.LinkHash)
        {
            return false;
        }

        if (BodyContent.RowsEquivalent(left, right, cancellationToken))
        {
            return true;
        }

        // The sequential resolver probes the candidate immediately before this
        // comparison, so the cache holds the primary and current body. Any
        // other pair is read on demand; no body is retained per occurrence.
        BitmapBodyContent leftContent = content.Get(left, cancellationToken);
        BitmapBodyContent rightContent = content.Get(right, cancellationToken);
        return HeadEquivalent(leftContent.Head, rightContent.Head)
            && StoredPayload(leftContent).SequenceEqual(StoredPayload(rightContent));
    }

    private static ReadOnlySpan<byte> StoredPayload(BitmapBodyContent content) =>
        content.Body.AsSpan(0, (int)content.Head.StoredSize);

    private static bool HeadEquivalent(BitmapHead left, BitmapHead right) =>
        left.NameHash == right.NameHash
        && left.LinkHash == right.LinkHash
        && left.Kind == right.Kind
        && left.Width == right.Width
        && left.Height == right.Height
        && left.Surfaces == right.Surfaces
        && left.MipCount == right.MipCount
        && left.StoredSize == right.StoredSize
        && left.FormatKeyRaw == right.FormatKeyRaw;

    private static string? Probe(
        AssetEntry entry,
        ContentCache content,
        CancellationToken cancellationToken)
    {
        try
        {
            // The previous candidate has already been compared by the
            // sequential resolver; release it before reading the next one so
            // the peak is the primary plus the candidate under probe.
            content.BeginProbe();
            content.Add(entry, ReadContent(entry, cancellationToken));
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            return ex.Message;
        }
    }

    // At most the first decodable body and the candidate currently being
    // compared are retained. The sequential resolver invokes comparison before
    // probing the next candidate, so this two-slot cache removes the repeated
    // primary decode without reintroducing per-occurrence retention.
    private sealed class ContentCache
    {
        private AssetEntry? _primaryEntry;
        private BitmapBodyContent? _primary;
        private AssetEntry? _lastEntry;
        private BitmapBodyContent? _last;

        public void BeginProbe()
        {
            _lastEntry = null;
            _last = null;
        }

        public void Add(AssetEntry entry, BitmapBodyContent content)
        {
            if (_primary is null)
            {
                _primaryEntry = entry;
                _primary = content;
                return;
            }

            _lastEntry = entry;
            _last = content;
        }

        public BitmapBodyContent Get(AssetEntry entry, CancellationToken cancellationToken)
        {
            if (ReferenceEquals(_primaryEntry, entry) && _primary is not null)
            {
                return _primary;
            }

            if (ReferenceEquals(_lastEntry, entry) && _last is not null)
            {
                return _last;
            }

            return ReadContent(entry, cancellationToken);
        }
    }

    private static BitmapBodyContent ReadContent(
        AssetEntry entry,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using FileStream stream = new(
            entry.BodyArchivePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        string source = $"{Path.GetFileName(entry.BodyArchivePath)} 0x{entry.NameHash:X16}";
        RowExtent.Check(stream, source, entry.Row, BitmapHead.HeaderSize);
        byte[] header = BodyRead.ReadExactlyAt(
            stream, entry.Row.BodyOffset, BitmapHead.HeaderSize, source, cancellationToken);
        BitmapHead head = BitmapHead.Parse(header, source);
        if (head.NameHash != entry.NameHash)
        {
            throw new InvalidDataException(
                $"{source}: body name 0x{head.NameHash:X16} != row name 0x{entry.NameHash:X16}.");
        }

        if (head.BodySize > ResourceLimits.TextureBodyBytes)
        {
            throw new InvalidDataException(
                $"{source}: texture body {head.BodySize} exceeds the measured "
                + $"{ResourceLimits.TextureBodyBytes}-byte cap.");
        }

        long payloadSize = head.Storage == BitmapStorage.Raw
            ? head.BodySize
            : head.CompressedSize;
        long rowEnd = entry.Row.BodyOffset + entry.Row.CompressedSize;
        long payloadEnd = entry.Row.BodyOffset + head.PayloadOffset + payloadSize;
        if (payloadEnd != rowEnd)
        {
            throw new InvalidDataException(
                $"{source}: payload ends at {payloadEnd}, row ends at {rowEnd}.");
        }

        byte[] body;
        if (head.Storage == BitmapStorage.Raw)
        {
            body = BodyRead.ReadExactlyAt(
                stream,
                entry.Row.BodyOffset + head.PayloadOffset,
                (int)head.StoredSize,
                source,
                cancellationToken);
        }
        else
        {
            long payloadAt = entry.Row.BodyOffset + head.PayloadOffset;
            byte[] frame = BodyRead.ReadExactlyAt(
                stream, payloadAt, 8, source, cancellationToken);
            uint unpacked = BinaryPrimitives.ReadUInt32LittleEndian(frame);
            uint compressed = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
            if (unpacked != head.BodySize || compressed != head.CompressedSize)
            {
                throw new InvalidDataException(
                    $"{source}: LZ4 prefix {unpacked}/{compressed} "
                    + $"!= header {head.BodySize}/{head.CompressedSize}.");
            }

            body = BodyRead.ReadLz4Frame(
                stream, payloadAt, unpacked, compressed, source, cancellationToken);
        }

        return new BitmapBodyContent(head, body);
    }
}
