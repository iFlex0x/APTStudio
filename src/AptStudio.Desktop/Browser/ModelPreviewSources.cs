// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Meshes;

namespace AptStudio.Desktop.Browser;

internal sealed record MeshOwnerCandidate(
    string ArchivePath,
    string BodyArchivePath,
    DpcEntry Row,
    int PartIndex,
    IReadOnlyList<ulong> Packets)
{
    public SourceRevision? Revision { get; init; }
}

// A direct multi-draw mesh has no packet table of its own. Only one physical
// skin body may order its draws, and a repeated part must agree with itself.
internal static class MeshOwnerPolicy
{
    public static MeshOwnerCandidate? Choose(IReadOnlyList<MeshOwnerCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0)
        {
            return null;
        }

        List<MeshOwnerCandidate> bodies = new(candidates.Count);
        HashSet<BodyKey> seen = new(BodyKey.PhysicalComparer);
        foreach (MeshOwnerCandidate candidate in candidates)
        {
            if (!BodyKey.TryCreate(
                candidate.BodyArchivePath,
                candidate.Row.BodyOffset,
                out BodyKey key,
                out _))
            {
                continue;
            }

            bodies.Add(candidate);
            seen.Add(key);
        }

        if (seen.Count != 1)
        {
            return null;
        }

        List<MeshOwnerCandidate> parts = bodies
            .OrderBy(candidate => candidate.PartIndex)
            .ThenBy(candidate => candidate.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        MeshOwnerCandidate first = parts[0];
        foreach (MeshOwnerCandidate part in parts)
        {
            if (!part.Packets.SequenceEqual(first.Packets))
            {
                return null;
            }
        }

        return first;
    }
}

internal static class ModelPreviewSources
{
    public static ModelSurfaceContext Direct(AssetEntry mesh, MeshSurface surface)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(surface);
        return new ModelSurfaceContext(
            mesh.ArchivePath,
            mesh.BodyArchivePath,
            mesh.Row.BodyOffset,
            mesh.Row,
            surface,
            null,
            null)
        {
            MeshRevision = mesh.Revision,
        };
    }

    public static ModelSurfaceContext? FromSource(
        AssetEntry mesh,
        MeshSurface surface,
        AssetEntry? skin,
        SkinMeshSource? source)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(surface);
        if (skin is null || source is null || source.PartIndex < 0)
        {
            return null;
        }

        // the source belongs to one physical skin occurrence, not to the hash
        if (skin.NameHash != source.Skin.Hash
            || skin.Row.BodyOffset != source.Skin.BodyOffset
            || !SamePath(skin.ArchivePath, source.Skin.ArchivePath)
            || !SamePath(skin.BodyArchivePath, source.Skin.BodyArchivePath))
        {
            return null;
        }

        return new ModelSurfaceContext(
            mesh.ArchivePath,
            mesh.BodyArchivePath,
            mesh.Row.BodyOffset,
            mesh.Row,
            surface,
            source.PartIndex,
            new ModelSkinContext(
                skin.ArchivePath,
                skin.Row,
                source.PartIndex,
                mesh.NameHash,
                mesh.ArchivePath,
                mesh.BodyArchivePath,
                mesh.Row.BodyOffset,
                source.Packets)
            {
                BodyArchivePath = skin.BodyArchivePath,
                Revision = skin.Revision,
            })
        {
            MeshRevision = mesh.Revision,
        };
    }

    public static ModelSurfaceContext? SkinPart(
        AssetEntry mesh,
        MeshSurface surface,
        AssetEntry skin,
        int partIndex,
        IReadOnlyList<ulong> packets)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(skin);
        ArgumentNullException.ThrowIfNull(packets);
        if (partIndex < 0)
        {
            return null;
        }

        return new ModelSurfaceContext(
            mesh.ArchivePath,
            mesh.BodyArchivePath,
            mesh.Row.BodyOffset,
            mesh.Row,
            surface,
            partIndex,
            new ModelSkinContext(
                skin.ArchivePath,
                skin.Row,
                partIndex,
                mesh.NameHash,
                mesh.ArchivePath,
                mesh.BodyArchivePath,
                mesh.Row.BodyOffset,
                packets)
            {
                BodyArchivePath = skin.BodyArchivePath,
                Revision = skin.Revision,
            })
        {
            MeshRevision = mesh.Revision,
        };
    }

    public static ModelSurfaceContext Owned(
        AssetEntry mesh,
        MeshSurface surface,
        MeshOwnerCandidate owner)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(owner);
        return new ModelSurfaceContext(
            mesh.ArchivePath,
            mesh.BodyArchivePath,
            mesh.Row.BodyOffset,
            mesh.Row,
            surface,
            owner.PartIndex,
            new ModelSkinContext(
                owner.ArchivePath,
                owner.Row,
                owner.PartIndex,
                mesh.NameHash,
                mesh.ArchivePath,
                mesh.BodyArchivePath,
                mesh.Row.BodyOffset,
                owner.Packets)
            {
                BodyArchivePath = owner.BodyArchivePath,
                Revision = owner.Revision,
            })
        {
            MeshRevision = mesh.Revision,
        };
    }

    private static bool SamePath(string left, string right) =>
        BodyPaths.SamePath(left, right);
}
