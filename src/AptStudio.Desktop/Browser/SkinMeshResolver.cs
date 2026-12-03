// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;

namespace AptStudio.Desktop.Browser;

internal sealed class SkinMeshResolver
{
    private readonly IReadOnlyDictionary<ulong, AssetEntry> _rows;
    private readonly CancellationToken _cancellationToken;
    private readonly Dictionary<ulong, MeshGeometry?> _geometry = new();
    private readonly Dictionary<ulong, MeshSurface?> _surfaces = new();

    public SkinMeshResolver(
        IReadOnlyDictionary<ulong, AssetEntry> rows,
        CancellationToken cancellationToken = default)
    {
        _rows = rows;
        _cancellationToken = cancellationToken;
    }

    public MeshGeometry? Resolve(ulong meshHash)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_geometry.TryGetValue(meshHash, out MeshGeometry? known))
        {
            return known;
        }

        MeshGeometry? geometry = null;
        if (_rows.TryGetValue(meshHash, out AssetEntry? row))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            try
            {
                geometry = MeshBodyLoader.Read(row);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException)
            {
            }
            catch (NotSupportedException ex)
            {
                // The skin decoder uses this count to select the matching vertex
                // block. Returning null would let it guess from packet shape, so
                // reject the whole skin load with the mesh identity instead.
                throw new InvalidDataException(
                    $"mesh 0x{meshHash:X16} cannot be projected for skin binding: "
                    + ex.Message,
                    ex);
            }
        }

        _geometry[meshHash] = geometry;
        return geometry;
    }

    public MeshSurface? ResolveSurface(ulong meshHash)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_surfaces.TryGetValue(meshHash, out MeshSurface? known))
        {
            return known;
        }

        MeshSurface? surface = null;
        if (_rows.TryGetValue(meshHash, out AssetEntry? row))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            try
            {
                surface = MeshBodyLoader.ReadSurface(row);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException)
            {
            }
        }

        _surfaces[meshHash] = surface;
        return surface;
    }

    public int? VertexCount(ulong meshHash) => Resolve(meshHash)?.Positions.Length;
}
