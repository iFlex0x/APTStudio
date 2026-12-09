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

// BodyOffset is the opened extent and must match RowBodyOffset.
public sealed record ModelMeshOccurrence(
    ulong NameHash,
    string ArchivePath,
    string BodyArchivePath,
    long BodyOffset,
    long RowBodyOffset,
    SourceRevision? Revision = null);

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

public sealed record ModelBitmapCandidateGroup(
    string MaterialArchive,
    ModelBitmapGroupKind Kind,
    IReadOnlyList<AssetEntry> Candidates,
    IReadOnlyList<string> Diagnostics)
{
    public IReadOnlyList<AssetEntry> Candidates { get; } = PublishedList<AssetEntry>.Copy(Candidates);
    public IReadOnlyList<string> Diagnostics { get; } = PublishedList<string>.Copy(Diagnostics);
}

// Selected requires equivalent stored bodies; equal preview pixels do not resolve
// ConflictingBitmap.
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

    // Empty unless Kind is Resolved.
    public IReadOnlyList<BodyKey> AcceptedBodies { get; init; } = Array.Empty<BodyKey>();
}

public sealed record ModelSlotTexture(
    int Index,
    string Binding,
    ulong Hash,
    ModelTextureEvidence Texture);

// Inferred means multi-draw ordering came from exact skin packets, not a declared
// draw name.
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

    // Populated only for all-slot resolution; slot 0 shares Texture.
    public IReadOnlyList<ModelSlotTexture> Slots { get; init; } = [];

    // The opaque preview hides this draw without removing it from the mesh.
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
