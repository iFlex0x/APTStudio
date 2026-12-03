// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Numerics;
using AptStudio.Core.Meshes;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ModelTextureSamplingTests
{
    private const float Yaw = 0.38f;
    private const float Pitch = 0.18f;
    private const float FieldOfView = 0.7f;
    private const int Width = 200;
    private const int Height = 160;

    private static readonly Color Red = Color.FromArgb(255, 0, 0);
    private static readonly Color Green = Color.FromArgb(0, 255, 0);
    private static readonly Color Blue = Color.FromArgb(0, 0, 255);
    private static readonly Color Yellow = Color.FromArgb(255, 255, 0);

    [Fact]
    public void ForeshortenedTriangleSamplesByReciprocalW()
    {
        // Narrow triangle with one vertex close to the camera and two far away.
        Vector3[] positions =
        [
            new(-0.2f, 0f, 1f),
            new(0.2f, 0f, 1f),
            new(0f, 0f, -1f),
        ];
        MeshGeometry geometry = Geometry(positions, [0, 1, 2]);
        Vector2[] uvs = [new(0f, 0.5f), new(1f, 0.5f), new(1f, 0.5f)];
        MeshSurface surface = new(geometry, uvs, [new MeshDraw(0, 3)], [1UL]);
        DecodedTexture texture = Split(100, 4, 63);

        Matrix4x4 matrix = Camera(geometry, Width, Height);
        Projection[] projected = positions.Select(position => Project(matrix, position)).ToArray();
        Assert.All(projected, point => Assert.InRange(point.Z, 0.001f, 0.999f));

        float centroidX = (projected[0].X + projected[1].X + projected[2].X) / 3f;
        float centroidY = (projected[0].Y + projected[1].Y + projected[2].Y) / 3f;
        int pixelX = (int)MathF.Floor(centroidX);
        int pixelY = (int)MathF.Floor(centroidY);
        Barycentric bary = Barycentric.At(projected, pixelX + 0.5f, pixelY + 0.5f);
        Assert.InRange(MathF.Abs(bary.L0 - (1f / 3f)), 0f, 0.05f);
        Assert.InRange(MathF.Abs(bary.L1 - (1f / 3f)), 0f, 0.05f);

        float screenU = bary.L1 + bary.L2;
        float weight = (bary.L0 * projected[0].InverseW)
            + (bary.L1 * projected[1].InverseW)
            + (bary.L2 * projected[2].InverseW);
        float perspectiveU = ((bary.L1 * projected[1].InverseW)
            + (bary.L2 * projected[2].InverseW)) / weight;

        Color screenColor = SplitColor(screenU);
        Color perspectiveColor = SplitColor(perspectiveU);
        Assert.NotEqual(screenColor, perspectiveColor);

        using Bitmap image = SkinPartRenderer.RenderContext(
            [geometry],
            -1,
            Width,
            Height,
            [new SurfaceTextureSource(surface, [texture])]);

        Color actual = image.GetPixel(pixelX, pixelY);
        Assert.Equal(perspectiveColor.ToArgb(), actual.ToArgb());
        Assert.NotEqual(screenColor.ToArgb(), actual.ToArgb());
    }

    [Fact]
    public void EqualScreenWeightsUseReciprocalW()
    {
        Vector3[] positions =
        [
            new(-0.2f, 0f, 1f),
            new(0.2f, 0f, 1f),
            new(0f, 0f, -1f),
        ];
        MeshGeometry geometry = Geometry(positions, [0, 1, 2]);
        Vector2[] uvs = [new(0f, 0.5f), new(1f, 0.5f), new(1f, 0.5f)];
        MeshSurface surface = new(geometry, uvs, [new MeshDraw(0, 3)], [1UL]);
        DecodedTexture texture = Split(100, 4, 63);
        Matrix4x4 matrix = Camera(geometry, Width, Height);
        Projection[] projected = positions.Select(position => Project(matrix, position)).ToArray();

        SurfaceTextures? textures = SurfaceTextures.Create(surface, [texture]);
        Assert.NotNull(textures);
        SurfaceTriangle triangle = textures!.Triangle(
            0, 0, 1, 2, [projected[0].InverseW, projected[1].InverseW, projected[2].InverseW]);
        Assert.True(triangle.IsTextured);
        Assert.True(triangle.TrySample(1f / 3f, 1f / 3f, 1f / 3f, out int color));

        float weight = (projected[0].InverseW + projected[1].InverseW + projected[2].InverseW) / 3f;
        float perspectiveU = ((projected[1].InverseW + projected[2].InverseW) / 3f) / weight;
        float screenU = 2f / 3f;
        Assert.NotEqual(SplitColor(screenU), SplitColor(perspectiveU));
        Assert.Equal(SplitColor(perspectiveU).ToArgb(), Color.FromArgb(color).ToArgb());
    }

    [Fact]
    public void NegativeUvWrapsOnTheFloor()
    {
        MeshGeometry geometry = Quad(1f);
        DecodedTexture texture = Quadrants();
        MeshSurface surface = Surface(geometry, new Vector2(-0.25f, -0.25f), texture);

        using Bitmap image = SkinPartRenderer.RenderContext(
            [geometry],
            -1,
            Width,
            Height,
            [new SurfaceTextureSource(surface, [texture])]);

        // -0.25 wraps to 0.75, so the sample is the bottom-right texel.
        Assert.True(CountColor(image, Yellow, 0, 0, Width, Height) > 100);
        Assert.Equal(0, CountColor(image, Green, 0, 0, Width, Height));
    }

    [Fact]
    public void StoredVIsNotFlipped()
    {
        MeshGeometry geometry = Quad(1f);
        DecodedTexture texture = Rows(2, 2);
        MeshSurface surface = Surface(geometry, new Vector2(0.25f, 0.25f), texture);

        using Bitmap image = SkinPartRenderer.RenderContext(
            [geometry],
            -1,
            Width,
            Height,
            [new SurfaceTextureSource(surface, [texture])]);

        // v 0.25 reads the first stored row; a flip would read the green row.
        Assert.True(CountColor(image, Red, 0, 0, Width, Height) > 100);
        Assert.Equal(0, CountColor(image, Green, 0, 0, Width, Height));
    }

    [Fact]
    public void MissingTextureKeepsShadedPixels()
    {
        MeshGeometry geometry = Quad(1f);
        MeshSurface absent = Surface(geometry, new Vector2(0.25f, 0.25f), texture: null);
        MeshSurface noUv = new(
            geometry,
        [
            new(float.NaN, float.NaN),
            new(float.NaN, float.NaN),
            new(float.NaN, float.NaN),
            new(float.NaN, float.NaN),
        ],
        [new MeshDraw(0, 6)],
        [1UL]);

        using Bitmap plain = SkinPartRenderer.RenderContext([geometry], -1, Width, Height);
        using Bitmap absentImage = SkinPartRenderer.RenderContext(
            [geometry],
            -1,
            Width,
            Height,
            [new SurfaceTextureSource(absent, [null])]);
        using Bitmap noUvImage = SkinPartRenderer.RenderContext(
            [geometry],
            -1,
            Width,
            Height,
            [new SurfaceTextureSource(noUv, [Solid(2, 2, Red)])]);

        AssertSamePixels(plain, absentImage);
        AssertSamePixels(plain, noUvImage);
    }

    [Fact]
    public void AdjacentDrawsSampleTheirOwnTexture()
    {
        MeshGeometry geometry = Join(
            Quad(0.6f, new Vector3(-1.1f, 0f, 0f)),
            Quad(0.6f, new Vector3(1.1f, 0f, 0f)));
        Vector2[] uvs = Enumerable.Repeat(new Vector2(0.5f, 0.5f), geometry.Positions.Length)
            .ToArray();
        MeshSurface surface = new(
            geometry,
            uvs,
            [new MeshDraw(0, 6), new MeshDraw(6, 6)],
            [1UL, 2UL]);

        using Bitmap image = SkinPartRenderer.RenderContext(
            [geometry],
            -1,
            Width,
            Height,
            [new SurfaceTextureSource(surface, [Solid(2, 2, Red), Solid(2, 2, Green)])]);

        Assert.True(CountColor(image, Red, 0, 0, Width / 2, Height) > 100);
        Assert.True(CountColor(image, Green, Width / 2, 0, Width / 2, Height) > 100);
        Assert.Equal(0, CountColor(image, Green, 0, 0, Width / 2, Height));
        Assert.Equal(0, CountColor(image, Red, Width / 2, 0, Width / 2, Height));
    }

    [Fact]
    public void NearerTexturedDrawKeepsDepthOrder()
    {
        MeshGeometry near = Quad(0.8f, z: 0.4f);
        MeshGeometry far = Quad(0.8f, z: -0.4f);
        MeshGeometry geometry = Join(near, far);
        Vector2[] uvs = Enumerable.Repeat(new Vector2(0.5f, 0.5f), geometry.Positions.Length)
            .ToArray();
        MeshSurface surface = new(
            geometry,
            uvs,
            [new MeshDraw(0, 6), new MeshDraw(6, 6)],
            [1UL, 2UL]);

        using Bitmap image = SkinPartRenderer.RenderContext(
            [geometry],
            -1,
            Width,
            Height,
            [new SurfaceTextureSource(surface, [Solid(2, 2, Green), Solid(2, 2, Red)])]);

        // The near draw is textured green and must hide the red draw behind it.
        Assert.Equal(Green.ToArgb(), image.GetPixel(Width / 2, Height / 2).ToArgb());
    }

    [Fact]
    public void SelectedTexturedPartKeepsItsColourAndOutline()
    {
        MeshGeometry geometry = Quad(1f);
        DecodedTexture texture = Solid(2, 2, Color.White);
        MeshSurface surface = Surface(geometry, new Vector2(0.5f, 0.5f), texture);

        using Bitmap image = SkinPartRenderer.RenderContext(
            [geometry],
            0,
            Width,
            Height,
            [new SurfaceTextureSource(surface, [texture])]);

        // the tint used to wash a selected part; over a texture it read as coloured clothing
        Color center = image.GetPixel(Width / 2, Height / 2);
        Assert.Equal(Color.White.ToArgb(), center.ToArgb());
        Assert.True(CountColor(image, Theme.Accent, 0, 0, Width, Height) > 0);
    }

    [Fact]
    public void MeshViewSamplesSurfaceTexture()
    {
        MeshGeometry geometry = Quad(1f);
        DecodedTexture texture = Quadrants();
        MeshSurface surface = Surface(geometry, new Vector2(0.75f, 0.25f), texture);

        using MeshView view = new();
        view.SetMesh(new SurfaceTextureSource(surface, [texture]));
        using Bitmap image = view.RenderToBitmap(120, 90);

        // 0.75 / 0.25 is the top-right texel.
        Assert.Equal(Green.ToArgb(), image.GetPixel(60, 45).ToArgb());
    }

    [Fact]
    public void MeshViewWithoutTextureMatchesShaded()
    {
        MeshGeometry geometry = Quad(1f);
        MeshSurface surface = Surface(geometry, new Vector2(0.75f, 0.25f), texture: null);

        using MeshView shaded = new();
        shaded.SetMesh(geometry);
        using Bitmap expected = shaded.RenderToBitmap(120, 90);

        using MeshView untextured = new();
        untextured.SetMesh(new SurfaceTextureSource(surface, [null]));
        using Bitmap actual = untextured.RenderToBitmap(120, 90);

        AssertSamePixels(expected, actual);
    }

    [Fact]
    public void MeshViewWireframeIgnoresTexture()
    {
        MeshGeometry geometry = Quad(1f);
        MeshSurface surface = Surface(geometry, new Vector2(0.75f, 0.25f), Solid(2, 2, Red));

        using MeshView shaded = new();
        shaded.SetMesh(geometry);
        shaded.SetWireframe(true);
        using Bitmap expected = shaded.RenderToBitmap(120, 90);

        using MeshView textured = new();
        textured.SetMesh(new SurfaceTextureSource(surface, [Solid(2, 2, Red)]));
        textured.SetWireframe(true);
        using Bitmap actual = textured.RenderToBitmap(120, 90);

        AssertSamePixels(expected, actual);
    }

    [Fact]
    public void MeshViewRenderToBitmapDisposesDestinationWhenCopyFails()
    {
        using MeshView view = new();
        Bitmap? allocated = null;

        Assert.Throws<ArgumentException>(() => view.RenderToBitmap(
            4,
            3,
            (_, _) => allocated = new Bitmap(1, 1)));

        Assert.NotNull(allocated);
        ThumbnailTestSupport.AssertDisposed(allocated);
    }

    private static MeshSurface Surface(
        MeshGeometry geometry,
        Vector2 uv,
        DecodedTexture? texture)
    {
        Vector2[] uvs = Enumerable.Repeat(uv, geometry.Positions.Length).ToArray();
        return new MeshSurface(
            geometry,
            uvs,
            [new MeshDraw(0, geometry.Indices.Length)],
            [1UL]);
    }

    private static Color SplitColor(float u)
    {
        int column = Math.Clamp((int)(u * 100f), 0, 99);
        return column < 63 ? Red : Green;
    }

    private static Matrix4x4 Camera(MeshGeometry geometry, int width, int height)
    {
        Vector3 center = (geometry.Min + geometry.Max) * 0.5f;
        float radius = MathF.Max((geometry.Max - geometry.Min).Length() * 0.5f, 1e-6f);
        return Matrix4x4.CreateTranslation(-center)
            * Matrix4x4.CreateScale(1f / radius)
            * Matrix4x4.CreateRotationY(Yaw)
            * Matrix4x4.CreateRotationX(Pitch)
            * Matrix4x4.CreateTranslation(0f, 0f, -3f)
            * Matrix4x4.CreatePerspectiveFieldOfView(
                FieldOfView, width / (float)height, 0.05f, 20f);
    }

    private static Projection Project(Matrix4x4 matrix, Vector3 position)
    {
        Vector4 clip = Vector4.Transform(new Vector4(position, 1f), matrix);
        float inverse = 1f / clip.W;
        return new Projection(
            (clip.X * inverse * 0.5f + 0.5f) * Width,
            (0.5f - clip.Y * inverse * 0.5f) * Height,
            clip.Z * inverse,
            inverse);
    }

    private static int CountColor(
        Bitmap image,
        Color color,
        int x0,
        int y0,
        int width,
        int height)
    {
        int expected = color.ToArgb();
        int count = 0;
        for (int y = y0; y < y0 + height; y++)
        {
            for (int x = x0; x < x0 + width; x++)
            {
                if (image.GetPixel(x, y).ToArgb() == expected)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static void AssertSamePixels(Bitmap expected, Bitmap actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        for (int y = 0; y < expected.Height; y++)
        {
            for (int x = 0; x < expected.Width; x++)
            {
                Assert.Equal(
                    expected.GetPixel(x, y).ToArgb(),
                    actual.GetPixel(x, y).ToArgb());
            }
        }
    }

    private static MeshGeometry Geometry(Vector3[] positions, int[] indices)
    {
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        foreach (Vector3 position in positions)
        {
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }

        return new MeshGeometry(positions, indices, min, max);
    }

    private static MeshGeometry Join(params MeshGeometry[] parts)
    {
        List<Vector3> positions = new();
        List<int> indices = new();
        foreach (MeshGeometry part in parts)
        {
            int offset = positions.Count;
            positions.AddRange(part.Positions);
            foreach (int index in part.Indices)
            {
                indices.Add(index + offset);
            }
        }

        return Geometry(positions.ToArray(), indices.ToArray());
    }

    private static MeshGeometry Quad(float size, Vector3? center = null, float z = 0f)
    {
        float h = size * 0.5f;
        Vector3 at = center ?? Vector3.Zero;
        Vector3[] positions =
        [
            at + new Vector3(-h, -h, z),
            at + new Vector3(h, -h, z),
            at + new Vector3(h, h, z),
            at + new Vector3(-h, h, z),
        ];
        return Geometry(positions, [0, 1, 2, 0, 2, 3]);
    }

    private static DecodedTexture Solid(int width, int height, Color color)
    {
        byte[] rgba = new byte[width * height * 4];
        for (int at = 0; at < rgba.Length; at += 4)
        {
            rgba[at] = color.R;
            rgba[at + 1] = color.G;
            rgba[at + 2] = color.B;
            rgba[at + 3] = 255;
        }

        return new DecodedTexture(0, width, height, rgba);
    }

    private static DecodedTexture Quadrants()
    {
        DecodedTexture texture = Solid(2, 2, Red);
        Set(texture, 1, 0, Green);
        Set(texture, 0, 1, Blue);
        Set(texture, 1, 1, Yellow);
        return texture;
    }

    private static DecodedTexture Rows(int width, int height)
    {
        DecodedTexture texture = Solid(width, height, Red);
        for (int x = 0; x < width; x++)
        {
            Set(texture, x, height - 1, Green);
        }

        return texture;
    }

    private static DecodedTexture Split(int width, int height, int split)
    {
        DecodedTexture texture = Solid(width, height, Red);
        for (int y = 0; y < height; y++)
        {
            for (int x = split; x < width; x++)
            {
                Set(texture, x, y, Green);
            }
        }

        return texture;
    }

    private static void Set(DecodedTexture texture, int x, int y, Color color)
    {
        int at = (y * texture.Width + x) * 4;
        texture.Rgba[at] = color.R;
        texture.Rgba[at + 1] = color.G;
        texture.Rgba[at + 2] = color.B;
        texture.Rgba[at + 3] = 255;
    }

    private readonly record struct Projection(float X, float Y, float Z, float InverseW);

    private readonly record struct Barycentric(float L0, float L1, float L2)
    {
        public static Barycentric At(Projection[] p, float x, float y)
        {
            float area = (p[1].X - p[0].X) * (p[2].Y - p[0].Y)
                - (p[1].Y - p[0].Y) * (p[2].X - p[0].X);
            float w0 = ((p[2].X - p[1].X) * (y - p[1].Y))
                - ((p[2].Y - p[1].Y) * (x - p[1].X));
            float w1 = ((p[0].X - p[2].X) * (y - p[2].Y))
                - ((p[0].Y - p[2].Y) * (x - p[2].X));
            float w2 = ((p[1].X - p[0].X) * (y - p[0].Y))
                - ((p[1].Y - p[0].Y) * (x - p[0].X));
            return new Barycentric(w0 / area, w1 / area, w2 / area);
        }
    }
}
