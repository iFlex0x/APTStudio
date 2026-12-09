// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Links;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Export;

public sealed record ModelAssetExportResult(
    GlbExportResult? File, bool IsComplete, IReadOnlyList<string> Diagnostics)
{
    public int TextureFiles { get; init; }
}

public sealed record ModelExportPolicy(
    bool IncludeAuxiliary = false,
    bool ExportTextures = false);

/// <summary>Assembles a GLB from catalog bodies without using preview state.</summary>
public sealed class ModelAssetExporter(
    MeshBodyResolver meshBodies,
    ModelDependencyResolver? dependencies = null,
    Func<CancellationToken, SkinLinkIndex?>? skinLinks = null,
    Func<CancellationToken, SkeletonCatalog?>? skeletons = null)
{
    private static readonly IReadOnlySet<int> NoDraws = new HashSet<int>();
    private static readonly IReadOnlySet<BodyKey> NoBodies = new HashSet<BodyKey>();

    public ModelAssetExportResult Write(
        IReadOnlyList<AssetEntry> matches,
        ModelExportMode mode,
        OutputDestination destination,
        IProgress<ModelExportProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<IDisposable?>? beforeMove = null,
        ModelExportPolicy? policy = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (matches.Count == 0 || matches[0].ClassHash is not (AssetClass.Mesh or AssetClass.Skin))
        {
            throw new ArgumentException("An export requires mesh or skin occurrences.", nameof(matches));
        }

        AssetEntry first = matches[0];
        if (matches.Any(row => row.NameHash != first.NameHash || row.ClassHash != first.ClassHash))
        {
            throw new ArgumentException("Export occurrences must have the same name and class.", nameof(matches));
        }

        ExportRequest request = new(
            mode, destination, progress, cancellationToken, beforeMove, policy ?? new())
        {
            Resolver = dependencies,
        };
        foreach (AssetEntry row in matches.Where(row => !row.BodyAvailable))
        {
            request.Partial($"{row.ArchivePath} 0x{row.NameHash:X16}: {row.BodyError ?? "body unavailable"}");
        }

        progress?.Report(new ModelExportProgress("resolving", 0, 0));
        GlbExportResult? file = first.ClassHash == AssetClass.Mesh
            ? ExportMesh(matches, first.NameHash, request)
            : ExportSkin(matches, first.NameHash, request);
        int textureFiles = 0;
        if (file is not null && request.Policy.ExportTextures)
        {
            textureFiles = request.WriteAuxiliaryTextures(destination);
        }

        return new ModelAssetExportResult(
            file, file is { IsComplete: true } && request.IsComplete,
            request.Diagnostics.Concat(file?.Diagnostics ?? []).Distinct(StringComparer.Ordinal).ToArray())
        {
            TextureFiles = textureFiles,
        };
    }

    private GlbExportResult? ExportMesh(
        IReadOnlyList<AssetEntry> matches,
        ulong nameHash,
        ExportRequest request)
    {
        MeshBodyResolver selectedBodies = new(matches);
        Dictionary<ulong, MeshOccurrenceReadResult> meshCache = new();
        MeshOccurrenceReadResult Projection(ulong hash)
        {
            if (meshCache.TryGetValue(hash, out MeshOccurrenceReadResult? known))
            {
                return known;
            }

            MeshOccurrenceReadResult read = MeshOccurrenceReader.ReadProjection(
                hash == nameHash ? selectedBodies : meshBodies,
                hash, request.Token);
            request.Report(read);
            meshCache.Add(hash, read);
            return read;
        }

        MeshOccurrenceReadResult mesh = Projection(nameHash);
        if (!mesh.IsResolved || mesh.Entry is null || mesh.Surface is null)
        {
            request.Partial($"mesh 0x{nameHash:X16}: no exportable surface.");
            return null;
        }

        ModelDependencyResolution? materialOrder = null;
        if (request.WantsMaterials && dependencies is not null)
        {
            materialOrder = dependencies.Resolve(new ModelDependencyRequest(
                new ModelMeshOccurrence(
                    nameHash,
                    mesh.Entry.ArchivePath,
                    mesh.Entry.BodyArchivePath,
                    mesh.Entry.Row.BodyOffset,
                    mesh.Entry.Row.BodyOffset,
                    mesh.Entry.Revision),
                mesh.Surface), request.Token, includeAllSlots: true);
        }

        StandaloneSkinCandidate? candidate = null;
        List<GlbMaterial>? contextualMaterials = null;
        if (request.WantsRig || materialOrder is { Ordered: false })
        {
            // Skin links identify a mesh hash. They cannot bind an explicitly
            // selected body when other usable bodies for that hash disagree.
            BodyOccurrenceResolution linkedMesh = meshBodies.Resolve(nameHash, request.Token);
            if (!linkedMesh.IsResolved || linkedMesh.IsFallback || linkedMesh.HasRejectedCandidates
                || !BodyKey.TryCreate(mesh.Entry, out BodyKey selectedBody, out _)
                || !linkedMesh.AcceptedRows.Any(row =>
                    BodyKey.TryCreate(row, out BodyKey body, out _)
                    && BodyKey.PhysicalComparer.Equals(body, selectedBody)))
            {
                request.Partial($"mesh 0x{nameHash:X16}: skin links cannot identify the selected mesh body.");
                return request.WantsRig ? null : request.Write(
                    [new GlbPart($"mesh_0x{nameHash:X16}", mesh.Surface, [])], null);
            }

            candidate = FindStandaloneSkinCandidate(
                nameHash,
                Projection,
                materialOrder is { Ordered: false },
                request,
                out bool ambiguous,
                out StandaloneSkinCandidate[] orderedCandidates);
            if (ambiguous)
            {
                return null;
            }

            foreach (StandaloneSkinCandidate match in orderedCandidates)
            {
                IReadOnlyList<AssetEntry> aliases = match.Link.Occurrences.Count == 0
                    ? [match.Link.Row] : match.Link.Occurrences;
                foreach (AssetEntry alias in aliases)
                {
                    List<GlbMaterial> resolved = BuildMaterials(
                        ResolvePart(alias, match.Part, mesh, match.Packets, request.Token),
                        request,
                        NoDraws,
                        NoDraws,
                        controlMask: false);
                    // Aliases share a skin body, but their archives can bind different materials.
                    if (contextualMaterials is not null && (contextualMaterials.Count != resolved.Count
                        || contextualMaterials.Zip(resolved).Any(pair => !GlbExporter.MaterialContentEquals(pair.First, pair.Second))))
                    {
                        request.Partial($"mesh 0x{nameHash:X16} has incompatible materials across linked skin archives.");
                        return null;
                    }

                    contextualMaterials ??= resolved;
                }
            }
        }

        SkinWeightBuffer? weights = null;
        GlbSkeleton? glbSkeleton = null;
        if (request.WantsRig)
        {
            if (candidate is null)
            {
                request.Partial(
                    $"mesh 0x{nameHash:X16} has no unique authoritative skin binding; "
                    + "rigged export was refused rather than fabricating a skeleton.");
                return null;
            }

            if (candidate.Binding is not { HasSkeleton: true } binding)
            {
                request.Partial(
                    $"skin 0x{candidate.Link.NameHash:X16} has no skeleton binding; "
                    + "rigged export was refused.");
                return null;
            }

            request.Add(
                $"mesh 0x{nameHash:X16}: rigged from authoritative skin "
                + $"0x{candidate.Link.NameHash:X16} part {candidate.Part.Index}, "
                + $"skeleton 0x{binding.SkeletonRoot:X16}.");

            SkeletonData? skeleton = ResolveSkeleton(binding.SkeletonRoot, request);
            if (skeleton is null)
            {
                request.Partial(
                    $"skeleton 0x{binding.SkeletonRoot:X16} is not authoritatively available; "
                    + "rigged export was refused.");
                return null;
            }

            SkinDeformer deformer;
            try
            {
                deformer = SkinDeformer.Create(
                    candidate.Skin,
                    skeleton,
                    hash => hash == nameHash ? Projection(hash).Geometry : null);
            }
            catch (InvalidDataException ex)
            {
                request.Partial(ex.Message);
                return null;
            }

            List<(int Index, SkinnedPart Part)> matching = deformer.Parts
                .Select((part, index) => (Index: index, Part: part))
                .Where(item => item.Part.Part.MeshHash == nameHash)
                .ToList();
            if (matching.Count != 1)
            {
                request.Partial(
                    $"mesh 0x{nameHash:X16} has {matching.Count} authoritative skin parts; "
                    + "rigged export requires exactly one.");
                return null;
            }

            weights = deformer.Weights(matching[0].Index);
            glbSkeleton = new GlbSkeleton(
                $"skin_0x{candidate.Link.NameHash:X16}",
                skeleton.Bones,
                deformer.BindInverses.ToArray(),
                deformer.SlotToBone.ToArray());
        }

        List<GlbMaterial> materials = request.WantsMaterials
            ? contextualMaterials ?? BuildMaterials(materialOrder, request, NoDraws, NoDraws, controlMask: false)
            : [];
        GlbPart part = new(
            $"mesh_0x{nameHash:X16}",
            mesh.Surface,
            materials,
            weights,
            mesh.Surface.Colors);
        return request.Write([part], glbSkeleton);
    }

    private GlbExportResult? ExportSkin(
        IReadOnlyList<AssetEntry> matches,
        ulong nameHash,
        ExportRequest request)
    {
        BodyOccurrenceResolution skinResolution = new SkinBodyResolver(matches)
            .Resolve(nameHash, request.Token);
        foreach (string diagnostic in skinResolution.Diagnostics)
        {
            request.Add(diagnostic);
        }
        if (skinResolution.HasRejectedCandidates || skinResolution.IsFallback)
        {
            request.IsComplete = false;
        }
        if (skinResolution.Kind == BodyOccurrenceKind.Ambiguous
            || !skinResolution.IsResolved
            || skinResolution.RepresentativeRow is not { } skinRow)
        {
            return null;
        }

        Dictionary<ulong, MeshOccurrenceReadResult> meshCache = new();
        MeshOccurrenceReadResult Projection(ulong meshHash)
        {
            request.Token.ThrowIfCancellationRequested();
            if (meshCache.TryGetValue(meshHash, out MeshOccurrenceReadResult? known))
            {
                return known;
            }

            MeshOccurrenceReadResult read = MeshOccurrenceReader.ReadProjection(
                meshBodies, meshHash, request.Token);
            request.Report(read);
            meshCache.Add(meshHash, read);
            return read;
        }

        MeshGeometry? Geometry(ulong meshHash)
        {
            MeshOccurrenceReadResult mesh = Projection(meshHash);
            if (mesh.IsResolved && (mesh.Resolution.IsFallback || mesh.Resolution.HasRejectedCandidates))
            {
                throw new InvalidDataException(
                    $"mesh 0x{meshHash:X16} has rejected body candidates; rigged export was refused.");
            }

            return mesh.Geometry;
        }
        SkinPreviewBody preview = ReadSkin(skinRow, Projection, request.Token);
        SkinData skin = preview.Skin;
        SkinDeformer? deformer = null;
        GlbSkeleton? glbSkeleton = null;
        if (request.WantsRig)
        {
            SkeletonData? skeleton = preview.Binding is { HasSkeleton: true } binding
                ? ResolveSkeleton(binding.SkeletonRoot, request)
                : null;
            if (skeleton is null)
            {
                request.Add(preview.BindingError ?? "skin has no available skeleton binding.");
                request.Partial(
                    $"skin 0x{nameHash:X16} has no authoritative skeleton; "
                    + "rigged export was refused. Use geometry or textured for a static export.");
                return null;
            }

            try
            {
                deformer = SkinDeformer.Create(skin, skeleton, Geometry);
            }
            catch (InvalidDataException ex)
            {
                request.Partial(ex.Message);
                return null;
            }

            glbSkeleton = new GlbSkeleton(
                $"skin_0x{nameHash:X16}",
                skeleton.Bones,
                deformer.BindInverses.ToArray(),
                deformer.SlotToBone.ToArray());
        }

        Dictionary<int, int>? skinned = deformer?.Parts
            .Select((part, index) => (part.Part.Index, index))
            .ToDictionary(pair => pair.Index, pair => pair.index);
        SkinPart[] expected = skin.Parts.Where(part => part.VertexCount > 0).ToArray();
        HashSet<BodyKey> faceAlphaBodies = new(BodyKey.PhysicalComparer);
        Dictionary<int, ModelDependencyResolution?> controlMaskResolutions = new();
        if (request.WantsMaterials && request.Resolver is not null)
        {
            // A measured eyebrow/eyelash texture can also cover sibling lash
            // cards that have no control-mask attribute of their own.
            foreach (SkinPart part in expected)
            {
                MeshOccurrenceReadResult mesh = Projection(part.MeshHash);
                if (!mesh.IsResolved || mesh.Surface is not { HasAuxiliaryControlPattern: true })
                {
                    continue;
                }

                ModelDependencyResolution? resolved = ResolvePart(
                    skinRow, part, mesh, skin.ReadMaterialSignatures(part), request.Token);
                controlMaskResolutions[part.Index] = resolved;
                if (resolved is not { Ordered: true })
                {
                    continue;
                }

                foreach (ModelDrawDependency draw in resolved.Draws)
                {
                    if (draw.IsResolved
                        && string.Equals(draw.MaterialCode, "CODE_DIFFUSE", StringComparison.Ordinal)
                        && FindSlot(draw, 0) is { } slotZero)
                    {
                        faceAlphaBodies.UnionWith(slotZero.Texture.AcceptedBodies);
                    }
                }
            }
        }

        List<GlbPart> parts = new();
        for (int index = 0; index < expected.Length; index++)
        {
            request.Progress?.Report(new ModelExportProgress("preparing", index, expected.Length));
            SkinPart part = expected[index];
            MeshOccurrenceReadResult mesh = Projection(part.MeshHash);
            int weightIndex = -1;
            if (!mesh.IsResolved || mesh.Entry is null || mesh.Surface is null
                || (skinned is not null && !skinned.TryGetValue(part.Index, out weightIndex)))
            {
                request.Partial($"part {part.Index}, mesh 0x{part.MeshHash:X16}: no exportable surface or binding.");
                continue;
            }

            // Effect-code omission is independent of the control-mask surface,
            // so static modes also resolve when exclusion is enabled.
            ModelDependencyResolution? resolved = null;
            if (request.Resolver is not null
                && (request.WantsMaterials || !request.Policy.IncludeAuxiliary))
            {
                if (!controlMaskResolutions.TryGetValue(part.Index, out resolved))
                {
                    resolved = ResolvePart(
                        skinRow, part, mesh, skin.ReadMaterialSignatures(part), request.Token);
                }
            }

            HashSet<int> auxiliary = AuxiliaryDraws(resolved, mesh.Surface, request);
            HashSet<int> effects = EffectOverlayDraws(resolved);
            HashSet<int> omitted = request.Policy.IncludeAuxiliary
                ? []
                : [.. auxiliary, .. effects];
            if (resolved is { Ordered: true })
            {
                foreach (int draw in omitted.Order())
                {
                    request.Add(
                        $"part {part.Index:00} mesh 0x{part.MeshHash:X16} draw {draw:00}: "
                        + "auxiliary effect overlay omitted from the visible-model export; "
                        + "use --include-auxiliary for complete source geometry.");
                }

                if (omitted.Count >= resolved.Draws.Count)
                {
                    continue;
                }
            }

            bool eyePart = resolved is { Ordered: true }
                && resolved.Draws.Any(draw =>
                    string.Equals(draw.MaterialCode, "CODE_EYE", StringComparison.Ordinal));
            List<GlbMaterial> materials = request.WantsMaterials
                ? BuildMaterials(
                    resolved, request, omitted, auxiliary,
                    controlMask: mesh.Surface.HasAuxiliaryControlPattern,
                    faceAlphaBodies: faceAlphaBodies,
                    eyePart: eyePart)
                : [];
            parts.Add(new GlbPart(
                $"part_{part.Index:00}_0x{part.MeshHash:X16}",
                mesh.Surface,
                materials,
                deformer?.Weights(weightIndex),
                mesh.Surface.Colors,
                omitted));
        }

        if (parts.Count == 0)
        {
            request.Partial("no exportable skin parts were found.");
            return null;
        }

        return request.Write(parts, glbSkeleton);
    }

    // The neutral-texture and control-mask test is shared by every export mode.
    internal static HashSet<int> EffectOverlayDraws(ModelDependencyResolution? resolution)
    {
        HashSet<int> result = [];
        if (resolution is not { Ordered: true })
        {
            return result;
        }

        foreach (ModelDrawDependency draw in resolution.Draws)
        {
            if (MaterialPreviewSemantics.IsAuxiliaryEffect(draw.MaterialCode))
            {
                result.Add(draw.DrawIndex);
            }
        }

        return result;
    }

    private static HashSet<int> AuxiliaryDraws(
        ModelDependencyResolution? resolution,
        MeshSurface surface,
        ExportRequest request)
    {
        HashSet<int> result = [];
        if (resolution is not { Ordered: true } || !surface.HasAuxiliaryControlPattern)
        {
            return result;
        }

        foreach (ModelDrawDependency draw in resolution.Draws)
        {
            ModelSlotTexture? slotZero = FindSlot(draw, 0);
            TextureEntry? texture = SelectedTexture(slotZero?.Texture);
            if (texture is null || !TextureDecoder.IsNeutralBitmapCandidate(texture.Head))
            {
                continue;
            }

            try
            {
                if (TextureExport.ReadPixels(texture, request.Token).IsOpaqueWhite())
                {
                    result.Add(draw.DrawIndex);
                }
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                request.Add(
                    $"material 0x{draw.MaterialName:X16}: "
                    + $"neutral-white classification failed: {ex.Message}");
            }
        }

        return result;
    }

    private sealed record StandaloneSkinCandidate(
        SkinData Skin,
        SkinLinkEntry Link,
        SkinPart Part,
        SkinBinding? Binding,
        IReadOnlyList<ulong> Packets,
        SkinWeightBuffer? Weights);

    private StandaloneSkinCandidate? FindStandaloneSkinCandidate(
        ulong meshHash,
        Func<ulong, MeshOccurrenceReadResult> projection,
        bool requireMaterialOrder,
        ExportRequest request,
        out bool ambiguous,
        out StandaloneSkinCandidate[] orderedCandidates)
    {
        ambiguous = false;
        orderedCandidates = [];
        SkinLinkIndex? links = skinLinks?.Invoke(request.Token);
        if (links is null)
        {
            request.Partial("skin link index is unavailable.");
            return null;
        }

        bool incomplete = false;
        foreach (CatalogFailure failure in links.Failures.Where(item => item.Kind != CatalogFailureKind.Skipped))
        {
            incomplete = true;
            request.Partial($"{failure.Path}: {failure.Message}");
        }

        if (request.WantsRig && incomplete)
        {
            request.Partial("Skin link discovery is incomplete; rigged export was refused.");
            return null;
        }

        if (!links.ByMesh.TryGetValue(meshHash, out IReadOnlyList<SkinLinkEntry>? rows)
            || rows.Count == 0)
        {
            return null;
        }

        int? meshVertexCount = projection(meshHash).Geometry?.Positions.Length;

        List<StandaloneSkinCandidate> candidates = new();
        bool rejected = false;
        foreach (SkinLinkEntry link in rows)
        {
            AssetEntry skinRow = link.Row;
            SkinPreviewBody preview;
            try
            {
                preview = ReadSkin(skinRow, projection, request.Token);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException or NotSupportedException)
            {
                request.Partial(
                    $"skin 0x{skinRow.NameHash:X16}: candidate binding is unreadable: {ex.Message}");
                rejected = true;
                continue;
            }

            foreach (SkinPart part in preview.Skin.Parts)
            {
                if (part.MeshHash != meshHash || part.VertexCount == 0)
                {
                    continue;
                }

                if (meshVertexCount is not { } expected
                    || part.VertexCount != expected)
                {
                    request.Partial(
                        $"skin 0x{skinRow.NameHash:X16} part {part.Index}: "
                        + $"{part.VertexCount} vertices do not match mesh 0x{meshHash:X16} "
                        + $"({meshVertexCount?.ToString() ?? "unreadable"}).");
                    continue;
                }

                candidates.Add(new StandaloneSkinCandidate(
                    preview.Skin,
                    link,
                    part,
                    preview.Binding,
                    requireMaterialOrder ? preview.Skin.ReadMaterialSignatures(part) : [],
                    request.WantsRig ? preview.Skin.ReadWeights(part) : null));
            }
        }

        if (request.WantsRig && rejected)
        {
            request.Partial("A linked skin could not be checked for conflicting rig evidence.");
            return null;
        }

        StandaloneSkinCandidate? first = candidates.FirstOrDefault();
        if (request.WantsRig && first is not null && candidates.Skip(1).Any(candidate =>
            candidate.Binding?.SkeletonRoot != first.Binding?.SkeletonRoot
            || !candidate.Skin.Bones.AsSpan().SequenceEqual(first.Skin.Bones.AsSpan())
            || !SameWeights(candidate.Weights!, first.Weights!)))
        {
            ambiguous = true;
            request.Partial($"mesh 0x{meshHash:X16} has conflicting skin-part rig bindings.");
            return null;
        }

        if (requireMaterialOrder)
        {
            orderedCandidates = candidates.Where(candidate => candidate.Packets.Count > 0).ToArray();
            if (orderedCandidates.Length == 0)
            {
                request.Partial($"mesh 0x{meshHash:X16} has no skin-part packet order.");
            }
            else
            {
                IReadOnlyList<ulong> packets = orderedCandidates[0].Packets;
                if (orderedCandidates.Skip(1).Any(candidate => !candidate.Packets.SequenceEqual(packets)))
                {
                    ambiguous = true;
                    request.Partial($"mesh 0x{meshHash:X16} has ambiguous skin-part packet order.");
                    return null;
                }
            }
        }

        return first;
    }

    private static bool SameWeights(SkinWeightBuffer left, SkinWeightBuffer right) =>
        left.VertexCount == right.VertexCount
        && left.Stride == right.Stride
        && left.Indices.AsSpan().SequenceEqual(right.Indices)
        && left.Weights.AsSpan().SequenceEqual(right.Weights);

    private static SkinPreviewBody ReadSkin(
        AssetEntry row,
        Func<ulong, MeshOccurrenceReadResult> projection,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireCurrent();
        using FileStream stream = new(row.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        SkinPreviewBody preview = SkinDecoder.ReadPreview(
            stream, row.BodyArchivePath, row.Row,
            hash => projection(hash).Geometry?.Positions.Length, token,
            hash => projection(hash).Surface?.SkinShape);
        RequireCurrent();
        return preview;

        void RequireCurrent()
        {
            if (row.Revision is { } revision && !revision.Matches(row.BodyArchivePath))
            {
                throw new InvalidDataException($"skin 0x{row.NameHash:X16}: source changed since cataloging.");
            }
        }
    }

    private SkeletonData? ResolveSkeleton(ulong skeletonHash, ExportRequest request)
    {
        SkeletonCatalog? catalog = skeletons?.Invoke(request.Token);
        if (catalog is null)
        {
            request.Partial("skeleton catalog is unavailable.");
            return null;
        }

        foreach (CatalogFailure failure in catalog.Failures.Where(item => item.Kind != CatalogFailureKind.Skipped))
        {
            request.Partial($"{failure.Path}: {failure.Message}");
        }

        SkeletonBodyResolution resolved = new SkeletonBodyResolver(catalog.Entries)
            .Resolve(skeletonHash, request.Token);
        foreach (string diagnostic in resolved.Diagnostics)
        {
            request.Add(diagnostic);
        }
        if (resolved.Failures is { Count: > 0 })
        {
            request.Partial($"skeleton 0x{skeletonHash:X16} has rejected occurrences; rigged export was refused.");
            return null;
        }

        return resolved.IsResolved ? resolved.Skeleton : null;
    }

    private ModelDependencyResolution? ResolvePart(
        AssetEntry skinRow,
        SkinPart part,
        MeshOccurrenceReadResult mesh,
        IReadOnlyList<ulong> packets,
        CancellationToken token)
    {
        ModelDependencyRequest request = new(
            new ModelMeshOccurrence(
                part.MeshHash,
                mesh.Entry!.ArchivePath,
                mesh.Entry.BodyArchivePath,
                mesh.Entry.Row.BodyOffset,
                mesh.Entry.Row.BodyOffset,
                mesh.Entry.Revision),
            mesh.Surface!,
            new ModelSkinPartOccurrence(
                skinRow.NameHash,
                skinRow.ArchivePath,
                skinRow.BodyArchivePath,
                skinRow.Row.BodyOffset,
                part.Index,
                part.MeshHash,
                mesh.Entry.ArchivePath,
                mesh.Entry.BodyArchivePath,
                mesh.Entry.Row.BodyOffset,
                packets,
                skinRow.Revision));
        return dependencies?.Resolve(request, token, includeAllSlots: true);
    }

    private static List<GlbMaterial> BuildMaterials(
        ModelDependencyResolution? dependencies,
        ExportRequest request,
        IReadOnlySet<int> omitted,
        IReadOnlySet<int> auxiliary,
        bool controlMask,
        IReadOnlySet<BodyKey>? faceAlphaBodies = null,
        bool eyePart = false)
    {
        if (dependencies is not { Ordered: true } || dependencies.Draws.Count == 0)
        {
            request.Partial(
                "material/draw order is unresolved; the surface will use the neutral material.");
            foreach (string diagnostic in dependencies?.Diagnostics ?? [])
            {
                request.Add(diagnostic);
            }

            return [];
        }

        List<GlbMaterial> materials = new(dependencies.Draws.Count);
        foreach (ModelDrawDependency draw in dependencies.Draws)
        {
            request.Token.ThrowIfCancellationRequested();
            materials.Add(omitted.Contains(draw.DrawIndex)
                ? new GlbMaterial(
                    $"auxiliary_0x{draw.MaterialName:X16}",
                    Omit: true,
                    IsResolved: draw.MaterialKind == ModelMaterialKind.Resolved)
                : BuildMaterial(
                    draw, request,
                    isAuxiliary: auxiliary.Contains(draw.DrawIndex),
                    controlMask,
                    faceAlphaBodies ?? NoBodies,
                    eyePart));
        }

        request.IsComplete &= dependencies.Kind == ModelDependencyKind.Resolved;
        foreach (string diagnostic in dependencies.Diagnostics)
        {
            request.Add(diagnostic);
        }

        return materials;
    }

    private static GlbMaterial BuildMaterial(
        ModelDrawDependency draw,
        ExportRequest request,
        bool isAuxiliary,
        bool controlMask,
        IReadOnlySet<BodyKey> faceAlphaBodies,
        bool eyePart)
    {
        bool resolved = draw.MaterialKind == ModelMaterialKind.Resolved;
        ModelSlotTexture? slotZero = FindSlot(draw, 0);
        TextureEntry? baseTexture = SelectedTexture(slotZero?.Texture);
        DecodedTexturePixels? basePixels = null;
        if (baseTexture is not null)
        {
            string? limitation = TextureDecoder.BaseColorLimitation(baseTexture.Head);
            if (limitation is not null)
            {
                request.Partial(
                    $"material 0x{draw.MaterialName:X16}: {limitation}; neutral base color used.");
            }
            else
            {
                basePixels = Decode(
                    baseTexture, draw, 0, slotZero?.Hash ?? 0, request);
            }
        }
        else if (slotZero is { Texture.Kind: not ModelTextureKind.Resolved })
        {
            request.Partial(
                $"material 0x{draw.MaterialName:X16}: base-color texture is unavailable.");
        }

        if (baseTexture is not null && basePixels is null && !draw.IsTransparentPreview)
        {
            resolved = false;
        }

        // Measured eyebrow and eyelash materials use CODE_DIFFUSE and a
        // non-opaque base texture. The control-mask surface supplies the seed
        // texture; sibling lash cards may use that same texture body without
        // carrying the mask themselves. Unrelated diffuse materials stay opaque.
        bool faceAlpha = string.Equals(
                draw.MaterialCode, "CODE_DIFFUSE", StringComparison.Ordinal)
            && basePixels is { } baseAlphaPixels
            && !baseAlphaPixels.IsOpaque()
            && (controlMask
                || (slotZero?.Texture is { } evidence
                    && evidence.AcceptedBodies.Any(faceAlphaBodies.Contains)));

        // The measured eye-cover draw is CODE_CORNEA. One measured character
        // stores the same neutral-white cover as CODE_DIFFUSE on a part that
        // also contains the CODE_EYE draw.
        bool corneaOverlay = draw.IsTransparentPreview && !isAuxiliary;
        bool measuredEyeCover = !corneaOverlay
            && !isAuxiliary
            && eyePart
            && string.Equals(draw.MaterialCode, "CODE_DIFFUSE", StringComparison.Ordinal)
            && basePixels is { } coverPixels
            && coverPixels.IsOpaqueWhite();
        bool transparentOverlay = corneaOverlay || measuredEyeCover;
        bool invisibleEyeCover = transparentOverlay && !request.Policy.IncludeAuxiliary;

        if (request.Policy.ExportTextures)
        {
            request.AddAuxiliaryTextures(draw);
        }

        bool transparent = transparentOverlay
            || MaterialTextureExport.UsesAlpha(draw.MaterialCode)
            || faceAlpha;
        DecodedTexturePixels? opacityPixels = null;
        ModelSlotTexture? opacitySlot = FindSlot(draw, 7) ?? FindSlot(draw, 41);
        if (opacitySlot is not null)
        {
            TextureEntry? opacityTexture = SelectedTexture(opacitySlot.Texture);
            if (opacityTexture is not null)
            {
                opacityPixels = Decode(
                    opacityTexture, draw, opacitySlot.Index, opacitySlot.Hash, request);
                transparent |= opacityPixels is not null;
            }
        }

        byte[]? basePng = null;
        if (basePixels is not null && !transparentOverlay)
        {
            try
            {
                basePng = opacityPixels is null
                    ? TextureExport.EncodePng(basePixels, request.Token)
                    : TextureExport.EncodePngWithAlpha(
                        basePixels, opacityPixels, request.Token);
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                request.Partial(
                    $"material 0x{draw.MaterialName:X16}: base-color PNG failed: {ex.Message}");
            }
        }

        byte[]? normalPng = null;
        ModelSlotTexture? directNormalSlot = FindSlot(draw, 3);
        DecodedTexturePixels? directNormal = null;
        if (directNormalSlot is not null)
        {
            TextureEntry? texture = SelectedTexture(directNormalSlot.Texture);
            if (texture is not null)
            {
                directNormal = Decode(
                    texture, draw, directNormalSlot.Index, directNormalSlot.Hash, request);
                if (directNormal is not null)
                {
                    normalPng = EncodePng(
                        () => MaterialTextureExport.DirectNormal(
                            directNormal, texture.Head.Format.Codec),
                        draw, request);
                }
            }
        }

        ModelSlotTexture? packedSlot = FindSlot(draw, 13);
        DecodedTexturePixels? packed = null;
        if (packedSlot is not null)
        {
            TextureEntry? texture = SelectedTexture(packedSlot.Texture);
            if (texture is not null)
            {
                packed = Decode(texture, draw, packedSlot.Index, packedSlot.Hash, request);
            }
        }

        if (normalPng is null && packed is not null)
        {
            normalPng = EncodePng(
                () => MaterialTextureExport.PackedNormal(packed), draw, request);
        }

        byte[]? ormPng = packed is null
            ? null
            : EncodePng(
                () => MaterialTextureExport.PackedMetallicRoughness(packed), draw, request);

        byte[]? occlusionPng = null;
        ModelSlotTexture? occlusionSlot = FindSlot(draw, 38);
        if (occlusionSlot is not null)
        {
            TextureEntry? texture = SelectedTexture(occlusionSlot.Texture);
            DecodedTexturePixels? pixels = texture is null
                ? null
                : Decode(texture, draw, occlusionSlot.Index, occlusionSlot.Hash, request);
            if (pixels is not null)
            {
                occlusionPng = EncodePng(
                    () => MaterialTextureExport.Rgba(pixels), draw, request);
            }
        }

        byte[]? emissivePng = null;
        ModelSlotTexture? emissiveSlot = FindSlot(draw, 15);
        if (emissiveSlot is not null)
        {
            TextureEntry? texture = SelectedTexture(emissiveSlot.Texture);
            DecodedTexturePixels? pixels = texture is null
                ? null
                : Decode(texture, draw, emissiveSlot.Index, emissiveSlot.Hash, request);
            if (pixels is not null)
            {
                emissivePng = EncodePng(
                    () => MaterialTextureExport.Rgba(pixels), draw, request);
            }
        }

        if (invisibleEyeCover)
        {
            // The ordinary render keeps the draw and its weights but publishes
            // no surface inputs. Complete export retains the associated maps.
            normalPng = null;
            ormPng = null;
            occlusionPng = null;
            emissivePng = null;
        }

        string suffix = slotZero?.Hash is { } hash ? $"tex_{hash:X16}" : "untextured";
        if (isAuxiliary)
        {
            suffix += "_auxiliary";
        }

        if (!resolved)
        {
            request.IsComplete = false;
            foreach (string diagnostic in draw.Diagnostics)
            {
                request.Add(diagnostic);
            }

            foreach (string diagnostic in draw.Texture.Diagnostics)
            {
                request.Add(diagnostic);
            }
        }

        bool nonMetal = MaterialTextureExport.IsNonMetal(draw.MaterialCode);
        float metallic = nonMetal ? 0f : (ormPng is null ? 0f : 1f);
        string prefix = resolved ? "mat" : "unresolved";
        string name = $"{prefix}_0x{draw.MaterialName:X16}_{suffix}";
        if (transparentOverlay)
        {
            name += invisibleEyeCover ? "_invisible" : "_transparent";
            request.Add(invisibleEyeCover
                ? $"material 0x{draw.MaterialName:X16}: eye cover is invisible in the "
                    + "ordinary export; use --include-auxiliary for the complete source draw."
                : $"material 0x{draw.MaterialName:X16}: transparent overlay exported with "
                    + "a faint base alpha; its game shader is not reproduced.");
        }

        return new GlbMaterial(
            name,
            BaseColorPng: basePng,
            BaseColorFactor: transparentOverlay
                ? new Vector4(1f, 1f, 1f, invisibleEyeCover ? 0f : TransparentOverlayAlpha)
                : null,
            Transparent: transparent,
            IsResolved: resolved,
            NormalPng: normalPng,
            MetallicRoughnessPng: ormPng,
            OcclusionPng: occlusionPng,
            EmissivePng: emissivePng,
            MetallicFactor: metallic,
            RoughnessFactor: 1f,
            NormalScale: 1f,
            OcclusionStrength: 1f,
            EmissiveFactor: emissivePng is null ? null : new Vector3(1f, 1f, 1f),
            AlphaMode: transparent ? "BLEND" : null);
    }

    private const float TransparentOverlayAlpha = 0.1f;

    private static byte[]? EncodePng(
        Func<byte[]> encode,
        ModelDrawDependency draw,
        ExportRequest request)
    {
        try
        {
            return encode();
        }
        catch (Exception ex) when (IsDataError(ex))
        {
            request.Partial(
                $"material 0x{draw.MaterialName:X16}: derived texture failed: {ex.Message}");
            return null;
        }
    }

    private static ModelSlotTexture? FindSlot(ModelDrawDependency draw, int index)
    {
        ModelSlotTexture? slot = draw.Slots.FirstOrDefault(item => item.Index == index);
        if (slot is null && index == 0 && draw.Texture.Hash is { } hash)
        {
            return new ModelSlotTexture(0, "sDiffuse", hash, draw.Texture);
        }

        return slot;
    }

    private static TextureEntry? SelectedTexture(ModelTextureEvidence? evidence) =>
        evidence is { Kind: ModelTextureKind.Resolved, Selected: { } selected }
            ? selected.Texture
            : null;

    private static DecodedTexturePixels? Decode(
        TextureEntry texture,
        ModelDrawDependency draw,
        int slot,
        ulong hash,
        ExportRequest request)
    {
        try
        {
            return TextureExport.ReadPixels(texture, request.Token);
        }
        catch (Exception ex) when (IsDataError(ex))
        {
            request.Partial(
                $"material 0x{draw.MaterialName:X16} slot {slot} 0x{hash:X16}: "
                + $"texture decode failed: {ex.Message}");
            return null;
        }
    }

    private static bool IsDataError(Exception ex) =>
        ex is InvalidDataException or IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException;

    private sealed record AuxiliaryTexture(
        ulong MaterialName,
        string? Code,
        int Slot,
        string Binding,
        ulong Hash,
        TextureEntry? Entry,
        IReadOnlyList<AssetEntry> Candidates,
        string? Limitation,
        string BodyKey);

    private sealed class ExportRequest(
        ModelExportMode mode,
        OutputDestination destination,
        IProgress<ModelExportProgress>? progress,
        CancellationToken token,
        Func<IDisposable?>? beforeMove,
        ModelExportPolicy policy)
    {
        internal bool WantsMaterials => mode is ModelExportMode.Textured or ModelExportMode.RiggedTextured;
        internal bool WantsRig => mode is ModelExportMode.Rigged or ModelExportMode.RiggedTextured;
        internal bool IsComplete { get; set; } = true;
        internal CancellationToken Token { get; } = token;
        internal Func<IDisposable?>? BeforeMove { get; } = beforeMove;
        internal IProgress<ModelExportProgress>? Progress { get; } = progress;
        internal ModelExportPolicy Policy { get; } = policy;
        internal ModelDependencyResolver? Resolver { get; init; }
        internal HashSet<string> Diagnostics { get; } = new(StringComparer.Ordinal);
        internal List<AuxiliaryTexture> AuxiliaryTextures { get; } = new();
        private readonly HashSet<(ulong Material, int Slot, ulong Hash, string Body)> _auxiliaryKeys = new();

        internal GlbExportResult Write(IReadOnlyList<GlbPart> parts, GlbSkeleton? skeleton) =>
            GlbExporter.Write(parts, skeleton, mode, destination, Progress, Token, BeforeMove);

        private static string PhysicalKey(TextureEntry entry) =>
            $"{Path.GetFullPath(entry.ArchivePath)}|{entry.Row.BodyOffset:X}|"
            + $"{entry.Head.Width}x{entry.Head.Height}|0x{entry.Head.FormatKeyRaw:X4}";

        private static string CandidateKey(IReadOnlyList<AssetEntry> candidates) =>
            string.Join(
                "|",
                candidates
                    .Select(candidate => $"{Path.GetFullPath(candidate.BodyArchivePath)}"
                        + $"@{candidate.Row.BodyOffset:X}")
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal));

        private static string BodyTag(string key) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];

        internal void AddAuxiliaryTextures(ModelDrawDependency draw)
        {
            IReadOnlyList<ModelSlotTexture> slots = draw.Slots.Count > 0
                ? draw.Slots
                : FindSlot(draw, 0) is { } slotZero ? [slotZero] : [];
            foreach (ModelSlotTexture slot in slots)
            {
                TextureEntry? entry = SelectedTexture(slot.Texture);
                IReadOnlyList<AssetEntry> candidates = slot.Texture.Candidates;
                string bodyKey = entry is not null
                    ? PhysicalKey(entry)
                    : CandidateKey(candidates);
                if (!_auxiliaryKeys.Add((draw.MaterialName, slot.Index, slot.Hash, bodyKey)))
                {
                    continue;
                }

                string? limitation = entry is null
                    ? candidates.Count > 0
                        ? $"no selected body; {candidates.Count} candidate body/bodies preserved"
                        : "no selected texture"
                    : !TextureDecoder.CanDecodeMip0(entry.Head)
                        ? TextureDecoder.PreviewLimitation(entry.Head) ?? "unsupported texture"
                        : null;
                AuxiliaryTextures.Add(new AuxiliaryTexture(
                    draw.MaterialName,
                    draw.MaterialCode,
                    slot.Index,
                    slot.Binding,
                    slot.Hash,
                    entry,
                    candidates,
                    limitation,
                    bodyKey));
            }
        }

        internal int WriteAuxiliaryTextures(OutputDestination glb)
        {
            if (AuxiliaryTextures.Count == 0)
            {
                return 0;
            }

            string folder = Path.GetFileNameWithoutExtension(glb.FullPath) + "_textures";
            StringBuilder manifest = new();
            manifest.AppendLine("file\tmaterial\tcode\tslot\tbinding\thash\tsize\tformat\tnotes");
            int written = 0;
            bool stopped = false;
            Dictionary<string, string> writtenOutputs = new(StringComparer.Ordinal);
            foreach (AuxiliaryTexture texture in AuxiliaryTextures
                .OrderBy(item => item.MaterialName)
                .ThenBy(item => item.Slot)
                .ThenBy(item => item.BodyKey, StringComparer.Ordinal))
            {
                if (Token.IsCancellationRequested)
                {
                    Partial(
                        $"associated texture export cancelled after {written} file(s); "
                        + "the GLB is already published.");
                    return written;
                }

                string stem = $"{texture.MaterialName:X16}_{texture.Slot:D2}_"
                    + $"{SafeName(texture.Binding)}_{texture.Hash:X16}"
                    + $"_{BodyTag(texture.BodyKey)}";
                if (texture.Entry is not null && texture.Limitation is null)
                {
                    WriteOne(texture.Entry, stem, string.Empty);
                    if (stopped)
                    {
                        return written;
                    }

                    continue;
                }

                if (texture.Candidates.Count > 0)
                {
                    int candidateIndex = 0;
                    foreach (AssetEntry candidate in texture.Candidates
                        .GroupBy(item => (Path.GetFullPath(item.BodyArchivePath), item.Row.BodyOffset))
                        .Select(group => group.First()))
                    {
                        candidateIndex++;
                        TextureEntry? candidateEntry = candidate.Texture;
                        string candidateStem = stem
                            + $"_candidate{candidateIndex}_{candidate.Row.BodyOffset:X}"
                            + $"_{BodyTag($"{Path.GetFullPath(candidate.BodyArchivePath)}"
                                + $"@{candidate.Row.BodyOffset:X}")}";
                        if (candidateEntry is null)
                        {
                            manifest.AppendLine(
                                $"-\t{texture.MaterialName:X16}\t{texture.Code}\t{texture.Slot}\t"
                                + $"{texture.Binding}\t{texture.Hash:X16}\t-\t-\t"
                                + "candidate has no parsed bitmap header");
                            continue;
                        }

                        WriteOne(
                            candidateEntry, candidateStem,
                            "ambiguous candidate; no body selected");
                        if (stopped)
                        {
                            return written;
                        }
                    }

                    continue;
                }

                manifest.AppendLine(
                    $"-\t{texture.MaterialName:X16}\t{texture.Code}\t{texture.Slot}\t"
                    + $"{texture.Binding}\t{texture.Hash:X16}\t-\t-\t{texture.Limitation}");
                Add($"{texture.Binding} 0x{texture.Hash:X16}: {texture.Limitation}.");

                bool WriteOne(TextureEntry entry, string fileStem, string note)
                {
                    string file = fileStem + ".png";
                    string details = entry.Head.Format.Codec == TextureCodec.Bc6H
                        ? "BC6H tone-mapped 8-bit display; HDR not preserved"
                        : entry.Head.Format.Codec == TextureCodec.R16Unorm
                            ? "R16 16-bit grayscale preserved"
                            : entry.Head.Format.Codec == TextureCodec.Bc4
                                ? "BC4 single channel 8-bit gray"
                                : "RGBA decoded";
                    if (note.Length > 0)
                    {
                        details += "; " + note;
                    }

                    try
                    {
                        DecodedTexturePixels pixels = TextureExport.ReadPixels(entry, Token);
                        byte[] png = entry.Head.Format.Codec is TextureCodec.Bc4 or TextureCodec.R16Unorm
                            ? MaterialTextureExport.ScalarGray(pixels)
                            : MaterialTextureExport.Rgba(pixels);
                        string outputKey = Convert.ToHexString(SHA256.HashData(png))
                            + "|" + note;
                        if (writtenOutputs.TryGetValue(outputKey, out string? shared))
                        {
                            manifest.AppendLine(
                                $"{shared}\t{texture.MaterialName:X16}\t{texture.Code}\t{texture.Slot}\t"
                                + $"{texture.Binding}\t{texture.Hash:X16}\t"
                                + $"{entry.Head.Width}x{entry.Head.Height}\t"
                                + $"0x{entry.Head.FormatKeyRaw:X4}\t{details}; shared decoded body");
                            return true;
                        }

                        glb.CreateInFolder(folder, file, glb.Overwrite)
                            .WriteAllBytes(png, beforeCommit: null, cancellationToken: Token, beforeMove: BeforeMove);
                        writtenOutputs.Add(outputKey, file);
                        written++;
                        manifest.AppendLine(
                            $"{file}\t{texture.MaterialName:X16}\t{texture.Code}\t{texture.Slot}\t"
                            + $"{texture.Binding}\t{texture.Hash:X16}\t"
                            + $"{entry.Head.Width}x{entry.Head.Height}\t"
                            + $"0x{entry.Head.FormatKeyRaw:X4}\t{details}");
                        return true;
                    }
                    catch (OperationCanceledException)
                    {
                        stopped = true;
                        string reason = Token.IsCancellationRequested
                            ? "associated texture export cancelled"
                            : "associated texture publication refused by authority";
                        Partial(
                            $"material 0x{texture.MaterialName:X16} slot {texture.Slot} "
                            + $"0x{texture.Hash:X16}: {reason}; the GLB is already published.");
                        return false;
                    }
                    catch (Exception ex) when (IsDataError(ex))
                    {
                        Partial(
                            $"material 0x{texture.MaterialName:X16} slot {texture.Slot} "
                            + $"0x{texture.Hash:X16}: texture export failed: {ex.Message}");
                        manifest.AppendLine(
                            $"-\t{texture.MaterialName:X16}\t{texture.Code}\t{texture.Slot}\t"
                            + $"{texture.Binding}\t{texture.Hash:X16}\t-\t-\t{ex.Message}");
                        return false;
                    }
                }
            }

            if (Token.IsCancellationRequested)
            {
                Partial(
                    $"associated texture manifest was not published after {written} file(s); "
                    + "the GLB is already published.");
                return written;
            }

            try
            {
                glb.CreateInFolder(folder, "textures.txt", glb.Overwrite)
                    .WriteAllBytes(
                        Encoding.UTF8.GetBytes(manifest.ToString()),
                        beforeCommit: null,
                        cancellationToken: Token,
                        beforeMove: BeforeMove);
            }
            catch (OperationCanceledException)
            {
                string reason = Token.IsCancellationRequested
                    ? "associated texture export cancelled"
                    : "associated texture publication refused by authority";
                Partial(
                    $"{reason} before the texture manifest was published after "
                    + $"{written} file(s); the GLB is already published.");
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                Partial($"texture manifest failed: {ex.Message}");
            }

            return written;
        }

        private static string SafeName(string value)
        {
            StringBuilder safe = new(value.Length);
            foreach (char character in value)
            {
                safe.Append(char.IsLetterOrDigit(character) || character is '_' or '-'
                    ? character
                    : '_');
            }

            return safe.Length == 0 ? "slot" : safe.ToString();
        }

        internal void Add(string diagnostic)
        {
            if (!string.IsNullOrWhiteSpace(diagnostic))
            {
                Diagnostics.Add(diagnostic);
            }
        }

        internal void Partial(string diagnostic)
        {
            IsComplete = false;
            Add(diagnostic);
        }

        internal void Report(MeshOccurrenceReadResult mesh)
        {
            foreach (string diagnostic in mesh.Diagnostics.Concat(mesh.Errors))
            {
                Add(diagnostic);
            }

            if (mesh.Resolution.IsFallback || mesh.Resolution.HasRejectedCandidates || mesh.Errors.Count > 0)
            {
                IsComplete = false;
            }
        }
    }
}
