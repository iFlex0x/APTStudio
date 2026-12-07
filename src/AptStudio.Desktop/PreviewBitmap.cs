// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop;

internal static class PreviewBitmap
{
    internal static (Bitmap Bitmap, int Width, int Height) Decode(
        TextureEntry texture, int mip, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using FileStream stream = new(
            texture.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using TextureWorkLimiter.Lease lease = TextureWorkLimiter.Shared.Acquire(token);
        TextureSource.RequireOpenedHeader(stream, texture);
        DecodedTexturePixels image = TextureDecoder.DecodeMipPixels(stream, texture, mip);
        token.ThrowIfCancellationRequested();
        return (Create(image), image.Width, image.Height);
    }

    public static Bitmap Create(DecodedTexture image) => Create(image, null);

    public static Bitmap Create(DecodedTexturePixels image) => Create(image, null);

    internal static Bitmap Create(
        DecodedTexturePixels image, Func<int, int, Bitmap>? create)
    {
        ArgumentNullException.ThrowIfNull(image);
        return BitmapSurface.Create(
            image.Width,
            image.Height,
            bitmap => WriteRows(bitmap, image),
            create);
    }

    private static void WriteRows(Bitmap bitmap, DecodedTexturePixels image)
    {
        BitmapData data = bitmap.LockBits(
            new Rectangle(0, 0, image.Width, image.Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes = image.Width * 4;
            byte[] row = new byte[rowBytes];
            for (int y = 0; y < image.Height; y++)
            {
                image.CopyRowBgra(y, row);
                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, rowBytes);
            }
        }
        catch
        {
            try
            {
                bitmap.UnlockBits(data);
            }
            catch (Exception ex) when (ex is ArgumentException or ExternalException)
            {
                // Keep the copy failure visible; BitmapSurface disposes the bitmap.
            }

            throw;
        }

        bitmap.UnlockBits(data);
    }

    internal static Bitmap Create(DecodedTexture image, Func<int, int, Bitmap>? create)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Width <= 0 || image.Height <= 0)
        {
            throw new ArgumentException("Texture dimensions must be positive.", nameof(image));
        }

        if (image.Rgba.LongLength != (long)image.Width * image.Height * 4)
        {
            throw new ArgumentException("RGBA length does not match the dimensions.", nameof(image));
        }

        return BitmapSurface.Create(
            image.Width,
            image.Height,
            bitmap => WriteRows(bitmap, image),
            create);
    }

    private static void WriteRows(Bitmap bitmap, DecodedTexture image)
    {
        BitmapData data = bitmap.LockBits(
            new Rectangle(0, 0, image.Width, image.Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes = image.Width * 4;
            byte[] row = new byte[rowBytes];
            Span<uint> target = MemoryMarshal.Cast<byte, uint>(row.AsSpan());
            ReadOnlySpan<uint> source = MemoryMarshal.Cast<byte, uint>(image.Rgba.AsSpan());
            for (int y = 0; y < image.Height; y++)
            {
                ReadOnlySpan<uint> line = source.Slice(y * image.Width, image.Width);
                for (int x = 0; x < line.Length; x++)
                {
                    uint value = line[x];
                    target[x] = (value & 0xFF00FF00u)
                        | ((value & 0x00FF0000u) >> 16)
                        | ((value & 0x000000FFu) << 16);
                }

                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, rowBytes);
            }
        }
        catch
        {
            try
            {
                bitmap.UnlockBits(data);
            }
            catch (Exception ex) when (ex is ArgumentException or ExternalException)
            {
                // Keep the copy failure visible; BitmapSurface disposes the bitmap.
            }

            throw;
        }

        bitmap.UnlockBits(data);
    }
}
