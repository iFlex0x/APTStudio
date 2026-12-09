// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Collections;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;

namespace AptStudio.Core.Links;

public enum ModelDependencyKind
{
    Resolved,
    Partial,
    Unresolved,
    Conflicting,
}

public enum ModelMaterialKind
{
    Resolved,
    Missing,
    Unavailable,
    Conflicting,
}

public enum ModelTextureKind
{
    Resolved,
    MissingMaterial,
    MissingSlot,
    MissingBitmap,
    UnavailableBitmap,
    ConflictingBitmap,
}

public enum ModelBitmapGroupKind
{
    Candidates,
    Missing,
    Unavailable,
}

/// <summary>
/// <see cref="BodyOffset"/> is the opened extent and must match <see cref="RowBodyOffset"/>.
/// A null revision supplies no freshness evidence.
/// </summary>
public sealed record ModelMeshOccurrence(
    ulong NameHash,
    string ArchivePath,
    string BodyArchivePath,
    long BodyOffset,
    long RowBodyOffset,
    SourceRevision? Revision = null);

/// <summary>The specific skin part that supplied the mesh's packet order.</summary>
public sealed record ModelSkinPartOccurrence(
    ulong NameHash,
    string ArchivePath,
    string BodyArchivePath,
    long BodyOffset,
    int PartIndex,
    ulong MeshHash,
    string MeshOccurrenceArchivePath,
    string MeshBodyArchivePath,
    long MeshBodyOffset,
    IReadOnlyList<ulong> Packets,
    SourceRevision? Revision = null)
{
    public IReadOnlyList<ulong> Packets { get; } = PublishedList<ulong>.Copy(Packets);
}

public sealed record ModelDependencyRequest(
    ModelMeshOccurrence Mesh,
    MeshSurface Surface,
    ModelSkinPartOccurrence? SkinPart = null);

/// <summary>
/// A missing or unavailable preferred group blocks preview equivalence.
/// </summary>
public sealed record ModelBitmapCandidateGroup(
    string MaterialArchive,
    ModelBitmapGroupKind Kind,
    IReadOnlyList<AssetEntry> Candidates,
    IReadOnlyList<string> Diagnostics)
{
    public IReadOnlyList<AssetEntry> Candidates { get; } = PublishedList<AssetEntry>.Copy(Candidates);
    public IReadOnlyList<string> Diagnostics { get; } = PublishedList<string>.Copy(Diagnostics);
}

/// <summary>
/// <see cref="Selected"/> requires equivalent stored bodies. Preview pixel equality
/// does not resolve <see cref="ModelTextureKind.ConflictingBitmap"/>.
/// </summary>
public sealed record ModelTextureEvidence(
    ModelTextureKind Kind,
    int? Slot,
    ulong? Hash,
    AssetEntry? Selected,
    IReadOnlyList<ModelBitmapCandidateGroup> Groups,
    IReadOnlyList<string> Diagnostics)
{
    public IReadOnlyList<ModelBitmapCandidateGroup> Groups { get; } =
        PublishedList<ModelBitmapCandidateGroup>.Copy(Groups);

    public IReadOnlyList<string> Diagnostics { get; } = PublishedList<string>.Copy(Diagnostics);

    public IReadOnlyList<AssetEntry> Candidates =>
        Groups.SelectMany(group => group.Candidates).ToArray();

    /// <summary>
    /// Physical bodies accepted by the occurrence resolution. Empty unless
    /// <see cref="Kind"/> is <see cref="ModelTextureKind.Resolved"/>.
    /// </summary>
    public IReadOnlyList<BodyKey> AcceptedBodies { get; init; } = Array.Empty<BodyKey>();
}

public sealed record ModelSlotTexture(
    int Index,
    string Binding,
    ulong Hash,
    ModelTextureEvidence Texture);

/// <summary>
/// <see cref="Inferred"/> marks multi-draw ordering derived from exact skin
/// packets rather than a single declared draw name.
/// </summary>
public sealed record ModelDrawDependency(
    int DrawIndex,
    ulong MaterialName,
    bool Inferred,
    ModelMaterialKind MaterialKind,
    MaterialEntry? Material,
    IReadOnlyList<MaterialEntry> MaterialCandidates,
    ModelTextureEvidence Texture,
    IReadOnlyList<string> Diagnostics)
{
    public IReadOnlyList<MaterialEntry> MaterialCandidates { get; } =
        PublishedList<MaterialEntry>.Copy(MaterialCandidates);

    public IReadOnlyList<string> Diagnostics { get; } = PublishedList<string>.Copy(Diagnostics);

    public string? MaterialCode { get; init; }

    /// <summary>
    /// Populated only for all-slot resolution. Slot 0 shares <see cref="Texture"/>.
    /// </summary>
    public IReadOnlyList<ModelSlotTexture> Slots { get; init; } = [];

    /// <summary>
    /// The opaque preview hides this draw without removing it from the mesh.
    /// </summary>
    public bool IsTransparentPreview { get; init; }

    public bool IsResolved =>
        MaterialKind == ModelMaterialKind.Resolved
        && Texture.Kind == ModelTextureKind.Resolved;
}

public sealed record ModelDependencyResolution(
    ModelDependencyKind Kind,
    bool Ordered,
    IReadOnlyList<ModelDrawDependency> Draws,
    IReadOnlyList<string> Diagnostics)
{
    public IReadOnlyList<ModelDrawDependency> Draws { get; } =
        PublishedList<ModelDrawDependency>.Copy(Draws);

    public IReadOnlyList<string> Diagnostics { get; } = PublishedList<string>.Copy(Diagnostics);

    public ModelDependencyRequest? Request { get; init; }

    public bool IsResolved => Kind == ModelDependencyKind.Resolved;
}
