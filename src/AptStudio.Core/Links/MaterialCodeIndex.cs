// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Frozen;
using AptStudio.Core.Assets;
using AptStudio.Core.Collections;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Links;

/// <summary>Indexes code references from material slots, mesh headers and cataloged skin links.</summary>
public sealed class MaterialCodeIndex
{
    private MaterialCodeIndex(
        Dictionary<string, HashSet<AssetEntry>> codes, List<CatalogFailure> failures)
    {
        ByCode = codes.ToFrozenDictionary(
            pair => pair.Key, pair => (IReadOnlySet<AssetEntry>)pair.Value.ToFrozenSet(),
            StringComparer.OrdinalIgnoreCase);
        Failures = PublishedList<CatalogFailure>.Take(failures);
    }

    public IReadOnlyDictionary<string, IReadOnlySet<AssetEntry>> ByCode { get; }
    public IReadOnlyList<CatalogFailure> Failures { get; }

    public static MaterialCodeIndex Build(
        AssetCatalog assets, MaterialCatalog catalog, MaterialTextureIndex textures,
        SkinLinkIndex? skins, CancellationToken cancellationToken = default)
    {
        Dictionary<string, HashSet<AssetEntry>> codes = textures.ByCode.Keys
            .ToDictionary(code => code, _ => new HashSet<AssetEntry>(), StringComparer.OrdinalIgnoreCase);
        List<CatalogFailure> failures = [];
        if (skins is not null)
        {
            failures.AddRange(skins.Failures);
        }

        if (codes.Count == 0)
        {
            return new MaterialCodeIndex(codes, failures);
        }

        // A reference identifies a material hash. A known code can be attributed
        // if all copies in the applicable archive (or global fallback) agree.
        var materialByName = catalog.Entries.GroupBy(entry => entry.NameHash)
            .ToDictionary(group => group.Key, group => new MaterialCodes(
                Agree(group.Select(entry => textures.Codes.GetValueOrDefault(entry))),
                group.GroupBy(entry => entry.ArchivePath, StringComparer.Ordinal).ToDictionary(
                    archive => archive.Key,
                    archive => Agree(archive.Select(entry => textures.Codes.GetValueOrDefault(entry))),
                    StringComparer.Ordinal)));

        Dictionary<AssetEntry, ulong[]> meshNames = ReadMeshReferences(assets, failures, cancellationToken);
        foreach ((AssetEntry mesh, ulong[] names) in meshNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (ulong name in names)
            {
                if (FindCode(name, mesh.ArchivePath) is { } code)
                {
                    codes[code].Add(mesh);
                }
            }
        }

        if (skins is not null)
        {
            foreach (IGrouping<ulong, AssetEntry> meshes in assets.Entries
                .Where(row => row.ClassHash == AssetClass.Mesh).Distinct().GroupBy(row => row.NameHash))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!skins.ByMesh.TryGetValue(meshes.Key, out IReadOnlyList<SkinLinkEntry>? links))
                {
                    continue;
                }

                AssetEntry[] copies = meshes.ToArray();
                if (!meshNames.TryGetValue(copies[0], out ulong[]? initial))
                {
                    continue;
                }

                // Skin links are hash-only. Require common references when
                // there are multiple physical or logical copies of the mesh.
                HashSet<ulong> common = new(initial);
                foreach (AssetEntry copy in copies.Skip(1))
                {
                    common.IntersectWith(meshNames.GetValueOrDefault(copy) ?? []);
                    if (common.Count == 0)
                    {
                        break;
                    }
                }

                foreach (SkinLinkEntry link in links)
                {
                    foreach (AssetEntry skin in link.Occurrences.Count == 0 ? [link.Row] : link.Occurrences)
                    {
                        foreach (ulong name in common)
                        {
                            if (Agree(copies.Select(copy => FindCode(name, copy.ArchivePath, skin.ArchivePath)))
                                is { } code)
                            {
                                codes[code].Add(skin);
                            }
                        }
                    }
                }
            }
        }

        return new MaterialCodeIndex(codes, failures);

        string? FindCode(ulong name, string meshArchive, string? skinArchive = null)
        {
            if (!materialByName.TryGetValue(name, out MaterialCodes? material))
            {
                return null;
            }

            if (skinArchive is not null && material.ByArchive.TryGetValue(skinArchive, out string? skinCode))
            {
                return skinCode;
            }

            return material.ByArchive.GetValueOrDefault(meshArchive, material.Global);
        }
    }

    private static Dictionary<AssetEntry, ulong[]> ReadMeshReferences(
        AssetCatalog assets, List<CatalogFailure> failures, CancellationToken token)
    {
        Dictionary<AssetEntry, ulong[]> result = new();
        foreach (IGrouping<string, AssetEntry> group in assets.Entries
            .Where(row => row.ClassHash == AssetClass.Mesh && row.BodyAvailable)
            .GroupBy(row => row.BodyArchivePath, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using FileStream stream = new(group.Key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                SourceRevision? opened = SourceRevision.TryCapture(stream, group.Key, out SourceRevision revision)
                    ? revision : null;
                List<AssetEntry> read = [];
                foreach (AssetEntry mesh in group.OrderBy(row => row.Row.BodyOffset))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (mesh.Revision is { } expected && expected != opened)
                        {
                            throw new InvalidDataException("Mesh archive changed since cataloging.");
                        }

                        ulong[] names = MeshDecoder.ReadMaterialNames(stream, group.Key, mesh.Row, token);
                        result.TryAdd(mesh, names);
                        read.Add(mesh);
                    }
                    catch (Exception error) when (ReadFault(error))
                    {
                        failures.Add(new CatalogFailure(group.Key, error.Message));
                    }
                }

                if (opened is { } captured && !captured.Matches(group.Key))
                {
                    foreach (AssetEntry mesh in read)
                    {
                        result.Remove(mesh);
                    }

                    failures.Add(new CatalogFailure(group.Key, "Mesh archive changed during indexing."));
                }
            }
            catch (Exception error) when (ReadFault(error))
            {
                failures.Add(new CatalogFailure(group.Key, error.Message));
            }
        }

        return result;
    }

    private static string? Agree(IEnumerable<string?> codes)
    {
        using IEnumerator<string?> enumerator = codes.GetEnumerator();
        if (!enumerator.MoveNext() || string.IsNullOrWhiteSpace(enumerator.Current))
        {
            return null;
        }

        string code = enumerator.Current;
        while (enumerator.MoveNext())
        {
            if (!string.Equals(code, enumerator.Current, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return code;
    }

    private static bool ReadFault(Exception error) =>
        error is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException;

    private sealed record MaterialCodes(string? Global, Dictionary<string, string?> ByArchive);
}
