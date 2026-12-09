// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Collections;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Links;

/// <summary>Resolves draw order and body evidence without decoding bitmap pixels.</summary>
public sealed class ModelDependencyResolver
{
    private readonly Dictionary<ulong, List<MaterialEntry>> _materials;
    private readonly BitmapBodyResolver _bitmapBodies;

    public ModelDependencyResolver(
        IEnumerable<MaterialEntry> materials,
        IEnumerable<AssetEntry> bitmaps,
        BitmapBodyResolver? bitmapBodies = null)
    {
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(bitmaps);
        _materials = new Dictionary<ulong, List<MaterialEntry>>();
        foreach (MaterialEntry entry in materials)
        {
            if (!_materials.TryGetValue(entry.NameHash, out List<MaterialEntry>? rows))
            {
                rows = new List<MaterialEntry>();
                _materials.Add(entry.NameHash, rows);
            }

            rows.Add(entry);
        }

        _bitmapBodies = bitmapBodies ?? new BitmapBodyResolver(bitmaps);
    }

    public ModelDependencyResolution Resolve(
        ModelDependencyRequest request,
        CancellationToken cancellationToken = default,
        bool includeAllSlots = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Surface);
        cancellationToken.ThrowIfCancellationRequested();

        List<string> diagnostics = new();
        string? invalid = Validate(request);
        if (invalid is not null)
        {
            return Result(
                request,
                ModelDependencyKind.Unresolved,
                ordered: false,
                Array.Empty<ModelDrawDependency>(),
                [invalid]);
        }

        if (request.Surface.Draws.Count == 0)
        {
            return Result(
                request,
                ModelDependencyKind.Unresolved,
                ordered: false,
                Array.Empty<ModelDrawDependency>(),
                ["the mesh surface declares no draws."]);
        }

