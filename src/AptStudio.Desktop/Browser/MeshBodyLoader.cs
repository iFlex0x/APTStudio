// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;

namespace AptStudio.Desktop.Browser;

internal static class MeshBodyLoader
{
    public static MeshGeometry Read(
        AssetEntry entry,
        CancellationToken cancellationToken = default)
    {
        RequireAvailable(entry);
        using FileStream stream = new(
            entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        MeshData data = MeshDecoder.Read(
            stream, entry.BodyArchivePath, entry.Row, cancellationToken);

        // ToGeometry accepts one index set; use ReadSkinProjection for the full surface.
        return data.Streams.Count == 0
            ? new MeshGeometry([], [], Vector3.Zero, Vector3.Zero)
            : data.ToGeometry(cancellationToken);
    }

    public static MeshSurface ReadSurface(
        AssetEntry entry,
        CancellationToken cancellationToken = default)
    {
        RequireAvailable(entry);
        ModelSource.RequireCurrent(entry);
        using FileStream stream = new(
            entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        MeshSurface surface = MeshDecoder.ReadSurface(
            stream, entry.BodyArchivePath, entry.Row, cancellationToken);
        ModelSource.RequireCurrent(entry);
        return surface;
    }

    /// <summary>
    /// Projects the complete indexed surface for a thumbnail. A multi-index-set
    /// mesh is represented by every measured set, not by the single-set
    /// <see cref="Read"/> contract. Surface-only failures on a single-set mesh
    /// retain the indexed geometry; a split mesh whose stored selectors do not
    /// corroborate the streams remains a typed unsupported read.
    /// </summary>
    public static MeshGeometry ReadThumbnailGeometry(
        AssetEntry entry,
        CancellationToken cancellationToken = default) =>
        ReadSkinProjection(entry, cancellationToken).Geometry;

    public static MeshProjection ReadSkinProjection(
        AssetEntry entry,
        CancellationToken cancellationToken = default)
    {
        RequireAvailable(entry);
        using FileStream stream = new(
            entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return MeshDecoder.ReadSkinProjection(
            stream, entry.BodyArchivePath, entry.Row, cancellationToken);
    }

    private static void RequireAvailable(AssetEntry entry)
    {
        if (!entry.BodyAvailable)
        {
            throw new InvalidDataException(
                $"Mesh 0x{entry.NameHash:X16} has no readable body: {entry.BodyError}");
        }
    }
}
