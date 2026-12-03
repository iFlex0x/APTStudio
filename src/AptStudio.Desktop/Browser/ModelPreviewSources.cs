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
    IReadOnlyList<ulong> Packets);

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

        List<MeshOwnerCandidate> bodies = new();
        Dictionary<string, HashSet<long>> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (MeshOwnerCandidate candidate in candidates)
        {
            string body = Path.GetFullPath(candidate.BodyArchivePath);
            if (!seen.TryGetValue(body, out HashSet<long>? offsets))
            {
                offsets = [];
                seen.Add(body, offsets);
            }

            if (!offsets.Add(candidate.Row.BodyOffset))
            {
                continue;
            }

            bodies.Add(candidate);
        }

        if (bodies.Count != 1)
        {
            return null;
        }

        MeshOwnerCandidate first = bodies[0];
        List<MeshOwnerCandidate> parts = candidates
            .Where(candidate => SameBody(candidate, first))
            .OrderBy(candidate => candidate.PartIndex)
            .ThenBy(candidate => candidate.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (MeshOwnerCandidate part in parts)
        {
            if (!part.Packets.SequenceEqual(first.Packets))
            {
                return null;
            }
        }

        return parts[0];
    }

    private static bool SameBody(MeshOwnerCandidate left, MeshOwnerCandidate right) =>
        left.Row.BodyOffset == right.Row.BodyOffset
        && Path.GetFullPath(left.BodyArchivePath).Equals(
            Path.GetFullPath(right.BodyArchivePath), StringComparison.OrdinalIgnoreCase);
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
            null);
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
                source.Packets));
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
                packets));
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
                owner.Packets));
    }

    private static bool SamePath(string left, string right) =>
        Path.GetFullPath(left).Equals(
            Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
}
