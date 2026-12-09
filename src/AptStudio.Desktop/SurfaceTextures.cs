// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using System.Numerics;
using AptStudio.Core.Meshes;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop;

internal sealed record SurfaceTextureSource(
    MeshSurface Surface,
    IReadOnlyList<DecodedTexture?> Textures,
    IReadOnlyList<int>? HiddenDraws = null);

// Per-triangle texture binding for the software previews. Draws keep their own
// texture, so adjacent groups never share a sample.
internal sealed class SurfaceTextures
{
    private readonly ImmutableArray<Vector2> _uvs;
    private readonly DecodedTexture?[] _triangles;
    private readonly bool[] _hiddenTriangles;

    private SurfaceTextures(
        ImmutableArray<Vector2> uvs,
        int indexCount,
        DecodedTexture?[] triangles,
        bool[] hiddenTriangles)
    {
        _uvs = uvs;
        IndexCount = indexCount;
        _triangles = triangles;
        _hiddenTriangles = hiddenTriangles;
    }

    public int VertexCount => _uvs.Length;

    public int IndexCount { get; }

    public static SurfaceTextures? Create(SurfaceTextureSource? source) =>
        source is null
            ? null
            : Create(source.Surface, source.Textures, source.HiddenDraws);

    public static SurfaceTextures? Create(
        MeshSurface? surface,
        IReadOnlyList<DecodedTexture?>? textures,
        IReadOnlyList<int>? hiddenDraws = null)
    {
        if (surface is null || textures is null || textures.Count == 0)
        {
            return null;
        }

        MeshGeometry geometry = surface.Geometry;
        if (surface.Uvs.Length < geometry.Positions.Length || geometry.Indices.Length < 3)
        {
            return null;
        }

        DecodedTexture?[] triangleTextures = new DecodedTexture?[geometry.Indices.Length / 3];
        bool[] hiddenTriangles = new bool[triangleTextures.Length];
        bool any = false;
        HashSet<int> hidden = hiddenDraws is null
            ? []
            : new HashSet<int>(hiddenDraws);
        int draws = Math.Min(surface.Draws.Count, textures.Count);
        for (int draw = 0; draw < draws; draw++)
        {
            MeshDraw range = surface.Draws[draw];
            long first = Math.Max(range.IndexOffset, 0) / 3L;
            long end = Math.Min(
                (long)range.IndexOffset + range.IndexCount,
                geometry.Indices.Length) / 3L;
            if (hidden.Contains(draw))
            {
                for (long triangle = first; triangle < end; triangle++)
                {
                    hiddenTriangles[triangle] = true;
                }

                any = true;
                continue;
            }

            DecodedTexture? texture = textures[draw];
            if (texture is not { Width: > 0, Height: > 0 }
                || texture.Rgba.LongLength < (long)texture.Width * texture.Height * 4)
            {
                continue;
            }

            for (long triangle = first; triangle < end; triangle++)
            {
                triangleTextures[triangle] = texture;
                any = true;
            }
        }

        return any
            ? new SurfaceTextures(
                surface.Uvs, geometry.Indices.Length, triangleTextures, hiddenTriangles)
            : null;
    }

    public SurfaceTriangle Triangle(
        int triangle,
        int i0,
        int i1,
        int i2,
        ReadOnlySpan<float> inverseW)
    {
        if ((uint)triangle >= (uint)_triangles.Length)
        {
            return SurfaceTriangle.Shaded;
        }

        if (_hiddenTriangles[triangle])
        {
            return SurfaceTriangle.Hidden;
        }

        return SurfaceTriangle.Create(_uvs.AsSpan(), i0, i1, i2, inverseW, _triangles[triangle]);
    }

    public bool IsHidden(int triangle) =>
        (uint)triangle < (uint)_hiddenTriangles.Length && _hiddenTriangles[triangle];

    public Vector2 Uv(int index) =>
        (uint)index < (uint)_uvs.Length ? _uvs[index] : default;

    public bool CanSampleTexture(int triangle, int i0, int i1, int i2)
    {
        if ((uint)triangle >= (uint)_triangles.Length
            || _triangles[triangle] is null
            || (uint)i0 >= (uint)_uvs.Length
            || (uint)i1 >= (uint)_uvs.Length
            || (uint)i2 >= (uint)_uvs.Length)
        {
            return false;
        }

        return Finite(_uvs[i0]) && Finite(_uvs[i1]) && Finite(_uvs[i2]);
    }

    public SurfaceTriangle Triangle(
        int triangle,
        in ClipVertex a,
        in ClipVertex b,
        in ClipVertex c)
    {
        if ((uint)triangle >= (uint)_triangles.Length)
        {
            return SurfaceTriangle.Shaded;
        }

        if (_hiddenTriangles[triangle])
        {
            return SurfaceTriangle.Hidden;
        }

        return SurfaceTriangle.Create(
            _triangles[triangle],
            a.Uv, 1f / a.Clip.W,
            b.Uv, 1f / b.Clip.W,
            c.Uv, 1f / c.Clip.W);
    }

