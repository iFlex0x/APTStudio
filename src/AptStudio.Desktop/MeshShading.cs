// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using System.Numerics;

namespace AptStudio.Desktop;

/// <summary>
/// Barycentric light interpolation shared by the mesh, skin and thumbnail rasterizers.
/// Flat shading keeps its precomputed color so the per-pixel path stays allocation-free.
/// </summary>
internal readonly struct MeshShading
{
    private readonly float _light0;
    private readonly float _light1;
    private readonly float _light2;
    private readonly int _flatColor;
    private readonly bool _smooth;

    private MeshShading(float light0, float light1, float light2, int flatColor, bool smooth)
    {
        _light0 = light0;
        _light1 = light1;
        _light2 = light2;
        _flatColor = flatColor;
        _smooth = smooth;
    }

    public bool IsSmooth => _smooth;

    public int FlatColor => _flatColor;

    public static MeshShading Flat(float light, int color) =>
        new(light, light, light, color, smooth: false);

    public static MeshShading Smooth(float light0, float light1, float light2) =>
        new(light0, light1, light2, 0, smooth: true);

    public float At(float b0, float b1, float b2) =>
        _smooth
            ? (b0 * _light0) + (b1 * _light1) + (b2 * _light2)
            : _light0;

    public static void FillVertexLight(
        ImmutableArray<Vector3> normals,
        Matrix4x4 rotation,
        float ambient,
        float diffuse,
        float[] target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Length < normals.Length)
        {
            throw new ArgumentException(
                "The vertex-light target must cover every normal.",
                nameof(target));
        }

        for (int index = 0; index < normals.Length; index++)
        {
            Vector3 normal = Vector3.TransformNormal(normals[index], rotation);
            float length = normal.Length();
            target[index] = length > 1e-6f
                ? ambient + diffuse * MathF.Abs(Vector3.Dot(normal / length, LightDirection))
                : float.NaN;
        }
    }

    internal static Vector3 LightDirection { get; } =
        Vector3.Normalize(new Vector3(0.35f, 0.8f, 0.5f));
}
