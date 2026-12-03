// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Textures;
using AptStudio.Desktop.Tests.Browser;

namespace AptStudio.Desktop.Tests;

public sealed class PreviewBitmapTests
{
    [Fact]
    public void CreateWritesBgraForGdiPlus()
    {
        byte[] rgba =
        [
            10, 20, 30, 255,
            200, 150, 100, 128,
        ];
        DecodedTexture image = new(0, 2, 1, rgba);
        using Bitmap bitmap = PreviewBitmap.Create(image);
        Assert.Equal(Color.FromArgb(255, 10, 20, 30), bitmap.GetPixel(0, 0));
        Assert.Equal(Color.FromArgb(128, 200, 150, 100), bitmap.GetPixel(1, 0));
    }

    [Fact]
    public void CreateFromPixelsWritesBgraForGdiPlus()
    {
        byte[] rgba =
        [
            10, 20, 30, 255,
            200, 150, 100, 128,
        ];
        DecodedTexturePixels image = DecodedTexturePixels.FromRgba(0, 2, 1, rgba);
        using Bitmap bitmap = PreviewBitmap.Create(image);
        Assert.Equal(Color.FromArgb(255, 10, 20, 30), bitmap.GetPixel(0, 0));
        Assert.Equal(Color.FromArgb(128, 200, 150, 100), bitmap.GetPixel(1, 0));
    }

    [Fact]
    public void CreateRejectsShortPixels()
    {
        DecodedTexture image = new(0, 2, 2, new byte[4]);
        Assert.Throws<ArgumentException>(() => PreviewBitmap.Create(image));
    }

    [Fact]
    public void PreviewBitmapCreateDisposesBitmapWhenCopyFails()
    {
        DecodedTexture image = new(0, 2, 2, new byte[16]);
        Bitmap? allocated = null;

        Assert.Throws<ArgumentException>(() => PreviewBitmap.Create(
            image,
            (_, _) => allocated = new Bitmap(1, 1)));

        Assert.NotNull(allocated);
        ThumbnailTestSupport.AssertDisposed(allocated);
    }
}
