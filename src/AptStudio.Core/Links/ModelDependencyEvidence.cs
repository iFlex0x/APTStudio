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
/// The exact mesh body the caller read the surface from. <see cref="BodyOffset"/>
/// is the opened extent and <see cref="RowBodyOffset"/> is the catalog row it
/// must match. <see cref="Revision"/> is the captured catalog revision when one
/// exists; a null revision is unverified, not unchanged.
/// </summary>
public sealed record ModelMeshOccurrence(
    ulong NameHash,
    string ArchivePath,
    string BodyArchivePath,
    long BodyOffset,
    long RowBodyOffset,
    SourceRevision? Revision = null);

/// <summary>
/// The exact skin part that supplied packet order for this mesh. The catalog
/// archive and actual body archive are both retained, along with the row offset
/// and captured revision when present.
/// </summary>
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
/// Candidate physical bodies selected for one preferred material context. A
/// missing or unavailable group blocks preview equivalence; it is never
/// silently replaced by another archive's body.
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
/// Headless slot-0 bitmap evidence. <see cref="Selected"/> is non-null only when
/// stored bodies are equivalent. Differing physical bodies stay
/// <see cref="ModelTextureKind.ConflictingBitmap"/> with no selected body, even
/// if a renderer later proves preview-only pixel equality.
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
}

/// <summary>
/// One draw's material and slot-0 bitmap evidence. <see cref="Material"/> and
/// <see cref="ModelTextureEvidence.Selected"/> are the selected physical
/// occurrences; when nothing was selected the candidate groups are the rejected
/// evidence. <see cref="Inferred"/> marks a multi-draw order established from
/// exact skin packet evidence instead of the single declared draw name.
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
