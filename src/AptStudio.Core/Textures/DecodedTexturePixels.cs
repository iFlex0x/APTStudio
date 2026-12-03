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

    internal DecodedTexturePixels(int mip, int width, int height, ColorRgba32[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(mip);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.LongLength != (long)width * height)
        {
            throw new ArgumentException("Pixel count does not match the dimensions.", nameof(pixels));
        }

        Mip = mip;
        Width = width;
        Height = height;
        _pixels = pixels;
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
