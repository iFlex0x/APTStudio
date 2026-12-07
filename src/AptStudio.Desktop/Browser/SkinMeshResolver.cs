// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;

namespace AptStudio.Desktop.Browser;

internal sealed record SkinMeshPart(
    MeshGeometry? Geometry,
    MeshSurface? Surface,
    AssetEntry? Entry);

/// <summary>
/// Skin-preview mesh reads keyed by hash. One accepted occurrence result serves
/// the vertex count, geometry and optional surface, so a skin does not decode
/// the same mesh body three times and cannot mix results from different rows.
/// </summary>
internal sealed class SkinMeshResolver
{
    private readonly MeshBodyResolver _bodies;
    private readonly CancellationToken _cancellationToken;
    private readonly Func<AssetEntry, CancellationToken, MeshProjection>? _projection;
    private readonly Dictionary<ulong, MeshOccurrenceReadResult> _results = new();
    private readonly HashSet<string> _diagnostics = new(StringComparer.Ordinal);

    public SkinMeshResolver(
        MeshBodyResolver bodies,
        CancellationToken cancellationToken = default,
        Func<AssetEntry, CancellationToken, MeshProjection>? projection = null)
    {
        _bodies = bodies;
        _cancellationToken = cancellationToken;
        _projection = projection;
    }

    public IReadOnlyList<string> Diagnostics => _diagnostics.ToList().AsReadOnly();

    public MeshGeometry? Resolve(ulong meshHash) => Read(meshHash).Geometry;

    public MeshSurface? ResolveSurface(ulong meshHash) => Read(meshHash).Surface;

    public MeshSkinShape? ResolveShape(ulong meshHash) => Read(meshHash).Surface?.SkinShape;

    public int? VertexCount(ulong meshHash) => Resolve(meshHash)?.Positions.Length;

    internal SkinMeshPart ResolvePart(ulong meshHash)
    {
        MeshOccurrenceReadResult result = Read(meshHash);
        return new SkinMeshPart(
            result.Geometry,
            result.Surface,
            result.Geometry is null ? null : result.Entry);
    }

    private MeshOccurrenceReadResult Read(ulong meshHash)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_results.TryGetValue(meshHash, out MeshOccurrenceReadResult? known))
        {
            return known;
        }

        MeshOccurrenceReadResult result = MeshOccurrenceReader.ReadProjection(
            _bodies, meshHash, _projection, _cancellationToken);

        // A skin part needs the mesh vertex count before it can select the
        // matching weight block. An unsupported projection is fatal here:
        // returning null would let the decoder guess from packet shape. A
        // missing, unavailable or malformed part stays a reported null so the
        // remaining parts can still be inspected with a specific reason.
        MeshOccurrenceFailure? failure = MeshOccurrencePolicy.Apply(
            result,
            MeshOccurrenceHandling.PreviewPart,
            message => _diagnostics.Add(message));
        if (failure is not null)
        {
            _results[meshHash] = result;
            return result;
        }

        foreach (string diagnostic in result.Diagnostics)
        {
            _diagnostics.Add($"mesh 0x{meshHash:X16}: {diagnostic}");
        }

        _results[meshHash] = result;
        return result;
    }
}
