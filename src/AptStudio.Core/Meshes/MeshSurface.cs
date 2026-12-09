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
        : this(Geometry, Uvs, Draws, MaterialNames, colors: null, owned: false)
    {
    }

    private MeshSurface(
        MeshGeometry geometry,
        Vector2[] uvs,
        IReadOnlyList<MeshDraw> draws,
        IReadOnlyList<ulong> materialNames,
        Vector4[]? colors,
        bool owned)
    {
        Geometry = geometry;
        ArgumentNullException.ThrowIfNull(uvs);
        Uvs = owned ? ImmutableCollectionsMarshal.AsImmutableArray(uvs) : ImmutableArray.Create<Vector2>(uvs);
        Draws = owned ? PublishedList<MeshDraw>.Take(draws) : PublishedList<MeshDraw>.Copy(draws);
        MaterialNames = owned
            ? PublishedList<ulong>.Take(materialNames)
            : PublishedList<ulong>.Copy(materialNames);
        Colors = colors is null
            ? []
            : owned
                ? ImmutableCollectionsMarshal.AsImmutableArray(colors)
                : ImmutableArray.Create<Vector4>(colors);
        HasNonSentinelColors = colors is not null
            && colors.Length == geometry.Positions.Length
            && ContainsNonSentinelColor(colors);
        HasAuxiliaryControlPattern = HasNonSentinelColors
            && HasControlRanges(colors!);
    }

    public MeshGeometry Geometry { get; }

    public ImmutableArray<Vector2> Uvs { get; }

    /// <summary>
    /// Stride-32 R8G8B8A8_UNORM at vertex +28..31, in stored channel order.
    /// </summary>
    public ImmutableArray<Vector4> Colors { get; }

    /// <summary>
    /// The stored color is present and differs from the all-<c>FF</c> sentinel.
    /// </summary>
    public bool HasNonSentinelColors { get; }

    public static bool ContainsNonSentinelColor(IReadOnlyList<Vector4> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        foreach (Vector4 color in colors)
        {
            if (color.X < 1f || color.Y < 1f || color.Z < 1f || color.W < 1f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The stored color matches a control-mask shape from the sampled effect geometry.
    /// Classification also requires a neutral-white texture; see docs/formats.md.
    /// </summary>
    public bool HasAuxiliaryControlPattern { get; }

    private static bool HasControlRanges(Vector4[] colors)
    {
        const float tolerance = 1.5f / 255f;
        float[] low = [1f, 1f, 1f];
        float[] high = [0f, 0f, 0f];
        foreach (Vector4 color in colors)
        {
            low[0] = Math.Min(low[0], color.X);
            low[1] = Math.Min(low[1], color.Y);
            low[2] = Math.Min(low[2], color.Z);
            high[0] = Math.Max(high[0], color.X);
            high[1] = Math.Max(high[1], color.Y);
            high[2] = Math.Max(high[2], color.Z);
        }

        static bool Near(float value, float target) => Math.Abs(value - target) <= tolerance;
        if (Array.FindAll(high, channel => channel <= tolerance).Length >= 2)
        {
            return true;
        }

        if (Array.TrueForAll(low, channel => Near(channel, 128f / 255f))
            && Array.TrueForAll(high, channel => Near(channel, 128f / 255f)))
        {
            return true;
        }

        for (int channel = 0; channel < 3; channel++)
        {
            if (high[channel] - low[channel] <= tolerance
                && (Near(low[channel], 128f / 255f) || low[channel] >= 239f / 255f))
            {
                return true;
            }

            if (low[channel] >= 239f / 255f)
            {
                return true;
            }
        }

        return false;
    }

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
        ImmutableArray<int> splitVertexCounts,
        Vector4[]? colors = null) =>
        new(geometry, uvs, draws, materialNames, colors, owned: true)
        {
            SplitVertexCounts = splitVertexCounts,
        };
}
