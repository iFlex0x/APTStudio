// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using System.Numerics;
using AptStudio.Core.Meshes;

namespace AptStudio.Desktop.Browser;

internal static class MeshThumbnailRenderer
{
    private const int Supersample = 2;
    private const float Yaw = 0.65f;
    private const float Pitch = 0.35f;
    private const float FieldOfView = 0.7f;

    public static Bitmap? Render(MeshGeometry mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Positions.Length == 0 || mesh.Indices.Length < 3)
        {
            return null;
        }

        int size = BrowserVisual.ThumbnailSize;
        int scale = size * Supersample;
        int[] pixels = new int[scale * scale];
        float[] depth = new float[scale * scale];
        Array.Fill(pixels, Theme.Surface.ToArgb());
        Array.Fill(depth, float.PositiveInfinity);

        Vector3 center = (mesh.Min + mesh.Max) * 0.5f;
        float radius = MathF.Max((mesh.Max - mesh.Min).Length() * 0.5f, 1e-6f);
        Matrix4x4 rotation =
            Matrix4x4.CreateRotationY(Yaw) * Matrix4x4.CreateRotationX(Pitch);
        Matrix4x4 matrix = Matrix4x4.CreateTranslation(-center)
            * Matrix4x4.CreateScale(1f / radius)
            * rotation
            * Matrix4x4.CreateTranslation(0f, 0f, -3f)
            * Matrix4x4.CreatePerspectiveFieldOfView(
                FieldOfView, 1f, 0.05f, 20f);

        int count = mesh.Positions.Length;
        float[] sx = new float[count];
        float[] sy = new float[count];
        float[] sz = new float[count];
        Vector4[] clipPositions = new Vector4[count];
        bool[] valid = new bool[count];
        for (int index = 0; index < count; index++)
        {
            Vector4 clip = Vector4.Transform(
                new Vector4(mesh.Positions[index], 1f), matrix);
            clipPositions[index] = clip;
            valid[index] = Clipper.TryProject(
                clip, scale, scale,
                out sx[index], out sy[index], out sz[index], out _);
        }

        Span<ClipVertex> polygon = stackalloc ClipVertex[Clipper.MaxPolygonVertices];
        ImmutableArray<Vector3> normals = mesh.Normals;
        bool smooth = normals.Length == count;
        float[]? vertexLight = null;
        if (smooth)
        {
            vertexLight = new float[count];
            MeshShading.FillVertexLight(normals, rotation, 0.5f, 0.5f, vertexLight);
        }

        for (int triangle = 0; triangle + 2 < mesh.Indices.Length; triangle += 3)
        {
            int i0 = mesh.Indices[triangle];
            int i1 = mesh.Indices[triangle + 1];
            int i2 = mesh.Indices[triangle + 2];
            if ((uint)i0 >= (uint)count
                || (uint)i1 >= (uint)count
                || (uint)i2 >= (uint)count)
            {
                continue;
            }

            Vector3 p0 = mesh.Positions[i0];
            Vector3 p1 = mesh.Positions[i1];
            Vector3 p2 = mesh.Positions[i2];
            Vector3 normal = Vector3.Cross(p1 - p0, p2 - p0);
            if (normal.LengthSquared() < 1e-12f)
            {
                continue;
            }

            normal = Vector3.Normalize(Vector3.TransformNormal(normal, rotation));
            float light = 0.5f + 0.5f * MathF.Abs(Vector3.Dot(normal, MeshShading.LightDirection));
            bool triangleSmooth = smooth
                && !float.IsNaN(vertexLight![i0])
                && !float.IsNaN(vertexLight![i1])
                && !float.IsNaN(vertexLight![i2]);
            MeshShading shading = triangleSmooth
                ? MeshShading.Smooth(vertexLight![i0], vertexLight![i1], vertexLight![i2])
                : MeshShading.Flat(light, Shade(light));
            if (valid[i0] && valid[i1] && valid[i2])
            {
                Rasterize(
                    (sx[i0], sy[i0], sz[i0]),
                    (sx[i1], sy[i1], sz[i1]),
                    (sx[i2], sy[i2], sz[i2]),
                    shading,
                    pixels,
                    depth,
                    scale);
                continue;
            }

            ClipVertex a = new(clipPositions[i0], default, triangleSmooth ? vertexLight![i0] : 0f);
            ClipVertex b = new(clipPositions[i1], default, triangleSmooth ? vertexLight![i1] : 0f);
            ClipVertex c = new(clipPositions[i2], default, triangleSmooth ? vertexLight![i2] : 0f);
            ReadOnlySpan<ClipVertex> input = [a, b, c];
            int polygonCount = Clipper.ClipTriangle(input, polygon);
            if (polygonCount < 3)
            {
                continue;
            }

            for (int vertex = 1; vertex < polygonCount - 1; vertex++)
            {
                if (!TryProjectVertex(polygon[0], scale, out var pa)
                    || !TryProjectVertex(polygon[vertex], scale, out var pb)
                    || !TryProjectVertex(polygon[vertex + 1], scale, out var pc))
                {
                    continue;
                }

                MeshShading clippedShading = triangleSmooth
                    ? MeshShading.Smooth(
                        polygon[0].Light, polygon[vertex].Light,
                        polygon[vertex + 1].Light)
                    : MeshShading.Flat(light, Shade(light));
                Rasterize(pa, pb, pc, clippedShading, pixels, depth, scale);
            }
        }

