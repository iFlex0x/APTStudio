// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Images;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Export;

// LinteX maps slot 13 as R=metalness, G=normal X, B=roughness, A=normal Y.
// See docs/formats.md for sample evidence and the normal-Y assumption.
internal static class MaterialTextureExport
{
    public static bool IsNonMetal(string? code) =>
        code is not null
        && (code.Contains("SSS", StringComparison.OrdinalIgnoreCase)
            || code.Contains("SKIN", StringComparison.OrdinalIgnoreCase)
            || code.Equals("CODE_EYE", StringComparison.Ordinal)
            || code.Equals("CODE_CORNEA", StringComparison.Ordinal));

    // A populated BC3 alpha channel alone does not establish blending.
    public static bool UsesAlpha(string? code) =>
        code is not null
        && (code.Contains("HAIR", StringComparison.OrdinalIgnoreCase)
            || code.Contains("FOLIAGE", StringComparison.OrdinalIgnoreCase)
            || code.Contains("SPEEDTREE", StringComparison.OrdinalIgnoreCase)
            || code.Equals("CODE_DIFFUSE_OPACITY_MASK", StringComparison.Ordinal)
            || code.Equals("CODE_CORNEA", StringComparison.Ordinal)
            || code.StartsWith("CODE_GLASS", StringComparison.Ordinal));

    public static byte[] PackedNormal(DecodedTexturePixels packed)
    {
        byte[] rgba = PackedNormalPixels(packed);
        return PngWriter.EncodeRgba(rgba, packed.Width, packed.Height);
    }

    internal static byte[] PackedNormalPixels(DecodedTexturePixels packed)
    {
        ArgumentNullException.ThrowIfNull(packed);
        return TransformPixels(packed, static (source, destination) =>
        {
            destination[0] = source[1];
            destination[1] = source[3];
            destination[2] = ReconstructZ(source[1], source[3]);
            destination[3] = 255;
        });
    }

    public static byte[] PackedMetallicRoughness(DecodedTexturePixels packed)
    {
        byte[] rgba = PackedMetallicRoughnessPixels(packed);
        return PngWriter.EncodeRgba(rgba, packed.Width, packed.Height);
    }

    internal static byte[] PackedMetallicRoughnessPixels(DecodedTexturePixels packed)
    {
        ArgumentNullException.ThrowIfNull(packed);
        return TransformPixels(packed, static (source, destination) =>
        {
            destination[0] = 255;
            destination[1] = source[2];
            destination[2] = source[0];
            destination[3] = 255;
        });
    }

    public static byte[] DirectNormal(
        DecodedTexturePixels normal,
        TextureCodec codec)
    {
        byte[] rgba = DirectNormalPixels(normal, codec);
        return PngWriter.EncodeRgba(rgba, normal.Width, normal.Height);
    }

    internal static byte[] DirectNormalPixels(
        DecodedTexturePixels normal,
        TextureCodec codec)
    {
        ArgumentNullException.ThrowIfNull(normal);
        if (codec != TextureCodec.Bc5)
        {
            return TransformPixels(normal, static (source, destination) =>
            {
                destination[0] = source[0];
                destination[1] = source[1];
                destination[2] = source[2];
                destination[3] = 255;
            });
        }

        return TransformPixels(normal, static (source, destination) =>
        {
            destination[0] = source[0];
            destination[1] = source[1];
            destination[2] = ReconstructZ(source[0], source[1]);
            destination[3] = 255;
        });
    }

    public static byte[] ScalarGray(DecodedTexturePixels image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.HasGray16)
        {
            return PngWriter.EncodeGray16(
                image.ToGray16BigEndian(), image.Width, image.Height);
        }

        byte[] rgba = image.ToRgba(int.MaxValue).Rgba;
        byte[] gray = new byte[image.Width * image.Height];
        for (int index = 0; index < gray.Length; index++)
        {
            gray[index] = rgba[index * 4];
        }

        return PngWriter.EncodeGray(gray, image.Width, image.Height);
    }

    public static byte[] Rgba(DecodedTexturePixels image)
    {
        ArgumentNullException.ThrowIfNull(image);
        byte[] rgba = image.ToRgba(int.MaxValue).Rgba;
        return PngWriter.EncodeRgba(rgba, image.Width, image.Height);
    }

    private static byte ReconstructZ(byte xByte, byte yByte)
    {
        float x = (xByte / 127.5f) - 1f;
        float y = (yByte / 127.5f) - 1f;
        float zSquared = 1f - (x * x) - (y * y);
        float z = zSquared > 0f ? MathF.Sqrt(zSquared) : 0f;
        return (byte)Math.Clamp((int)MathF.Round((z * 0.5f + 0.5f) * 255f), 0, 255);
    }

    private static byte[] TransformPixels(
        DecodedTexturePixels image,
        PixelTransform transform)
    {
        byte[] source = new byte[image.Width * 4];
        byte[] destination = new byte[image.Width * image.Height * 4];
        for (int row = 0; row < image.Height; row++)
        {
            image.CopyRow(row, source);
            for (int x = 0; x < image.Width; x++)
            {
                int at = ((row * image.Width) + x) * 4;
                transform(source.AsSpan(x * 4, 4), destination.AsSpan(at, 4));
            }
        }

        return destination;
    }

    private delegate void PixelTransform(
        ReadOnlySpan<byte> source, Span<byte> destination);
}
