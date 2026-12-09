// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using BCnEncoder.Shared;

namespace AptStudio.Core.Textures;

/// <summary>
/// Decoded mip pixels owned by the caller. The decoder's ColorRgba32 buffer stays private so
/// preview and export callers can copy one row at a time into their destination without allocating
/// a second image-sized RGBA array. The container owns only a managed array and needs no disposal.
/// </summary>
public sealed class DecodedTexturePixels
{
    private readonly ColorRgba32[] _pixels;
    private readonly ushort[]? _gray16;

    internal DecodedTexturePixels(
        int mip, int width, int height, ColorRgba32[] pixels, ushort[]? gray16 = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(mip);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.LongLength != (long)width * height)
        {
            throw new ArgumentException("Pixel count does not match the dimensions.", nameof(pixels));
        }

        if (gray16 is not null && gray16.LongLength != (long)width * height)
        {
            throw new ArgumentException("Gray16 count does not match the dimensions.", nameof(gray16));
        }

        Mip = mip;
        Width = width;
        Height = height;
        _pixels = pixels;
        _gray16 = gray16;
    }

    public bool HasGray16 => _gray16 is not null;

    /// <summary>Creates 16-bit scalar pixels while retaining 8-bit display pixels.</summary>
    public static DecodedTexturePixels FromGray16(
        int mip, int width, int height, ReadOnlySpan<ushort> gray16)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(mip);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (gray16.Length != (long)width * height)
        {
            throw new ArgumentException("Gray16 length does not match the dimensions.", nameof(gray16));
        }

        ColorRgba32[] pixels = new ColorRgba32[(long)width * height];
        ushort[] values = new ushort[pixels.Length];
        for (int index = 0; index < pixels.Length; index++)
        {
            ushort value = gray16[index];
            byte luminance = (byte)(((long)value * 255 + 32767) / 65535);
            pixels[index] = new ColorRgba32(luminance, luminance, luminance, 255);
            values[index] = value;
        }

        return new DecodedTexturePixels(mip, width, height, pixels, values);
    }

    /// <summary>Copies 16-bit samples in PNG's big-endian byte order.</summary>
    public byte[] ToGray16BigEndian()
    {
        if (_gray16 is null)
        {
            throw new InvalidOperationException("The decoded image has no 16-bit samples.");
        }

        byte[] bytes = new byte[_gray16.Length * 2];
        for (int index = 0; index < _gray16.Length; index++)
        {
            ushort value = _gray16[index];
            bytes[index * 2] = (byte)(value >> 8);
            bytes[index * 2 + 1] = (byte)value;
        }

        return bytes;
    }

    public int Mip { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>
    /// Creates a container from existing RGBA bytes. This is a copying factory for callers outside
    /// the decoder; the decode path uses the zero-copy internal constructor.
    /// </summary>
    public static DecodedTexturePixels FromRgba(
        int mip, int width, int height, ReadOnlySpan<byte> rgba)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(mip);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (rgba.Length != (long)width * height * 4)
        {
            throw new ArgumentException("RGBA length does not match the dimensions.", nameof(rgba));
        }

        ColorRgba32[] pixels = new ColorRgba32[(long)width * height];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new ColorRgba32(
                rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]);
        }

        return new DecodedTexturePixels(mip, width, height, pixels);
    }

    /// <summary>Copies one row in RGBA order, the PNG channel order.</summary>
    public void CopyRow(int row, Span<byte> destination)
    {
        if ((uint)row >= (uint)Height)
        {
            throw new ArgumentOutOfRangeException(nameof(row));
        }

        int stride = Width * 4;
        if (destination.Length < stride)
        {
            throw new ArgumentException("Destination row is too short.", nameof(destination));
        }

        ReadOnlySpan<ColorRgba32> source = _pixels.AsSpan(row * Width, Width);
        for (int x = 0; x < Width; x++)
        {
            ColorRgba32 pixel = source[x];
            int at = x * 4;
            destination[at] = pixel.r;
            destination[at + 1] = pixel.g;
            destination[at + 2] = pixel.b;
            destination[at + 3] = pixel.a;
        }
    }

    /// <summary>
    /// True only for an opaque, uniformly white image. The decoder uses this to
    /// classify the 0x06 neutral placeholder after reading the stored payload.
    /// </summary>
    public bool IsOpaqueWhite()
    {
        foreach (ColorRgba32 pixel in _pixels)
        {
            if (pixel.r != 255 || pixel.g != 255 || pixel.b != 255 || pixel.a != 255)
            {
                return false;
            }
        }

        return true;
    }

    public bool IsOpaque()
    {
        foreach (ColorRgba32 pixel in _pixels)
        {
            if (pixel.a != 255)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Converts to caller-owned RGBA, box-downscaling only when a dimension is
    /// above <paramref name="maxDimension"/>. The scaled path writes directly
    /// from the decoder buffer, so a large preview does not allocate a second
    /// full-size RGBA image before shrinking it.
    /// </summary>
    public DecodedTexture ToRgba(int maxDimension)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDimension, 1);
        if (Width <= maxDimension && Height <= maxDimension)
        {
            byte[] exact = new byte[Width * Height * 4];
            int exactStride = Width * 4;
            for (int y = 0; y < Height; y++)
            {
                CopyRow(y, exact.AsSpan(y * exactStride, exactStride));
            }

            return new DecodedTexture(Mip, Width, Height, exact);
        }

        double scale = Math.Min(
            (double)maxDimension / Width,
            (double)maxDimension / Height);
        int targetWidth = Math.Max(1, (int)Math.Round(Width * scale));
        int targetHeight = Math.Max(1, (int)Math.Round(Height * scale));
        byte[] rgba = new byte[targetWidth * targetHeight * 4];
        for (int y = 0; y < targetHeight; y++)
        {
            int sourceY0 = (int)((long)y * Height / targetHeight);
            int sourceY1 = Math.Max(
                sourceY0 + 1, (int)((long)(y + 1) * Height / targetHeight));
            for (int x = 0; x < targetWidth; x++)
            {
                int sourceX0 = (int)((long)x * Width / targetWidth);
                int sourceX1 = Math.Max(
                    sourceX0 + 1, (int)((long)(x + 1) * Width / targetWidth));
                long red = 0;
                long green = 0;
                long blue = 0;
                long alpha = 0;
                int count = (sourceX1 - sourceX0) * (sourceY1 - sourceY0);
                for (int sourceY = sourceY0; sourceY < sourceY1; sourceY++)
                {
                    ReadOnlySpan<ColorRgba32> row = _pixels.AsSpan(sourceY * Width, Width);
                    for (int sourceX = sourceX0; sourceX < sourceX1; sourceX++)
                    {
                        ColorRgba32 pixel = row[sourceX];
                        red += pixel.r;
                        green += pixel.g;
                        blue += pixel.b;
                        alpha += pixel.a;
                    }
                }

                int at = (y * targetWidth + x) * 4;
                rgba[at] = (byte)((red + count / 2) / count);
                rgba[at + 1] = (byte)((green + count / 2) / count);
                rgba[at + 2] = (byte)((blue + count / 2) / count);
                rgba[at + 3] = (byte)((alpha + count / 2) / count);
            }
        }

        return new DecodedTexture(Mip, targetWidth, targetHeight, rgba);
    }

    /// <summary>Copies one row in BGRA order, the Format32bppArgb memory order GDI+ expects.</summary>
    public void CopyRowBgra(int row, Span<byte> destination)
    {
        if ((uint)row >= (uint)Height)
        {
            throw new ArgumentOutOfRangeException(nameof(row));
        }

        int stride = Width * 4;
        if (destination.Length < stride)
        {
            throw new ArgumentException("Destination row is too short.", nameof(destination));
        }

        ReadOnlySpan<ColorRgba32> source = _pixels.AsSpan(row * Width, Width);
        for (int x = 0; x < Width; x++)
        {
            ColorRgba32 pixel = source[x];
            int at = x * 4;
            destination[at] = pixel.b;
            destination[at + 1] = pixel.g;
            destination[at + 2] = pixel.r;
            destination[at + 3] = pixel.a;
        }
    }
}
