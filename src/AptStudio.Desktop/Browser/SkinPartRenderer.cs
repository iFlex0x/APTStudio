// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using System.Numerics;
using AptStudio.Core.Meshes;

namespace AptStudio.Desktop.Browser;

internal static class SkinPartRenderer
{
    private const int Supersample = 2;
    private const float FieldOfView = 0.7f;

    internal static MeshCamera DefaultCamera { get; } = new(0.38f, 0.18f, 1f, PointF.Empty);

    public static Bitmap RenderContext(
        IReadOnlyList<MeshGeometry?> parts,
        int selected,
        int width,
        int height)
    {
        return RenderContext(parts, selected, width, height, null);
    }

    public static Bitmap RenderContext(
        IReadOnlyList<MeshGeometry?> parts,
        int selected,
        int width,
        int height,
        IReadOnlyList<SurfaceTextureSource?>? surfaces) =>
        RenderContext(parts, selected, width, height, surfaces, default);

    public static Bitmap RenderContext(
        IReadOnlyList<MeshGeometry?> parts,
        int selected,
        int width,
        int height,
        IReadOnlyList<SurfaceTextureSource?>? surfaces,
        CancellationToken cancellationToken) =>
        RenderContext(parts, selected, width, height, surfaces, DefaultCamera, cancellationToken);

    public static Bitmap RenderContext(
        IReadOnlyList<MeshGeometry?> parts,
        int selected,
        int width,
        int height,
        IReadOnlyList<SurfaceTextureSource?>? surfaces,
        MeshCamera camera,
        CancellationToken cancellationToken) =>
        Render(parts, selected, width, height, Theme.Background, surfaces, camera, cancellationToken);

    public static Bitmap? RenderThumbnail(IReadOnlyList<MeshGeometry?> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (!parts.Any(part => part is { Positions.Length: > 0, Indices.Length: >= 3 }))
        {
            return null;
        }

        int size = BrowserVisual.ThumbnailSize;
        int scale = size * Supersample;
        using Bitmap large = Render(parts, -1, scale, scale, Theme.Surface, null, DefaultCamera, default);
        return BitmapSurface.ScaleDown(large, size, size);
    }

