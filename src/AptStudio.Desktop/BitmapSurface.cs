// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AptStudio.Desktop;

// Owns the bitmap during construction: any throw after allocation disposes it before the
// original exception leaves this type. Production passes a null factory; tests inject one to
// exercise cleanup after a failed lock.
internal static class BitmapSurface
{
    public static Bitmap Create(
        int width,
        int height,
        Action<Bitmap> write,
        Func<int, int, Bitmap>? create = null)
    {
        ArgumentNullException.ThrowIfNull(write);
        ValidateDimensions(width, height);

        Bitmap bitmap = create is null
            ? new Bitmap(width, height, PixelFormat.Format32bppArgb)
            : create(width, height);
        ArgumentNullException.ThrowIfNull(bitmap, nameof(create));
        try
        {
            write(bitmap);
            return bitmap;
        }
        catch
        {
            DisposeQuietly(bitmap);
            throw;
        }
    }

    public static Bitmap CopyFrom(
        int width,
        int height,
        int[] pixels,
        Func<int, int, Bitmap>? create = null)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ValidateCopy(width, height, pixels);
        return Create(
            width,
            height,
            bitmap => CopyPixels(bitmap, width, height, pixels),
            create);
    }

    public static Bitmap ScaleDown(
        Bitmap source,
        int width,
        int height,
        Func<int, int, Bitmap>? create = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Create(
            width,
            height,
            destination =>
            {
                using Graphics graphics = Graphics.FromImage(destination);
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(source, 0, 0, width, height);
            },
            create);
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width), width, "Width must be positive.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(height), height, "Height must be positive.");
        }
    }

    private static void ValidateCopy(int width, int height, int[] pixels)
    {
        ValidateDimensions(width, height);
        if ((long)width * 4 > int.MaxValue)
        {
            throw new ArgumentException("Row byte count exceeds Int32.", nameof(width));
        }

        if (pixels.LongLength != (long)width * height)
        {
            throw new ArgumentException(
                "Pixel count does not match the dimensions.", nameof(pixels));
        }
    }

    // Internal so the address arithmetic is testable without a multi-gigabyte bitmap.
    internal static IntPtr RowAddress(BitmapData data, int y, int width)
    {
        ArgumentNullException.ThrowIfNull(data);
        long start = (long)y * data.Stride;
        long end = start + (long)width * 4;
        if (start < int.MinValue || start > int.MaxValue || end > int.MaxValue)
        {
            throw new InvalidOperationException(
                $"Locked bitmap row {y} does not fit in an Int32 address offset.");
        }

        return IntPtr.Add(data.Scan0, (int)start);
    }

    internal static void CopyPixels(
        Bitmap bitmap,
        int width,
        int height,
        int[] pixels)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentNullException.ThrowIfNull(pixels);
        ValidateCopy(width, height, pixels);

        BitmapData data = bitmap.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        bool copyFailed = false;
        try
        {
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(
                    pixels,
                    y * width,
                    RowAddress(data, y, width),
                    width);
            }
        }
        catch
        {
            copyFailed = true;
            throw;
        }
        finally
        {
            try
            {
                bitmap.UnlockBits(data);
            }
            catch (Exception ex) when (copyFailed
                && ex is ArgumentException or ExternalException)
            {
                // Keep the row-copy error visible; cleanup must not mask it.
            }
        }
    }

    private static void DisposeQuietly(Bitmap bitmap)
    {
        try
        {
            bitmap.Dispose();
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException)
        {
            // Cleanup must not replace the primary construction failure.
        }
    }
}
