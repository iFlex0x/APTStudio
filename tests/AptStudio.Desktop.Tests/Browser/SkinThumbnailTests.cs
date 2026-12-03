// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Numerics;
using AptStudio.Core.Meshes;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class SkinThumbnailTests
{
    [Fact]
    public void FigureFramesEveryPartWithTheUnionBounds()
    {
        MeshGeometry left = Part(-4f);
        MeshGeometry right = Part(4f);

        using Bitmap image = Assert.IsType<Bitmap>(
            SkinPartRenderer.RenderThumbnail([left, right]));

        Assert.Equal(BrowserVisual.ThumbnailSize, image.Width);
        Assert.Equal(BrowserVisual.ThumbnailSize, image.Height);
        Assert.True(HasFigure(image, 0, image.Width / 2), "left part is missing");
        Assert.True(HasFigure(image, image.Width / 2, image.Width), "right part is missing");
        Assert.False(
            HasFigure(image, image.Width / 2 - 3, image.Width / 2 + 3),
            "the parts were not laid out on the shared bounds");
    }

    [Fact]
    public void ThumbnailUsesTheListSurface()
    {
        using Bitmap image = Assert.IsType<Bitmap>(
            SkinPartRenderer.RenderThumbnail([Part(0f)]));

        Assert.Equal(
            Theme.Surface.ToArgb() & 0xFFFFFF,
            image.GetPixel(0, 0).ToArgb() & 0xFFFFFF);
    }

    [Fact]
    public void EmptyAssemblyHasNoThumbnail()
    {
        Assert.Null(SkinPartRenderer.RenderThumbnail([]));
        Assert.Null(SkinPartRenderer.RenderThumbnail(
            [new MeshGeometry([], [], Vector3.Zero, Vector3.Zero)]));
    }

    [Fact]
    public void ThumbnailSkipsMissingParts()
    {
        using Bitmap image = Assert.IsType<Bitmap>(
            SkinPartRenderer.RenderThumbnail([null, Part(0f)]));

        Assert.True(HasFigure(image, 0, image.Width));
    }

    private static MeshGeometry Part(float x)
    {
        Vector3[] positions =
        [
            new(x - 1f, -1f, 0f),
            new(x + 1f, -1f, 0f),
            new(x, 1f, 0f),
        ];
        Vector3 min = positions[0];
        Vector3 max = positions[0];
        foreach (Vector3 position in positions)
        {
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }

        return new MeshGeometry(positions, [0, 1, 2], min, max);
    }

    private static bool HasFigure(Bitmap image, int start, int end)
    {
        int background = Theme.Surface.ToArgb() & 0xFFFFFF;
        int first = Math.Max(2, start);
        int last = Math.Min(image.Width - 2, end);
        for (int y = 2; y < image.Height - 2; y++)
        {
            for (int x = first; x < last; x++)
            {
                if ((image.GetPixel(x, y).ToArgb() & 0xFFFFFF) != background)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
