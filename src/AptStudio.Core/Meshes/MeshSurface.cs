// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;

namespace AptStudio.Core.Meshes;

public sealed record MeshDraw(int IndexOffset, int IndexCount);

public sealed record MeshSurface
{
    private Vector2[] _uvs;
    private IReadOnlyList<MeshDraw> _draws;
    private IReadOnlyList<ulong> _materialNames;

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
        _uvs = owned ? uvs : Snapshot(uvs);
        _draws = owned ? MeshIndexSet.OwnedList(draws) : MeshIndexSet.SnapshotList(draws);
        _materialNames = owned
            ? MeshIndexSet.OwnedList(materialNames)
            : MeshIndexSet.SnapshotList(materialNames);
    }

    public MeshGeometry Geometry { get; init; }

    public Vector2[] Uvs
    {
        get => _uvs;
        init => _uvs = Snapshot(value);
    }

    public IReadOnlyList<MeshDraw> Draws
    {
        get => _draws;
        init => _draws = MeshIndexSet.SnapshotList(value);
    }

    public IReadOnlyList<ulong> MaterialNames
    {
        get => _materialNames;
        init => _materialNames = MeshIndexSet.SnapshotList(value);
    }

    public void Deconstruct(
        out MeshGeometry Geometry,
        out Vector2[] Uvs,
        out IReadOnlyList<MeshDraw> Draws,
        out IReadOnlyList<ulong> MaterialNames)
    {
        Geometry = this.Geometry;
        Uvs = this.Uvs;
        Draws = this.Draws;
        MaterialNames = this.MaterialNames;
    }

    internal static MeshSurface FromOwned(
        MeshGeometry geometry,
        Vector2[] uvs,
        IReadOnlyList<MeshDraw> draws,
        IReadOnlyList<ulong> materialNames) =>
        new(geometry, uvs, draws, materialNames, owned: true);

    private static Vector2[] Snapshot(Vector2[] uvs)
    {
        ArgumentNullException.ThrowIfNull(uvs);
        return (Vector2[])uvs.Clone();
    }
}
