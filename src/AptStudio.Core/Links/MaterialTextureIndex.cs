// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Frozen;
using AptStudio.Core.Collections;
using AptStudio.Core.Materials;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Links;

/// <summary>
/// One material occurrence that stores a texture hash in the listed slots. This is hash-reference
/// discovery, not evidence that the material uses a particular physical texture body.
/// </summary>
public sealed record MaterialTextureUse(
    MaterialEntry Material,
    string Code,
    IReadOnlyList<int> Slots)
{
    public IReadOnlyList<int> Slots { get; } = PublishedList<int>.Copy(Slots);

    public ulong NameHash => Material.NameHash;

    public string ArchiveName => Path.GetFileName(Material.ArchivePath);
}

public sealed record MaterialCodeSlots(
    IReadOnlyList<MaterialEntry> Materials, IReadOnlySet<ulong> TextureHashes);

public sealed record MaterialTextureIndex(
    IReadOnlyDictionary<ulong, IReadOnlyList<MaterialTextureUse>> ByTexture,
    IReadOnlyList<CatalogFailure> Failures,
    int Materials,
    int Slots)
{
    public IReadOnlyDictionary<ulong, IReadOnlyList<MaterialTextureUse>> ByTexture { get; } =
        ByTexture is FrozenDictionary<ulong, IReadOnlyList<MaterialTextureUse>> owned
            && owned.Values.All(rows => rows is PublishedList<MaterialTextureUse>)
            ? owned
            : ByTexture.ToFrozenDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<MaterialTextureUse>)PublishedList<MaterialTextureUse>.Copy(pair.Value));

    public IReadOnlyList<CatalogFailure> Failures { get; } = PublishedList<CatalogFailure>.Copy(Failures);

    public IReadOnlyDictionary<MaterialEntry, string> Codes { get; private init; } =
        FrozenDictionary<MaterialEntry, string>.Empty;
    public IReadOnlyDictionary<string, MaterialCodeSlots> ByCode { get; private init; } =
        FrozenDictionary<string, MaterialCodeSlots>.Empty;

    public static MaterialTextureIndex Load(
        MaterialCatalog catalog,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return Build(catalog.Entries, progress, cancellationToken);
    }

    public static MaterialTextureIndex Build(
        IReadOnlyList<MaterialEntry> entries,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        List<CatalogFailure> failures = new();
        Dictionary<ulong, Dictionary<MaterialEntry, List<int>>> found = new();
        Dictionary<MaterialEntry, string> codes = new();
        int materials = 0;
        int slots = 0;
        IReadOnlyList<IGrouping<string, MaterialEntry>> archives = entries
            .GroupBy(entry => entry.ArchivePath, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToList();
        for (int index = 0; index < archives.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IGrouping<string, MaterialEntry> archive = archives[index];
            progress?.Report(new CatalogProgress(
                index + 1, archives.Count, Path.GetFileName(archive.Key)));
            FileStream stream;
            try
            {
                stream = new FileStream(
                    archive.Key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new CatalogFailure(archive.Key, ex.Message));
                continue;
            }

            using (stream)
            {
                foreach (MaterialEntry entry in archive)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        MaterialData data = MaterialDecoder.Read(stream, entry);
                        materials++;
                        codes.TryAdd(entry, data.Code);
                        foreach (MaterialSlot slot in data.Slots)
                        {
                            slots++;
                            if (!found.TryGetValue(
                                slot.TextureHash,
                                out Dictionary<MaterialEntry, List<int>>? byMaterial))
                            {
                                byMaterial = new Dictionary<MaterialEntry, List<int>>();
                                found.Add(slot.TextureHash, byMaterial);
                            }

                            if (!byMaterial.TryGetValue(entry, out List<int>? slotList))
                            {
                                slotList = new List<int>();
                                byMaterial.Add(entry, slotList);
                            }

                            slotList.Add(slot.Index);
                        }
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException
                        or UnauthorizedAccessException)
                    {
                        failures.Add(new CatalogFailure(archive.Key, ex.Message));
                    }
                }
            }
        }

        var textureIndex = found.ToFrozenDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<MaterialTextureUse>)PublishedList<MaterialTextureUse>.Take(pair.Value
                .Select(item => new MaterialTextureUse(
                    item.Key,
                    codes[item.Key],
                    PublishedList<int>.Take(item.Value.OrderBy(slot => slot).ToArray())))
                .OrderBy(use => use.NameHash)
                .ThenBy(use => use.ArchiveName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(use => use.Material.ArchivePath, StringComparer.Ordinal)
                .ThenBy(use => use.Material.Offset)
                .ToArray()));
        Dictionary<string, HashSet<ulong>> codeTextures = new(StringComparer.OrdinalIgnoreCase);
        foreach ((ulong hash, IReadOnlyList<MaterialTextureUse> uses) in textureIndex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (MaterialTextureUse use in uses)
            {
                if (!codeTextures.TryGetValue(use.Code, out HashSet<ulong>? hashes))
                {
                    hashes = [];
                    codeTextures.Add(use.Code, hashes);
                }

                hashes.Add(hash);
            }
        }

        return new MaterialTextureIndex(
            textureIndex, PublishedList<CatalogFailure>.Take(failures), materials, slots)
        {
            Codes = codes.ToFrozenDictionary(),
            ByCode = codes.Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
                .GroupBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
                .ToFrozenDictionary(
                    group => group.Key,
                    group => new MaterialCodeSlots(
                        PublishedList<MaterialEntry>.Take(group.Select(pair => pair.Key).ToArray()),
                        codeTextures.GetValueOrDefault(group.Key)?.ToFrozenSet() ?? FrozenSet<ulong>.Empty),
                    StringComparer.OrdinalIgnoreCase),
        };
    }
}
