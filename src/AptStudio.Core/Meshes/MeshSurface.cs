// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using AptStudio.Core.Collections;

namespace AptStudio.Core.Meshes;

public sealed record MeshDraw(int IndexOffset, int IndexCount)
{
    public int IndexSet { get; init; }
}

public sealed class MeshSurface
{
    public MeshSurface(
        MeshGeometry Geometry,
        Vector2[] Uvs,
        IReadOnlyList<MeshDraw> Draws,
        IReadOnlyList<ulong> MaterialNames)
        : this(Geometry, Uvs, Draws, MaterialNames, owned: false)
    {
    }

    private MeshSurface(
        MeshGeometry geometry,
        Vector2[] uvs,
        IReadOnlyList<MeshDraw> draws,
        IReadOnlyList<ulong> materialNames,
        bool owned)
    {
        Geometry = geometry;
        ArgumentNullException.ThrowIfNull(uvs);
        Uvs = owned ? ImmutableCollectionsMarshal.AsImmutableArray(uvs) : ImmutableArray.Create<Vector2>(uvs);
        Draws = owned ? PublishedList<MeshDraw>.Take(draws) : PublishedList<MeshDraw>.Copy(draws);
        MaterialNames = owned
            ? PublishedList<ulong>.Take(materialNames)
            : PublishedList<ulong>.Copy(materialNames);
    }

    public MeshGeometry Geometry { get; }

    public ImmutableArray<Vector2> Uvs { get; }

    public IReadOnlyList<MeshDraw> Draws { get; }

    public IReadOnlyList<ulong> MaterialNames { get; }

    public ImmutableArray<int> SplitVertexCounts { get; private init; } = [];

    public MeshSkinShape SkinShape => new(
        Geometry.Positions.Length,
        Draws.Count,
        SplitVertexCounts,
        Draws.Select(draw => draw.IndexSet).ToImmutableArray());

    internal static MeshSurface FromOwned(
        MeshGeometry geometry,
        Vector2[] uvs,
        IReadOnlyList<MeshDraw> draws,
        IReadOnlyList<ulong> materialNames,
        ImmutableArray<int> splitVertexCounts) =>
        new(geometry, uvs, draws, materialNames, owned: true)
        {
            SplitVertexCounts = splitVertexCounts,
        };
}