        using Bitmap large = BitmapSurface.CopyFrom(scale, scale, pixels);
        return BitmapSurface.ScaleDown(large, size, size);
    }

    private static bool TryProjectVertex(
        in ClipVertex vertex,
        int size,
        out (float X, float Y, float Z) point)
    {
        if (Clipper.TryProject(
            vertex.Clip,
            size,
            size,
            out float x,
            out float y,
            out float z,
            out _))
        {
            point = (x, y, z);
            return true;
        }

        point = default;
        return false;
    }

    private static void Rasterize(
        (float X, float Y, float Z) a,
        (float X, float Y, float Z) b,
        (float X, float Y, float Z) c,
        in MeshShading shading,
        int[] pixels,
        float[] depth,
        int size)
    {
        float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (!float.IsFinite(area) || MathF.Abs(area) < 0.001f)
        {
            return;
        }

        float minXValue = MathF.Min(a.X, MathF.Min(b.X, c.X));
        float maxXValue = MathF.Max(a.X, MathF.Max(b.X, c.X));
        float minYValue = MathF.Min(a.Y, MathF.Min(b.Y, c.Y));
        float maxYValue = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
        if (!float.IsFinite(minXValue) || !float.IsFinite(maxXValue)
            || !float.IsFinite(minYValue) || !float.IsFinite(maxYValue)
            || maxXValue < 0.5f || minXValue > size - 0.5f
            || maxYValue < 0.5f || minYValue > size - 0.5f)
        {
            return;
        }

        float clampedMinX = Math.Clamp(minXValue, 0f, size - 1f);
        float clampedMaxX = Math.Clamp(maxXValue, 0f, size - 1f);
        float clampedMinY = Math.Clamp(minYValue, 0f, size - 1f);
        float clampedMaxY = Math.Clamp(maxYValue, 0f, size - 1f);
        int minX = (int)MathF.Floor(clampedMinX);
        int maxX = (int)MathF.Ceiling(clampedMaxX);
        int minY = (int)MathF.Floor(clampedMinY);
        int maxY = (int)MathF.Ceiling(clampedMaxY);
        if (minX > maxX || minY > maxY)
        {
            return;
        }

        float inverseArea = 1f / area;
        for (int y = minY; y <= maxY; y++)
        {
            float py = y + 0.5f;
            int row = y * size;
            for (int x = minX; x <= maxX; x++)
            {
                float px = x + 0.5f;
                float w0 = (c.X - b.X) * (py - b.Y) - (c.Y - b.Y) * (px - b.X);
                float w1 = (a.X - c.X) * (py - c.Y) - (a.Y - c.Y) * (px - c.X);
                float w2 = (b.X - a.X) * (py - a.Y) - (b.Y - a.Y) * (px - a.X);
                float l0 = w0 * inverseArea;
                float l1 = w1 * inverseArea;
                float l2 = w2 * inverseArea;
                if (l0 < 0f || l1 < 0f || l2 < 0f)
                {
                    continue;
                }

                float z = l0 * a.Z + l1 * b.Z + l2 * c.Z;
                int index = row + x;
                if (z >= depth[index])
                {
                    continue;
                }

                depth[index] = z;
                pixels[index] = shading.IsSmooth
                    ? Shade(shading.At(l0, l1, l2))
                    : shading.FlatColor;
            }
        }
    }

    private static int Shade(float light)
    {
        byte value = (byte)Math.Clamp(light * 220f, 0f, 255f);
        int red = (int)(value * 0.75f);
        int green = (int)(value * 0.85f);
        return unchecked((int)0xFF000000) | (red << 16) | (green << 8) | value;
    }
}
