// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AptStudio.Desktop.Tests.Browser;

namespace AptStudio.Desktop.Tests;

public sealed class BitmapSurfaceTests
{
    [Fact]
    public void CopyFromCopiesBgraPixels()
    {
        int[] pixels =
        [
            Color.FromArgb(255, 10, 20, 30).ToArgb(),
            Color.FromArgb(128, 200, 150, 100).ToArgb(),
        ];

        using Bitmap bitmap = BitmapSurface.CopyFrom(2, 1, pixels);

        Assert.Equal(Color.FromArgb(255, 10, 20, 30), bitmap.GetPixel(0, 0));
        Assert.Equal(Color.FromArgb(128, 200, 150, 100), bitmap.GetPixel(1, 0));
    }

    [Fact]
    public void CopyFromMatchesManualLockBitsCopy()
    {
        const int width = 3;
        const int height = 2;
        int[] pixels =
        [
            Color.FromArgb(255, 1, 2, 3).ToArgb(),
            Color.FromArgb(64, 4, 5, 6).ToArgb(),
            Color.FromArgb(255, 7, 8, 9).ToArgb(),
            Color.FromArgb(255, 10, 11, 12).ToArgb(),
            Color.FromArgb(1, 13, 14, 15).ToArgb(),
            Color.FromArgb(255, 16, 17, 18).ToArgb(),
        ];

        using Bitmap manual = new(width, height, PixelFormat.Format32bppArgb);
        BitmapData data = manual.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(
                    pixels,
                    y * width,
                    IntPtr.Add(data.Scan0, y * data.Stride),
                    width);
            }
        }
        finally
        {
            manual.UnlockBits(data);
        }

        using Bitmap copied = BitmapSurface.CopyFrom(width, height, pixels);

        for (int y = 0; y < height; y++)
        {
            Assert.Equal(
                ReadRow(manual, width, y),
                ReadRow(copied, width, y));
        }
    }

    [Fact]
    public void CopyFromDisposesDestinationWhenLockFails()
    {
        Bitmap? allocated = null;

        Assert.Throws<ArgumentException>(() => BitmapSurface.CopyFrom(
            4,
            3,
            new int[12],
            (_, _) => allocated = new Bitmap(
                1, 1, PixelFormat.Format32bppArgb)));

        Assert.NotNull(allocated);
        ThumbnailTestSupport.AssertDisposed(allocated);
    }

    [Fact]
    public void CreateDisposesDestinationWhenWriterThrows()
    {
        InvalidOperationException failure = new("writer failed");
        Bitmap? allocated = null;

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(
            () => BitmapSurface.Create(
                2,
                2,
                bitmap =>
                {
                    allocated = bitmap;
                    throw failure;
                },
                (_, _) => new Bitmap(2, 2, PixelFormat.Format32bppArgb)));

        Assert.Same(failure, thrown);
        Assert.NotNull(allocated);
        ThumbnailTestSupport.AssertDisposed(allocated);
    }

    [Fact]
    public void ScaleDownDisposesDestinationWhenDrawFails()
    {
        Bitmap source = new(2, 2, PixelFormat.Format32bppArgb);
        source.Dispose();
        Bitmap? allocated = null;

        Assert.Throws<ArgumentException>(() => BitmapSurface.ScaleDown(
            source,
            4,
            4,
            (_, _) => allocated = new Bitmap(
                4, 4, PixelFormat.Format32bppArgb)));

        Assert.NotNull(allocated);
        ThumbnailTestSupport.AssertDisposed(allocated);
    }

    [Fact]
    public void RowAddressAddsTheRowOffsetToTheLockedScanLine()
    {
        BitmapData data = new()
        {
            Scan0 = (IntPtr)4096,
            Stride = 16,
        };

        Assert.Equal(
            (IntPtr)(4096 + 32),
            BitmapSurface.RowAddress(data, 2, 4));
    }

    [Fact]
    public void RowAddressRejectsRowOffsetOutsideInt32()
    {
        BitmapData data = new()
        {
            Scan0 = (IntPtr)1,
            Stride = int.MaxValue,
        };

        Assert.Throws<InvalidOperationException>(
            () => BitmapSurface.RowAddress(data, 1, 1));
    }

    private static byte[] ReadRow(Bitmap bitmap, int width, int y)
    {
        BitmapData data = bitmap.LockBits(
            new Rectangle(0, 0, width, bitmap.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            byte[] row = new byte[width * 4];
            Marshal.Copy(
                IntPtr.Add(data.Scan0, y * data.Stride),
                row,
                0,
                row.Length);
            return row;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
