// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skins;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Reads one skin occurrence into the immutable data the skin preview applies. This is the
/// worker-side body read; cancellation and publication remain with <see cref="PreviewPipeline"/>.
/// </summary>
internal static class SkinPreviewReader
{
    internal static Task<SkinPreviewData> ReadAsync(
        AssetEntry entry,
        string key,
        IReadOnlyDictionary<ulong, AssetEntry> meshRows,
        CancellationToken cancellationToken) =>
        Task.Run(
            () =>
            {
                RequireAvailable(entry);
                SkinMeshResolver resolver = new(meshRows, cancellationToken);
                using FileStream stream = new(
                    entry.BodyArchivePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite);
                SkinData skin = SkinDecoder.Read(
                    stream, entry.BodyArchivePath, entry.Row, resolver.VertexCount);
                cancellationToken.ThrowIfCancellationRequested();
                SkinBinding? binding = null;
                string? bindingError = null;
                try
                {
                    binding = SkinBinding.Read(stream, entry.BodyArchivePath, entry.Row);
                }
                catch (InvalidDataException ex)
                {
                    bindingError = ex.Message;
                }

                cancellationToken.ThrowIfCancellationRequested();
                SkinPartRow[] parts = skin.Parts
                    .Select(part => new SkinPartRow(
                        part.Index,
                        part.MeshHash,
                        part.VertexCount,
                        part.Stride,
                        part.PacketCount,
                        part.PacketsParsed,
                        part.MaterialHash))
                    .ToArray();
                MeshSurface?[] surfaces = skin.Parts
                    .Select(part => resolver.ResolveSurface(part.MeshHash))
                    .ToArray();
                MeshGeometry?[] geometries = skin.Parts
                    .Select((part, index) =>
                        surfaces[index]?.Geometry ?? resolver.Resolve(part.MeshHash))
                    .ToArray();
                IReadOnlyList<ulong>[] packets = skin.Parts
                    .Select(part =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return skin.ReadMaterialSignatures(part);
                    })
                    .ToArray();
                cancellationToken.ThrowIfCancellationRequested();
                return new SkinPreviewData(
                    entry, key, skin, binding, bindingError, parts, geometries, surfaces, packets);
            },
            cancellationToken);

    internal static Task<IReadOnlyList<ulong>?> ReadPartPacketsAsync(
        AssetEntry entry,
        int part,
        IReadOnlyDictionary<ulong, AssetEntry> meshRows) =>
        Task.Run<IReadOnlyList<ulong>?>(() =>
        {
            if (!entry.BodyAvailable)
            {
                return null;
            }

            SkinMeshResolver resolver = new(meshRows);
            using FileStream stream = new(
                entry.BodyArchivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            SkinData skin = SkinDecoder.Read(
                stream, entry.BodyArchivePath, entry.Row, resolver.VertexCount);
            foreach (SkinPart candidate in skin.Parts)
            {
                if (candidate.Index == part)
                {
                    return skin.ReadMaterialSignatures(candidate);
                }
            }

            return null;
        });

    private static void RequireAvailable(AssetEntry entry)
    {
        if (!entry.BodyAvailable)
        {
            throw new InvalidDataException(
                $"Skin 0x{entry.NameHash:X16} has no readable body: {entry.BodyError}");
        }
    }
}
