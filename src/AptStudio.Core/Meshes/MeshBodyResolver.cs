// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;

namespace AptStudio.Core.Meshes;

/// <summary>
/// Resolves one mesh name hash to a physical body. Byte-identical copies are
/// equivalent; a corrupt candidate is skipped only when another candidate
/// decodes; multiple decodable differing bodies are ambiguous. No catalog
/// ordering is used as a preference.
/// </summary>
public sealed class MeshBodyResolver
{
    private readonly BodyOccurrenceIndex _index;
    private readonly CurrentValueCache<ulong, BodyOccurrenceResolution> _resolved = new();

    public MeshBodyResolver(IEnumerable<AssetEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _index = BodyOccurrenceIndex.Create(
            entries.Where(entry => entry.ClassHash == AssetClass.Mesh));
    }

    public static MeshBodyResolver Empty { get; } = new(Array.Empty<AssetEntry>());

    public int Count => _index.Count;

    public IReadOnlyList<BodyOccurrence> Find(ulong nameHash) =>
        _index.Find(AssetClass.Mesh, nameHash);

    public BodyOccurrenceResolution Resolve(
        ulong nameHash,
        CancellationToken cancellationToken = default)
    {
        return _resolved.GetOrAdd(
            nameHash,
            cached => BodyOccurrenceResolver.IsCurrent(cached.Occurrences, out _),
            () => ResolveUncached(nameHash, cancellationToken));
    }

    private BodyOccurrenceResolution ResolveUncached(
        ulong nameHash,
        CancellationToken cancellationToken)
    {
        bool Equivalent(
            AssetEntry left,
            AssetEntry right,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // Flags, decompressed size and U2/U3 are not consumed by MeshDecoder.
            // The decoded header, link block and payload below are the complete
            // mesh content the supported operations use.
            if (left.NameHash != right.NameHash
                || left.ClassHash != right.ClassHash
                || left.LinkHash != right.LinkHash)
            {
                return false;
            }

            // The stored bytes are the exact body content in this comparison.
            // Most duplicate occurrences are byte-identical; compare them
            // without retaining a decoded payload for every candidate.
            if (BodyContent.RowsEquivalent(left, right, token))
            {
                return true;
            }

            using FileStream leftStream = OpenRead(left.BodyArchivePath);
            using FileStream rightStream = OpenRead(right.BodyArchivePath);
            MeshBodyContent leftContent = MeshDecoder.ReadRaw(
                leftStream, left.BodyArchivePath, left.Row, token);
            MeshBodyContent rightContent = MeshDecoder.ReadRaw(
                rightStream, right.BodyArchivePath, right.Row, token);
            if (!HeadEquivalent(leftContent.Head, rightContent.Head)
                || !PayloadEquivalent(leftContent.Payload, rightContent.Payload, token))
            {
                return false;
            }

            return MeshDecoder.LinkBlocksEquivalent(
                leftStream,
                left.Row,
                leftContent.Head,
                rightStream,
                right.Row,
                rightContent.Head,
                $"{Path.GetFileName(left.BodyArchivePath)} 0x{left.NameHash:X16}",
                $"{Path.GetFileName(right.BodyArchivePath)} 0x{right.NameHash:X16}",
                token);
        }

        string? Probe(AssetEntry entry)
        {
            try
            {
                using FileStream stream = OpenRead(entry.BodyArchivePath);
                _ = MeshDecoder.Read(
                    stream, entry.BodyArchivePath, entry.Row, cancellationToken);
                return null;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException or NotSupportedException)
            {
                return ex.Message;
            }
        }

        return BodyOccurrenceResolver.Resolve(
            AssetClass.Mesh,
            nameHash,
            Find(nameHash),
            Probe,
            Equivalent,
            cancellationToken);
    }

    private static bool PayloadEquivalent(
        byte[] left,
        byte[] right,
        CancellationToken cancellationToken)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        const int chunk = 64 * 1024;
        for (int offset = 0; offset < left.Length; offset += chunk)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(chunk, left.Length - offset);
            if (!left.AsSpan(offset, count).SequenceEqual(
                right.AsSpan(offset, count)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HeadEquivalent(MeshHead left, MeshHead right) =>
        left.NameHash == right.NameHash
        && left.LinkHash == right.LinkHash
        && left.LinkSize == right.LinkSize
        && left.BodySize == right.BodySize
        && left.Version == right.Version;

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
}
