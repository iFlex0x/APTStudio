// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;

namespace AptStudio.Desktop.Browser;

internal static class MeshBodyLoader
{
    public static MeshGeometry Read(AssetEntry entry)
    {
        RequireAvailable(entry);
        using FileStream stream = new(
            entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        MeshData data = MeshDecoder.Read(stream, entry.BodyArchivePath, entry.Row);

        // ToGeometry intentionally rejects multiple index sets. Surface preview
        // supports them; skin and pose callers translate the typed rejection
        // instead of silently projecting incomplete geometry.
        return data.Streams.Count == 0
            ? new MeshGeometry([], [], Vector3.Zero, Vector3.Zero)
            : data.ToGeometry();
    }

    public static MeshSurface ReadSurface(AssetEntry entry)
    {
        RequireAvailable(entry);
        using FileStream stream = new(
            entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return MeshDecoder.ReadSurface(stream, entry.BodyArchivePath, entry.Row);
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
