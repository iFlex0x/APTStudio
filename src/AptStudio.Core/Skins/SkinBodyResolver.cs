// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;

namespace AptStudio.Core.Skins;

/// <summary>
/// Resolves one skin name hash to a physical body. Raw-identical copies are
/// equivalent without decoding; differing copies are equivalent when the
/// decoded skin body and link block match. A single decodable candidate is a
/// diagnosed fallback; multiple decodable differing bodies are ambiguous.
/// </summary>
public sealed class SkinBodyResolver
{
    private readonly BodyOccurrenceIndex _index;
    private readonly CurrentValueCache<ulong, BodyOccurrenceResolution> _resolved = new();

    public SkinBodyResolver(IEnumerable<AssetEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _index = BodyOccurrenceIndex.Create(
            entries.Where(entry => entry.ClassHash == AssetClass.Skin));
    }

    public static SkinBodyResolver Empty { get; } = new(Array.Empty<AssetEntry>());

    public int Count => _index.Count;

    public IReadOnlyList<BodyOccurrence> Find(ulong nameHash) =>
        _index.Find(AssetClass.Skin, nameHash);

    public BodyOccurrenceResolution Resolve(
        ulong nameHash,
        CancellationToken cancellationToken = default) =>
        _resolved.GetOrAdd(
            nameHash,
            cached => BodyOccurrenceResolver.IsCurrent(cached.Occurrences, out _),
            () => BodyOccurrenceResolver.Resolve(
                AssetClass.Skin,
                nameHash,
                Find(nameHash),
                Probe,
                Equivalent,
                cancellationToken));

    private static bool Equivalent(
        AssetEntry left,
        AssetEntry right,
        CancellationToken cancellationToken)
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

        using FileStream leftStream = OpenRead(left.BodyArchivePath);
        using FileStream rightStream = OpenRead(right.BodyArchivePath);
        SkinBodyContent leftContent = SkinDecoder.ReadRaw(
            leftStream, left.BodyArchivePath, left.Row);
        SkinBodyContent rightContent = SkinDecoder.ReadRaw(
            rightStream, right.BodyArchivePath, right.Row);
        return HeadEquivalent(leftContent.Head, rightContent.Head)
            && leftContent.LinkBlock.AsSpan().SequenceEqual(rightContent.LinkBlock)
            && leftContent.Body.AsSpan().SequenceEqual(rightContent.Body);
    }

    private static bool HeadEquivalent(SkinHead left, SkinHead right) =>
        left.NameHash == right.NameHash
        && left.LinkHash == right.LinkHash
        && left.LinkSize == right.LinkSize
        && left.BodySize == right.BodySize
        && left.Version == right.Version;

    private static string? Probe(AssetEntry entry)
    {
        try
        {
            using FileStream stream = OpenRead(entry.BodyArchivePath);
            _ = SkinDecoder.ReadRaw(stream, entry.BodyArchivePath, entry.Row);
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            return ex.Message;
        }
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
}
