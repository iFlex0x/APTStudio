// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.IO;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace AptStudio.Core.Textures;

public sealed record DecodedTexture(int Mip, int Width, int Height, byte[] Rgba);

public static class TextureDecoder
{
    private const int MaxDimension = 8192;

    public static bool CanDecodeMip0(TextureEntry texture) =>
        CanDecodeMip0(texture.Head);

    public static bool CanDecodeMip0(BitmapHead head) =>
        head.Kind == BitmapKind.Flat
        && head.Surfaces == 1
        && head.Width <= MaxDimension
        && head.Height <= MaxDimension
        && head.Format.Codec is TextureCodec.Bc1 or TextureCodec.Bc3 or TextureCodec.Bc7;

    public static DecodedTexture DecodeMip0(Stream stream, TextureEntry texture) =>
        DecodeMip(stream, texture, 0);

    public static DecodedTexture DecodeMip(Stream stream, TextureEntry texture, int mip)
    {
        DecodedTexturePixels decoded = DecodeMipPixels(stream, texture, mip);
        byte[] rgba = new byte[decoded.Width * decoded.Height * 4];
        int stride = decoded.Width * 4;
        for (int y = 0; y < decoded.Height; y++)
        {
            decoded.CopyRow(y, rgba.AsSpan(y * stride, stride));
        }

        return new DecodedTexture(decoded.Mip, decoded.Width, decoded.Height, rgba);
    }

    public static DecodedTexturePixels DecodeMip0Pixels(Stream stream, TextureEntry texture) =>
        DecodeMipPixels(stream, texture, 0);

    public static DecodedTexturePixels DecodeMipPixels(
        Stream stream, TextureEntry texture, int mip)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(texture);
        BitmapHead head = texture.Head;
        if (head.Kind == BitmapKind.Volume)
        {
            throw new NotSupportedException($"{Source(texture)}: volume layout is not decoded.");
        }

        if (head.Kind == BitmapKind.Cube)
        {
            throw new NotSupportedException($"{Source(texture)}: cube textures are not decoded.");
        }

        if (head.Surfaces != 1)
        {
            throw new NotSupportedException(
                $"{Source(texture)}: {head.Surfaces} surfaces are not decoded.");
        }

        CompressionFormat format = head.Format.Codec switch
        {
            TextureCodec.Bc1 => CompressionFormat.Bc1,
            TextureCodec.Bc3 => CompressionFormat.Bc3,
            TextureCodec.Bc7 => CompressionFormat.Bc7,
            _ => throw new NotSupportedException(
                $"{Source(texture)}: codec 0x{head.Format.Key:X2} is not decoded."),
        };

        // Largest verified decoded block texture in 1.3.0.0 is 8192x8192; keep the RGBA allocation bounded.
        if (head.Width > MaxDimension || head.Height > MaxDimension)
        {
            throw new NotSupportedException(
                $"{Source(texture)}: {head.Width}x{head.Height} exceeds the measured {MaxDimension} cap.");
        }

        if (mip < 0 || mip >= head.MipCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(mip), $"{Source(texture)}: mip {mip} is outside 0 to {head.MipCount - 1}.");
        }

        if (head.BodySize > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: body size {head.BodySize} is too large.");
        }

        if (head.BodySize > ResourceLimits.TextureBodyBytes)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: texture body {head.BodySize} exceeds the measured "
                + $"{ResourceLimits.TextureBodyBytes}-byte cap.");
        }

        if (head.StoredSize > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: stored size {head.StoredSize} is too large.");
        }

        int mipWidth = Math.Max(1, head.Width >> mip);
        int mipHeight = Math.Max(1, head.Height >> mip);
        long mipOffset = 0;
        for (int level = 0; level < mip; level++)
        {
            mipOffset += TextureFormats.MipBytes(
                head.Format.Family,
                Math.Max(1, head.Width >> level),
                Math.Max(1, head.Height >> level));
        }

        int mipBytes = (int)TextureFormats.MipBytes(head.Format.Family, mipWidth, mipHeight);
        if (mipOffset + mipBytes > head.StoredSize)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: mip {mip} needs {mipOffset + mipBytes} bytes, chain has {head.StoredSize}.");
        }

        byte[] data;
        if (head.Storage == BitmapStorage.Raw)
        {
            data = BodyRead.ReadExactlyAt(
                stream, texture.PayloadOffset + mipOffset, mipBytes, Source(texture));
        }
        else
        {
            byte[] body = ReadChain(stream, texture);
            data = body.AsSpan((int)mipOffset, mipBytes).ToArray();
        }

        ColorRgba32[] pixels = new BcDecoder().DecodeRaw(data, mipWidth, mipHeight, format);
        return new DecodedTexturePixels(mip, mipWidth, mipHeight, pixels);
    }

    private static byte[] ReadChain(Stream stream, TextureEntry texture)
    {
        BitmapHead head = texture.Head;
        byte[] frame = BodyRead.ReadExactlyAt(
            stream, texture.PayloadOffset, 8, Source(texture));
        uint decompressed = BinaryPrimitives.ReadUInt32LittleEndian(frame);
        uint compressed = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
        if (decompressed != head.BodySize)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: decompressed {decompressed} != body {head.BodySize}.");
        }

        if (compressed != head.CompressedSize)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: compressed {compressed} != header {head.CompressedSize}.");
        }

        if (compressed > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: compressed size {compressed} is too large.");
        }

        byte[] body = BodyRead.ReadLz4Frame(
            stream, texture.PayloadOffset, decompressed, compressed, Source(texture));
        if (body.Length < head.StoredSize)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: stored chain {head.StoredSize} exceeds decoded body {body.Length}.");
        }

        // Return the decoded body directly. The caller copies only the selected
        // mip slice, so the full stored-size chain is not duplicated.
        return body;
    }

    private static string Source(TextureEntry texture) =>
        $"{Path.GetFileName(texture.ArchivePath)} 0x{texture.Row.NameHash:X16}";
}