        Dictionary<ulong, MaterialOutcome> materials = new();
        foreach (ulong name in request.Surface.MaterialNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!materials.ContainsKey(name))
            {
                materials.Add(
                    name,
                    ResolveMaterial(name, request, diagnostics, cancellationToken));
            }
        }

        Dictionary<ulong, ulong> signatures = new();
        foreach (KeyValuePair<ulong, MaterialOutcome> pair in materials)
        {
            if (pair.Value.Kind == ModelMaterialKind.Resolved
                && pair.Value.Material is { } selected
                && selected.Data.Signature != 0)
            {
                signatures[pair.Key] = selected.Data.Signature;
            }
        }

        IReadOnlyList<ulong> packets = request.SkinPart?.Packets ?? Array.Empty<ulong>();
        int drawCount = request.Surface.Draws.Count;
        int names = request.Surface.MaterialNames.Count;
        IReadOnlyList<ulong>? order = MeshMaterialBinding.Order(
            request.Surface.MaterialNames,
            signatures,
            packets,
            drawCount,
            splitSurface: !request.Surface.SplitVertexCounts.IsEmpty);
        if (order is null)
        {
            if (drawCount > 1 && names < drawCount)
            {
                if (packets.Count != drawCount)
                {
                    diagnostics.Add(
                        $"the mesh declares {names} material name(s) for {drawCount} draws and "
                        + $"the skin part supplies {packets.Count} packet signature(s).");
                }
                else if (request.Surface.SplitVertexCounts.IsEmpty)
                {
                    diagnostics.Add(
                        $"the mesh declares {names} material name(s) for {drawCount} draws; "
                        + "repeated material names are only established on split meshes.");
                }
                else
                {
                    diagnostics.Add(
                        $"the mesh declares {names} material name(s) for {drawCount} draws; "
                        + "the packet signatures do not uniquely cover the repeated draws.");
                }
            }
            else if (drawCount > 1 && packets.Count != drawCount)
            {
                diagnostics.Add(
                    $"the mesh declares {names} material name(s) for {drawCount} draws and "
                    + $"the skin part supplies {packets.Count} packet signature(s).");
            }
            else
            {
                diagnostics.Add(
                    "draw order cannot be established from the declared material names and "
                    + "the supplied packet evidence.");
            }

            return Result(
                request,
                ModelDependencyKind.Unresolved,
                ordered: false,
                Array.Empty<ModelDrawDependency>(),
                diagnostics);
        }

        bool inferred = request.Surface.Draws.Count > 1 && packets.Count > 0;
        Dictionary<ulong, ModelTextureEvidence> textures = new();
        Dictionary<ulong, IReadOnlyList<ModelSlotTexture>> slotCache = new();
        List<ModelDrawDependency> draws = new(order.Count);
        for (int draw = 0; draw < order.Count; draw++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong name = order[draw];
            MaterialOutcome material = materials[name];
            ModelTextureEvidence texture;
            if (material.Kind != ModelMaterialKind.Resolved
                || material.Material is not { } selectedMaterial)
            {
                texture = MissingTexture(ModelTextureKind.MissingMaterial);
            }
            else if (textures.TryGetValue(name, out ModelTextureEvidence? known))
            {
                texture = known;
            }
            else
            {
                MaterialSlot? slotZero = selectedMaterial.Data.Slots.FirstOrDefault(
                    slot => slot.Index == 0);
                texture = slotZero is null
                    ? MissingTexture(ModelTextureKind.MissingSlot)
                    : ResolveTexture(
                        selectedMaterial, slotZero, request, cancellationToken);
                textures.Add(name, texture);
            }

            IReadOnlyList<ModelSlotTexture> slots = [];
            if (includeAllSlots
                && material.Kind == ModelMaterialKind.Resolved
                && material.Material is { } slotMaterial)
            {
                if (slotCache.TryGetValue(name, out IReadOnlyList<ModelSlotTexture>? cached))
                {
                    slots = cached;
                }
                else
                {
                    slots = ResolveSlots(
                        slotMaterial, texture, request, cancellationToken);
                    slotCache.Add(name, slots);
                }
            }

            draws.Add(new ModelDrawDependency(
                draw,
                name,
                inferred,
                material.Kind,
                material.Material?.Entry,
                material.Candidates,
                texture,
                material.Diagnostics)
            {
                MaterialCode = material.Material?.Data.Code,
                Slots = slots,
                IsTransparentPreview = material.Material is { } evidence
                    && MaterialPreviewSemantics.IsTransparentOverlay(evidence.Data.Code),
            });
        }

        ModelDependencyKind kind = Classify(draws);
        return Result(request, kind, ordered: true, draws, diagnostics);
    }

    /// <summary>
    /// Cache reuse requires a matching captured revision for every contributing body.
    /// First reads use <see cref="IsReadableRow"/>.
    /// </summary>
    public static bool IsCurrent(ModelDependencyResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Request is { } request)
        {
            if (!IsVerifiedCurrentRow(
                    request.Mesh.BodyArchivePath, request.Mesh.Revision))
            {
                return false;
            }

            if (request.SkinPart is { } skin
                && !IsVerifiedCurrentRow(skin.BodyArchivePath, skin.Revision))
            {
                return false;
            }
        }

        foreach (ModelDrawDependency draw in resolution.Draws)
        {
            // An equivalent material candidate can change independently of the selected body.
            if (draw.Material is { } material
                && !IsVerifiedCurrentRow(material.ArchivePath, material.Revision))
            {
                return false;
            }

            foreach (MaterialEntry candidate in draw.MaterialCandidates)
            {
                if (!IsVerifiedCurrentRow(candidate.ArchivePath, candidate.Revision))
                {
                    return false;
                }
            }

            foreach (ModelBitmapCandidateGroup group in draw.Texture.Groups)
            {
                foreach (AssetEntry candidate in group.Candidates)
                {
                    if (!IsVerifiedCurrentRow(
                        candidate.BodyArchivePath, candidate.Revision))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static ModelDependencyKind Classify(IReadOnlyList<ModelDrawDependency> draws)
    {
        bool anyResolved = false;
        bool anyConflict = false;
        bool allResolved = true;
        foreach (ModelDrawDependency draw in draws)
        {
            anyConflict |= draw.MaterialKind == ModelMaterialKind.Conflicting
                || draw.Texture.Kind == ModelTextureKind.ConflictingBitmap;
            anyResolved |= draw.MaterialKind == ModelMaterialKind.Resolved;
            allResolved &= draw.IsResolved;
        }

        if (anyConflict)
        {
            return ModelDependencyKind.Conflicting;
        }

        if (allResolved)
        {
            return ModelDependencyKind.Resolved;
        }

        return anyResolved ? ModelDependencyKind.Partial : ModelDependencyKind.Unresolved;
    }

    private MaterialOutcome ResolveMaterial(
        ulong name,
        ModelDependencyRequest request,
        List<string> resolutionDiagnostics,
        CancellationToken cancellationToken)
    {
        if (!_materials.TryGetValue(name, out List<MaterialEntry>? occurrences))
        {
            resolutionDiagnostics.Add($"material 0x{name:X16} was not found.");
            return new MaterialOutcome(
                ModelMaterialKind.Missing,
                null,
                Array.Empty<MaterialEntry>(),
                Array.Empty<string>());
        }

        IReadOnlyList<MaterialEntry> group = SelectContextGroup(
            occurrences,
            PreferredArchives(request, []),
            entry => entry.ArchivePath);
        List<MaterialEntry> distinct = DistinctMaterialBodies(group);
        List<string> diagnostics = new();
        if (distinct.Count == 0)
        {
            diagnostics.Add($"material 0x{name:X16} has no physical body.");
            return new MaterialOutcome(
                ModelMaterialKind.Missing,
                null,
                Array.Empty<MaterialEntry>(),
                diagnostics);
        }

        MaterialData primary;
        try
        {
            primary = ReadMaterial(distinct[0]);
        }
        catch (Exception ex) when (IsDataError(ex))
        {
            diagnostics.Add(
                $"material 0x{name:X16} at {Describe(distinct[0])} is unreadable: {ex.Message}");
            return new MaterialOutcome(
                ModelMaterialKind.Unavailable, null, distinct, diagnostics);
        }

        for (int index = 1; index < distinct.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MaterialEntry other = distinct[index];
            try
            {
                if (StoredBytesEqual(distinct[0], other, cancellationToken))
                {
                    continue;
                }

                if (!Equivalent(primary, ReadMaterial(other)))
                {
                    diagnostics.Add(
                        $"material 0x{name:X16} has differing physical bodies: "
                        + $"{Describe(distinct[0])}, {Describe(other)}. No body was selected.");
                    return new MaterialOutcome(
                        ModelMaterialKind.Conflicting, null, distinct, diagnostics);
                }
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                diagnostics.Add(
                    $"material 0x{name:X16} candidate {Describe(other)} is unreadable: "
                    + ex.Message);
                return new MaterialOutcome(
                    ModelMaterialKind.Unavailable, null, distinct, diagnostics);
            }
        }

        return new MaterialOutcome(
            ModelMaterialKind.Resolved,
            new MaterialEvidence(distinct[0], primary, MaterialArchives(distinct)),
            distinct,
            diagnostics);
    }

    private ModelTextureEvidence ResolveTexture(
        MaterialEvidence material,
        MaterialSlot slot,
        ModelDependencyRequest request,
        CancellationToken cancellationToken)
    {
        if (slot.TextureHash == 0)
        {
            return MissingTexture(ModelTextureKind.MissingSlot);
        }

        // A material stores a hash without an archive. All copies in the model's
        // context must agree; if none exist there, compare all catalog copies.
        BodyOccurrenceResolution resolution = _bitmapBodies.Resolve(
            slot.TextureHash,
            PreferredArchives(request, material.Archives),
            cancellationToken);
        List<string> diagnostics = resolution.Diagnostics.ToList();
        List<AssetEntry> candidates = resolution.Occurrences
            .SelectMany(occurrence => occurrence.Rows)
            .Where(row => row.BodyAvailable)
            .DistinctBy(row => (row.BodyArchivePath, row.Row.BodyOffset))
            .OrderBy(row => row.BodyArchivePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.BodyArchivePath, StringComparer.Ordinal)
            .ThenBy(row => row.Row.BodyOffset)
            .ToList();
        bool accepted =
            (resolution.Kind is BodyOccurrenceKind.Single or BodyOccurrenceKind.Equivalent)
            && !resolution.IsFallback
            && !resolution.HasRejectedCandidates;
        if (!accepted
            && (resolution.Kind is BodyOccurrenceKind.Single or BodyOccurrenceKind.Equivalent))
        {
            diagnostics.Add(
                $"texture 0x{slot.TextureHash:X16} has no fully verified body; "
                + "no occurrence was selected.");
        }

        ModelTextureKind kind = accepted
            ? ModelTextureKind.Resolved
            : resolution.Kind switch
            {
                BodyOccurrenceKind.Missing => ModelTextureKind.MissingBitmap,
                BodyOccurrenceKind.Ambiguous => ModelTextureKind.ConflictingBitmap,
                _ => ModelTextureKind.UnavailableBitmap,
            };
        AssetEntry? selected = accepted ? resolution.RepresentativeRow : null;
        IReadOnlyList<BodyKey> acceptedBodies = accepted
            ? AcceptedBodies(resolution)
            : Array.Empty<BodyKey>();
        ModelBitmapGroupKind groupKind = candidates.Count == 0
            ? resolution.Kind == BodyOccurrenceKind.Missing
                ? ModelBitmapGroupKind.Missing
                : ModelBitmapGroupKind.Unavailable
            : ModelBitmapGroupKind.Candidates;
        ModelBitmapCandidateGroup group = new(
            material.Archives.FirstOrDefault() ?? string.Empty,
            groupKind,
            candidates,
            diagnostics);
        return new ModelTextureEvidence(
            kind,
            slot.Index,
            slot.TextureHash,
            selected,
            [group],
            diagnostics)
        {
            AcceptedBodies = acceptedBodies,
        };
    }

    private static IReadOnlyList<BodyKey> AcceptedBodies(
        BodyOccurrenceResolution resolution)
    {
        List<BodyKey> bodies = new(resolution.AcceptedRows.Count);
        HashSet<BodyKey> seen = new(BodyKey.PhysicalComparer);
        foreach (AssetEntry row in resolution.AcceptedRows)
        {
            if (BodyKey.TryCreate(row, out BodyKey body, out _) && seen.Add(body))
            {
                bodies.Add(body);
            }
        }

        return PublishedList<BodyKey>.Copy(bodies);
    }

    private IReadOnlyList<ModelSlotTexture> ResolveSlots(
        MaterialEvidence material,
        ModelTextureEvidence slotZero,
        ModelDependencyRequest request,
        CancellationToken cancellationToken)
    {
        List<ModelSlotTexture> slots = new(material.Data.Slots.Count);
        foreach (MaterialSlot slot in material.Data.Slots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ModelTextureEvidence evidence = slot.Index == 0
                ? slotZero
                : ResolveTexture(material, slot, request, cancellationToken);
            slots.Add(new ModelSlotTexture(
                slot.Index,
                MaterialSlotRoles.Role(slot.Index).Binding,
                slot.TextureHash,
                evidence));
        }

        return slots;
    }

    private static ModelTextureEvidence MissingTexture(ModelTextureKind kind) =>
        new(
            kind,
            null,
            null,
            null,
            Array.Empty<ModelBitmapCandidateGroup>(),
            Array.Empty<string>());

    private static ModelDependencyResolution Result(
        ModelDependencyRequest request,
        ModelDependencyKind kind,
        bool ordered,
        IReadOnlyList<ModelDrawDependency> draws,
        IReadOnlyList<string> diagnostics) =>
        new(kind, ordered, draws, diagnostics) { Request = request };

    private static IReadOnlyList<T> SelectContextGroup<T>(
        IReadOnlyList<T> occurrences,
        IReadOnlyList<string> archives,
        Func<T, string> archiveOf)
    {
        foreach (string archive in archives)
        {
            List<T> selected = new();
            foreach (T occurrence in occurrences)
            {
                if (SameArchive(archiveOf(occurrence), archive))
                {
                    selected.Add(occurrence);
                }
            }

            if (selected.Count > 0)
            {
                return selected;
            }
        }

        return occurrences;
    }

    private static IReadOnlyList<string> PreferredArchives(
        ModelDependencyRequest request,
        IReadOnlyList<string> materialArchives)
    {
        List<string> archives = new(materialArchives.Count + 2);
        foreach (string archive in materialArchives)
        {
            AddArchive(archives, archive);
        }

        if (request.SkinPart is { } skin)
        {
            AddArchive(archives, skin.ArchivePath);
        }

        AddArchive(archives, request.Mesh.ArchivePath);
        return archives;
    }

    private static List<MaterialEntry> DistinctMaterialBodies(
        IReadOnlyList<MaterialEntry> entries)
    {
        Dictionary<BodyKey, MaterialEntry> byBody = new(BodyKey.PhysicalComparer);
        List<MaterialEntry> unkeyed = new();
        foreach (MaterialEntry entry in entries)
        {
            if (!BodyKey.TryCreate(entry.ArchivePath, entry.Offset, out BodyKey key, out _))
            {
                unkeyed.Add(entry);
                continue;
            }

            byBody.TryAdd(key, entry);
        }

        return byBody.Values
            .Concat(unkeyed)
            .OrderBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.ArchivePath, StringComparer.Ordinal)
            .ThenBy(entry => entry.Offset)
            .ToList();
    }

    private static IReadOnlyList<string> MaterialArchives(
        IReadOnlyList<MaterialEntry> entries)
    {
        List<string> archives = new(entries.Count);
        foreach (MaterialEntry entry in entries)
        {
            AddArchive(archives, entry.ArchivePath);
        }

        return archives;
    }

    private static string? Validate(ModelDependencyRequest request)
    {
        if (request.Mesh.NameHash == 0)
        {
            return "the mesh occurrence has no name hash.";
        }

        if (request.Mesh.BodyOffset != request.Mesh.RowBodyOffset)
        {
            return $"mesh 0x{request.Mesh.NameHash:X16} body offset "
                + $"{request.Mesh.BodyOffset} does not match row offset "
                + $"{request.Mesh.RowBodyOffset}.";
        }

        if (!IsReadableRow(request.Mesh.BodyArchivePath, request.Mesh.Revision))
        {
            return $"mesh 0x{request.Mesh.NameHash:X16} changed since cataloging.";
        }

        if (request.SkinPart is not { } skin)
        {
            return null;
        }

        if (!IsReadableRow(skin.BodyArchivePath, skin.Revision))
        {
            return $"skin 0x{skin.NameHash:X16} changed since cataloging.";
        }

        if (skin.PartIndex < 0)
        {
            return $"skin 0x{skin.NameHash:X16} part {skin.PartIndex} is invalid.";
        }

        if (skin.MeshHash != request.Mesh.NameHash)
        {
            return $"skin 0x{skin.NameHash:X16} part {skin.PartIndex} names mesh "
                + $"0x{skin.MeshHash:X16}, not 0x{request.Mesh.NameHash:X16}.";
        }

        if (!SameArchive(skin.MeshOccurrenceArchivePath, request.Mesh.ArchivePath))
        {
            return $"skin 0x{skin.NameHash:X16} part {skin.PartIndex} was resolved from "
                + $"mesh occurrence '{skin.MeshOccurrenceArchivePath}', not "
                + $"'{request.Mesh.ArchivePath}'.";
        }

        if (!SameArchive(skin.MeshBodyArchivePath, request.Mesh.BodyArchivePath))
        {
            return $"skin 0x{skin.NameHash:X16} part {skin.PartIndex} was resolved from "
                + $"mesh body '{skin.MeshBodyArchivePath}', not "
                + $"'{request.Mesh.BodyArchivePath}'.";
        }

        if (skin.MeshBodyOffset != request.Mesh.BodyOffset)
        {
            return $"skin 0x{skin.NameHash:X16} part {skin.PartIndex} was resolved at mesh "
                + $"offset {skin.MeshBodyOffset}, not {request.Mesh.BodyOffset}.";
        }

        return null;
    }

    // First reads may proceed from an unverified source, but only a captured
    // revision that still matches authorizes reuse of decoded evidence.
    private static bool IsReadableRow(string bodyArchivePath, SourceRevision? revision) =>
        revision is not { } captured
        || captured.Matches(bodyArchivePath);

    private static bool IsVerifiedCurrentRow(
        string bodyArchivePath,
        SourceRevision? revision) =>
        revision is { IsUsable: true } captured && captured.Matches(bodyArchivePath);

    private static bool StoredBytesEqual(
        MaterialEntry left, MaterialEntry right, CancellationToken cancellationToken)
    {
        MaterialDecoder.RequireCurrent(left);
        MaterialDecoder.RequireCurrent(right);
        bool equal = BodyContent.BytesEqual(
            left.ArchivePath,
            left.Offset,
            left.TotalSize,
            right.ArchivePath,
            right.Offset,
            right.TotalSize,
            cancellationToken);
        MaterialDecoder.RequireCurrent(left);
        MaterialDecoder.RequireCurrent(right);
        return equal;
    }

    private static MaterialData ReadMaterial(MaterialEntry entry)
    {
        using FileStream stream = new(
            Path.GetFullPath(entry.ArchivePath),
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        return MaterialDecoder.Read(stream, entry);
    }

    private static bool Equivalent(MaterialData left, MaterialData right) =>
        left.Head.NameHash == right.Head.NameHash
        && left.Head.LinkHash == right.Head.LinkHash
        && left.Head.ClassHash == right.Head.ClassHash
        && left.Signature == right.Signature
        && left.CodeBytes.SequenceEqual(right.CodeBytes)
        && left.Mask == right.Mask
        && left.Refs == right.Refs
        && left.Slots.SequenceEqual(right.Slots);

    private static bool SameArchive(string left, string right) =>
        BodyPaths.SamePath(left, right);

    private static void AddArchive(List<string> archives, string path)
    {
        foreach (string existing in archives)
        {
            if (SameArchive(existing, path))
            {
                return;
            }
        }

        archives.Add(path);
    }

    private static string Describe(MaterialEntry entry) =>
        $"{Path.GetFileName(entry.ArchivePath)}@0x{entry.Offset:X}";

    private static bool IsDataError(Exception ex) =>
        ex is InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException;

    private sealed record MaterialEvidence(
        MaterialEntry Entry,
        MaterialData Data,
        IReadOnlyList<string> Archives);

    private sealed record MaterialOutcome(
        ModelMaterialKind Kind,
        MaterialEvidence? Material,
        IReadOnlyList<MaterialEntry> Candidates,
        IReadOnlyList<string> Diagnostics);
}
