// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skins;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Reads one skin occurrence into the immutable data the skin preview applies. This is the
/// worker-side body read; cancellation and publication remain with <see cref="PreviewPipeline"/>.
/// Each part carries its own resolved mesh and packet evidence so the preview cannot pair a
/// surface with another part's entry.
/// </summary>
internal static class SkinPreviewReader
{
    internal static Task<SkinPreviewData> ReadAsync(
        AssetEntry entry,
        string key,
        MeshBodyResolver meshBodies,
        CancellationToken cancellationToken) =>
        ReadAsync(entry, key, meshBodies, cancellationToken, projection: null);

    internal static Task<SkinPreviewData> ReadAsync(
        AssetEntry entry,
        string key,
        MeshBodyResolver meshBodies,
        CancellationToken cancellationToken,
        Func<AssetEntry, CancellationToken, MeshProjection>? projection) =>
        Task.Run(
            () =>
            {
                RequireAvailable(entry);
                RequireCurrent(entry);
                SkinMeshResolver resolver = new(
                    meshBodies, cancellationToken, projection);
                try
                {
                    using FileStream stream = new(
                        entry.BodyArchivePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite);
                    SkinPreviewBody preview = SkinDecoder.ReadPreview(
                        stream,
                        entry.BodyArchivePath,
                        entry.Row,
                        resolver.VertexCount,
                        cancellationToken,
                        resolver.ResolveShape);
                    cancellationToken.ThrowIfCancellationRequested();
                    SkinData skin = preview.Skin;
                    var parts = ImmutableArray.CreateBuilder<SkinPreviewPart>(skin.Parts.Length);
                    foreach (SkinPart part in skin.Parts)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        parts.Add(new SkinPreviewPart(
                            new SkinPartRow(
                                part.Index,
                                part.MeshHash,
                                part.VertexCount,
                                part.Stride,
                                part.PacketCount,
                                part.PacketsParsed,
                                part.MaterialHash),
                            resolver.ResolvePart(part.MeshHash),
                            skin.ReadMaterialSignatures(part).ToImmutableArray()));
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    RequireCurrent(entry);
                    return new SkinPreviewData(
                        entry,
                        key,
                        skin,
                        preview.Binding,
                        preview.BindingError,
                        parts.MoveToImmutable())
                    {
                        Diagnostics = resolver.Diagnostics,
                    };
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException
                    or UnauthorizedAccessException or NotSupportedException)
                {
                    // The skin parser can only see an unreadable mesh shape as a
                    // missing vertex count. Keep the specific mesh reason that the
                    // resolver already recorded instead of losing it in the
                    // parser's generic block message.
                    string? diagnostic = resolver.Diagnostics.FirstOrDefault();
                    if (diagnostic is null
                        || ex.Message.Contains(diagnostic, StringComparison.Ordinal))
                    {
                        throw;
                    }

                    throw new InvalidDataException($"{diagnostic} {ex.Message}", ex);
                }
            },
            cancellationToken);

    private static void RequireAvailable(AssetEntry entry)
    {
        if (!entry.BodyAvailable)
        {
            throw new InvalidDataException(
                $"Skin 0x{entry.NameHash:X16} has no readable body: {entry.BodyError}");
        }
    }

    private static void RequireCurrent(AssetEntry entry)
    {
        if (entry.Revision is { } revision && !revision.Matches(entry.BodyArchivePath))
        {
            throw new InvalidDataException(
                $"Skin 0x{entry.NameHash:X16} changed since cataloging.");
        }
    }
}
