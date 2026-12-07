// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;

namespace AptStudio.Core.Meshes;

/// <summary>
/// The counted mesh facts a skin weight table needs without projecting
/// positions or UVs. <see cref="SplitVertexCounts"/> is non-empty only when
/// the stored draw selectors corroborate a split surface.
/// </summary>
public sealed record MeshSkinShape(
    int VertexCount,
    int DrawCount,
    ImmutableArray<int> SplitVertexCounts,
    ImmutableArray<int> DrawIndexSets)
{
    public static MeshSkinShape Empty { get; } = new(0, 0, [], []);
}