    private static Bitmap Render(
        IReadOnlyList<MeshGeometry?> parts,
        int selected,
        int width,
        int height,
        Color background,
        IReadOnlyList<SurfaceTextureSource?>? surfaces,
        MeshCamera camera,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);
        if ((long)w * h > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width), width, "Render target is larger than an Int32 index space.");
        }

        int area = w * h;
        int[] pixels = new int[area];
        float[] depth = new float[area];
        bool[] selectedMask = new bool[area];
        Array.Fill(pixels, background.ToArgb());
        Array.Fill(depth, float.PositiveInfinity);

        if (TryBounds(parts, out Vector3 center, out float radius))
        {
            Matrix4x4 rotation =
                Matrix4x4.CreateRotationY(camera.Yaw) * Matrix4x4.CreateRotationX(camera.Pitch);
            Matrix4x4 matrix = Matrix4x4.CreateTranslation(-center)
                * Matrix4x4.CreateScale(1f / radius)
                * rotation
                * Matrix4x4.CreateTranslation(
                    camera.Pan.X * 0.004f / camera.Zoom, -camera.Pan.Y * 0.004f / camera.Zoom, -3f / camera.Zoom)
                * Matrix4x4.CreatePerspectiveFieldOfView(
                    FieldOfView, w / (float)h, 0.05f, 20f);

            Span<ClipVertex> polygon = stackalloc ClipVertex[Clipper.MaxPolygonVertices];
            for (int part = 0; part < parts.Count; part++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MeshGeometry? geometry = parts[part];
                if (geometry is null
                    || geometry.Positions.Length == 0
                    || geometry.Indices.Length < 3)
                {
                    continue;
                }

                int count = geometry.Positions.Length;
                float[] sx = new float[count];
                float[] sy = new float[count];
                float[] sz = new float[count];
                float[] inverseW = new float[count];
                Vector4[] clipPositions = new Vector4[count];
                bool[] valid = new bool[count];
                for (int index = 0; index < count; index++)
                {
                    Vector4 clip = Vector4.Transform(
                        new Vector4(geometry.Positions[index], 1f), matrix);
                    clipPositions[index] = clip;
                    valid[index] = Clipper.TryProject(
                        clip, w, h,
                        out sx[index], out sy[index], out sz[index], out inverseW[index]);
                }

                bool isSelected = part == selected;
                ImmutableArray<Vector3> normals = geometry.Normals;
                bool smooth = normals.Length == count;
                float[]? vertexLight = null;
                if (smooth)
                {
                    vertexLight = new float[count];
                    MeshShading.FillVertexLight(normals, rotation, 0.5f, 0.5f, vertexLight);
                }

                SurfaceTextures? textures = SurfaceTextures.Create(
                    surfaces is not null && part < surfaces.Count
                        ? surfaces[part]
                        : null);
                if (textures is not null
                    && (textures.VertexCount != count
                        || textures.IndexCount != geometry.Indices.Length))
                {
                    textures = null;
                }

                for (int triangle = 0; triangle + 2 < geometry.Indices.Length; triangle += 3)
                {
                    if ((triangle & 0x3FF) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    int i0 = geometry.Indices[triangle];
                    int i1 = geometry.Indices[triangle + 1];
                    int i2 = geometry.Indices[triangle + 2];
                    if ((uint)i0 >= (uint)count
                        || (uint)i1 >= (uint)count
                        || (uint)i2 >= (uint)count)
                    {
                        continue;
                    }

                    Vector3 p0 = geometry.Positions[i0];
                    Vector3 p1 = geometry.Positions[i1];
                    Vector3 p2 = geometry.Positions[i2];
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
                        SurfaceTriangle texture = textures is null
                            ? SurfaceTriangle.Shaded
                            : textures.Triangle(triangle / 3, i0, i1, i2, inverseW);
                        if (texture.IsHidden)
                        {
                            continue;
                        }

                        Rasterize(
                            (sx[i0], sy[i0], sz[i0]),
                            (sx[i1], sy[i1], sz[i1]),
                            (sx[i2], sy[i2], sz[i2]),
                            shading,
                            texture,
                            isSelected,
                            pixels,
                            depth,
                            selectedMask,
                            w,
                            h);
                        continue;
                    }

                    if (textures?.IsHidden(triangle / 3) == true)
                    {
                        continue;
                    }

                    bool textured = textures?.CanSampleTexture(
                        triangle / 3, i0, i1, i2) == true;
                    ClipVertex a = new(
                        clipPositions[i0], textured ? textures!.Uv(i0) : default,
                        triangleSmooth ? vertexLight![i0] : 0f);
                    ClipVertex b = new(
                        clipPositions[i1], textured ? textures!.Uv(i1) : default,
                        triangleSmooth ? vertexLight![i1] : 0f);
                    ClipVertex c = new(
                        clipPositions[i2], textured ? textures!.Uv(i2) : default,
                        triangleSmooth ? vertexLight![i2] : 0f);
                    ReadOnlySpan<ClipVertex> input = [a, b, c];
                    int polygonCount = Clipper.ClipTriangle(input, polygon);
                    if (polygonCount < 3)
                    {
                        continue;
                    }

                    for (int vertex = 1; vertex < polygonCount - 1; vertex++)
                    {
                        if (!TryProjectVertex(polygon[0], w, h, out var pa)
                            || !TryProjectVertex(polygon[vertex], w, h, out var pb)
                            || !TryProjectVertex(polygon[vertex + 1], w, h, out var pc))
                        {
                            continue;
                        }

                        MeshShading clippedShading = triangleSmooth
                            ? MeshShading.Smooth(
                                polygon[0].Light, polygon[vertex].Light,
                                polygon[vertex + 1].Light)
                            : MeshShading.Flat(light, Shade(light));
                        SurfaceTriangle texture = textured
                            ? textures!.Triangle(
                                triangle / 3, polygon[0], polygon[vertex], polygon[vertex + 1])
                            : SurfaceTriangle.Shaded;
                        Rasterize(
                            pa,
                            pb,
                            pc,
                            clippedShading,
                            texture,
                            isSelected,
                            pixels,
                            depth,
                            selectedMask,
                            w,
                            h);
                    }
                }
            }
        }

        if (selected >= 0)
        {
            Outline(pixels, selectedMask, w, h);
        }

        return BitmapSurface.CopyFrom(w, h, pixels);
    }

    private static bool TryBounds(
        IReadOnlyList<MeshGeometry?> parts,
        out Vector3 center,
        out float radius)
    {
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        bool any = false;
        foreach (MeshGeometry? geometry in parts)
        {
            if (geometry is null || geometry.Positions.Length == 0)
            {
                continue;
            }

            min = Vector3.Min(min, geometry.Min);
            max = Vector3.Max(max, geometry.Max);
            any = true;
        }

        if (!any)
        {
            center = Vector3.Zero;
            radius = 1f;
            return false;
        }

        center = (min + max) * 0.5f;
        radius = MathF.Max((max - min).Length() * 0.5f, 1e-6f);
        return true;
    }

    private static bool TryProjectVertex(
        in ClipVertex vertex,
        int width,
        int height,
        out (float X, float Y, float Z) point)
    {
        if (Clipper.TryProject(
            vertex.Clip,
            width,
            height,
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
        SurfaceTriangle surface,
        bool selected,
        int[] pixels,
        float[] depth,
        bool[] selectedMask,
        int width,
        int height)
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
            || maxXValue < 0.5f || minXValue > width - 0.5f
            || maxYValue < 0.5f || minYValue > height - 0.5f)
        {
            return;
        }

        float clampedMinX = Math.Clamp(minXValue, 0f, width - 1f);
        float clampedMaxX = Math.Clamp(maxXValue, 0f, width - 1f);
        float clampedMinY = Math.Clamp(minYValue, 0f, height - 1f);
        float clampedMaxY = Math.Clamp(maxYValue, 0f, height - 1f);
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
            int row = y * width;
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
                int pixel = 0;
                bool textured = surface.IsTextured
                    && surface.TrySample(l0, l1, l2, out pixel);
                if (!textured)
                {
                    pixel = shading.IsSmooth
                        ? Shade(shading.At(l0, l1, l2))
                        : shading.FlatColor;
                    if (selected)
                    {
                        pixel = Tint(pixel);
                    }
                }

                pixels[index] = pixel;
                selectedMask[index] = selected;
            }
        }
    }

    private static void Outline(int[] pixels, bool[] mask, int width, int height)
    {
        int accent = Theme.Accent.ToArgb();
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int index = row + x;
                if (!mask[index])
                {
                    continue;
                }

                bool edge = x == 0
                    || x == width - 1
                    || y == 0
                    || y == height - 1
                    || !mask[index - 1]
                    || !mask[index + 1]
                    || !mask[index - width]
                    || !mask[index + width];
                if (edge)
                {
                    pixels[index] = accent;
                }
            }
        }
    }

    private static int Tint(int color)
    {
        int red = (color >> 16) & 0xFF;
        int green = (color >> 8) & 0xFF;
        int blue = color & 0xFF;
        red = (red * 8 + 79 * 2) / 10;
        green = (green * 8 + 195 * 2) / 10;
        blue = (blue * 8 + 247 * 2) / 10;
        return unchecked((int)0xFF000000) | (red << 16) | (green << 8) | blue;
    }

    private static int Shade(float light)
    {
        byte value = (byte)Math.Clamp(light * 220f, 0f, 255f);
        int red = (int)(value * 0.75f);
        int green = (int)(value * 0.85f);
        return unchecked((int)0xFF000000) | (red << 16) | (green << 8) | value;
    }
}