    private static bool Finite(Vector2 uv) =>
        float.IsFinite(uv.X) && float.IsFinite(uv.Y);
}

// One triangle of perspective-correct UV sampling. The rasterizer hands over
// screen barycentrics only; reciprocal clip W is applied here.
internal readonly struct SurfaceTriangle
{
    public static readonly SurfaceTriangle Shaded = default;

    public static readonly SurfaceTriangle Hidden = new(hidden: true);

    private readonly DecodedTexture? _texture;
    private readonly float _u0;
    private readonly float _v0;
    private readonly float _u1;
    private readonly float _v1;
    private readonly float _u2;
    private readonly float _v2;
    private readonly float _w0;
    private readonly float _w1;
    private readonly float _w2;
    private readonly bool _hidden;

    private SurfaceTriangle(bool hidden)
    {
        this = default;
        _hidden = hidden;
    }

    private SurfaceTriangle(
        DecodedTexture texture,
        float u0,
        float v0,
        float u1,
        float v1,
        float u2,
        float v2,
        float w0,
        float w1,
        float w2)
    {
        _texture = texture;
        _u0 = u0;
        _v0 = v0;
        _u1 = u1;
        _v1 = v1;
        _u2 = u2;
        _v2 = v2;
        _w0 = w0;
        _w1 = w1;
        _w2 = w2;
    }

    public bool IsTextured => _texture is not null;

    public bool IsHidden => _hidden;

    public static SurfaceTriangle Create(
        ReadOnlySpan<Vector2> uvs,
        int i0,
        int i1,
        int i2,
        ReadOnlySpan<float> inverseW,
        DecodedTexture? texture)
    {
        if (texture is not { Width: > 0, Height: > 0 }
            || texture.Rgba.LongLength < (long)texture.Width * texture.Height * 4
            || (uint)i0 >= (uint)uvs.Length
            || (uint)i1 >= (uint)uvs.Length
            || (uint)i2 >= (uint)uvs.Length
            || (uint)i0 >= (uint)inverseW.Length
            || (uint)i1 >= (uint)inverseW.Length
            || (uint)i2 >= (uint)inverseW.Length)
        {
            return Shaded;
        }

        Vector2 p0 = uvs[i0];
        Vector2 p1 = uvs[i1];
        Vector2 p2 = uvs[i2];
        float w0 = inverseW[i0];
        float w1 = inverseW[i1];
        float w2 = inverseW[i2];
        return Create(texture, p0, w0, p1, w1, p2, w2);
    }

    internal static SurfaceTriangle Create(
        DecodedTexture? texture,
        Vector2 p0,
        float w0,
        Vector2 p1,
        float w1,
        Vector2 p2,
        float w2)
    {
        if (texture is not { Width: > 0, Height: > 0 }
            || texture.Rgba.LongLength < (long)texture.Width * texture.Height * 4
            || !Finite(p0) || !Finite(p1) || !Finite(p2)
            || !Positive(w0) || !Positive(w1) || !Positive(w2))
        {
            return Shaded;
        }

        return new SurfaceTriangle(
            texture,
            p0.X * w0, p0.Y * w0,
            p1.X * w1, p1.Y * w1,
            p2.X * w2, p2.Y * w2,
            w0, w1, w2);
    }

    public bool TrySample(float l0, float l1, float l2, out int color)
    {
        color = 0;
        DecodedTexture? texture = _texture;
        if (texture is null)
        {
            return false;
        }

        float weight = (l0 * _w0) + (l1 * _w1) + (l2 * _w2);
        if (!(weight > 0f) || !float.IsFinite(weight))
        {
            return false;
        }

        float u = ((l0 * _u0) + (l1 * _u1) + (l2 * _u2)) / weight;
        float v = ((l0 * _v0) + (l1 * _v1) + (l2 * _v2)) / weight;
        if (!float.IsFinite(u) || !float.IsFinite(v))
        {
            return false;
        }

        int x = Wrap(u, texture.Width);
        int y = Wrap(v, texture.Height);
        int at = ((y * texture.Width) + x) * 4;
        byte[] rgba = texture.Rgba;
        color = unchecked((int)0xFF000000)
            | (rgba[at] << 16)
            | (rgba[at + 1] << 8)
            | rgba[at + 2];
        return true;
    }

    // Nearest texel with floor wrap, so negative UVs tile like the game does.
    internal static int Wrap(float coordinate, int size)
    {
        float tiled = coordinate - MathF.Floor(coordinate);
        int texel = (int)(tiled * size);
        return texel >= size ? size - 1 : texel;
    }

    private static bool Finite(Vector2 uv) =>
        float.IsFinite(uv.X) && float.IsFinite(uv.Y);

    private static bool Positive(float value) =>
        value > 0f && float.IsFinite(value);
}
