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
    private const int MaxMipCount = 32;

    // BC6H decodes through a full-precision staging buffer. The 16 MiB bound
    // matches the model preview source allocation and keeps the temporary at
    // the same order as the retained 8-bit result; a larger source is decoded
    // in block-row strips rather than changing the 8192 dimension cap.
    internal const long MaxHdrStagingBytes = 16L * 1024 * 1024;

    public static bool CanDecodeMip0(TextureEntry texture) =>
        CanDecodeMip0(texture.Head);

    /// <summary>
    /// Header-level decode eligibility. BC1/BC3/BC4/BC5/BC6H/BC7 and R16 are
    /// verified codecs; key 0x06 is only a neutral candidate here and still
    /// requires the all-FF payload check in <see cref="DecodeMipPixels"/>.
    /// </summary>
    public static bool CanDecodeMip0(BitmapHead head) =>
        head.Kind == BitmapKind.Flat
        && head.Surfaces == 1
        && head.MipCount is >= 1 and <= MaxMipCount
        && head.Width is > 0 and <= MaxDimension
        && head.Height is > 0 and <= MaxDimension
        && (IsDecodedCodec(head.Format.Codec)
            || IsNeutralBitmapCandidate(head));

    /// <summary>
    /// True only for codecs whose stored channels are established as color.
    /// BC4/BC5 auxiliary data, BC6H HDR data and R16 scalar data stay
    /// previewable but must not be used as a model's base color.
    /// </summary>
    public static bool CanUseAsBaseColor(BitmapHead head) =>
        head.Format.Codec is TextureCodec.Bc1 or TextureCodec.Bc3 or TextureCodec.Bc7
        || IsNeutralBitmapCandidate(head);

    /// <summary>
    /// Explains why a decodable bitmap is still not a base-color source, or
    /// returns null when it may be treated as color.
    /// </summary>
    public static string? BaseColorLimitation(BitmapHead head) =>
        CanUseAsBaseColor(head)
            ? null
            : head.Format.Codec switch
            {
                TextureCodec.Bc4 => "BC4-class single-channel data is not base color",
                TextureCodec.Bc5 => "BC5-class two-channel data is not base color",
                TextureCodec.Bc6H => "BC6H HDR data is not base color",
                TextureCodec.R16Unorm => "R16 single-channel data is not base color",
                _ => PreviewLimitation(head),
            };

    private static bool IsDecodedCodec(TextureCodec codec) =>
        codec is TextureCodec.Bc1 or TextureCodec.Bc3 or TextureCodec.Bc4
            or TextureCodec.Bc5 or TextureCodec.Bc6H or TextureCodec.Bc7
            or TextureCodec.R16Unorm;

    /// <summary>
    /// True for format 0x06, whose measured diffuse use is an opaque white
    /// 4x4 bitmap. The payload is checked for the all-FF pattern at decode
    /// time; other 0x06 content is a linear image with no established channel
    /// order and remains unsupported.
    /// </summary>
    public static bool IsNeutralBitmapCandidate(BitmapHead head) =>
        head.Format.Key == 0x06 && head.Format.Family == TextureFamily.Linear4;

    /// <summary>
    /// Explains why a bitmap cannot produce a color preview, or returns null
    /// when the decoder accepts it. The text distinguishes layout, metadata and
    /// verified-codec limits from a merely unsupported format key.
    /// </summary>
    public static string? PreviewLimitation(BitmapHead head)
    {
        ArgumentNullException.ThrowIfNull(head);
        if (head.Kind != BitmapKind.Flat)
        {
            return $"{head.Kind.ToString().ToLowerInvariant()} layout is not previewed";
        }

        if (head.Surfaces != 1)
        {
            return $"{head.Surfaces} surfaces are not previewed";
        }

        if (head.MipCount is < 1 or > MaxMipCount)
        {
            return $"mip count {head.MipCount} is outside 1 to {MaxMipCount}";
        }

        if (head.Width > MaxDimension || head.Height > MaxDimension)
        {
            return $"{head.Width}x{head.Height} exceeds the measured {MaxDimension} cap";
        }

        if (IsDecodedCodec(head.Format.Codec) || IsNeutralBitmapCandidate(head))
        {
            return null;
        }

        return head.Format.Key switch
        {
            0x11 => "format 0x11 is linear8 with unestablished channel encoding",
            0x15 => "format 0x15 is linear4 with unestablished channel encoding",
            0x19 => "format 0x19 is linear16 with unestablished channel encoding",
            _ => $"format 0x{head.Format.Key:X2} ({head.Format.Family}) is not a verified codec",
        };
    }

    public static DecodedTexture DecodeMip0(Stream stream, TextureEntry texture) =>
        DecodeMip(stream, texture, 0);

    /// <summary>
    /// Decodes one mip and returns a bounded RGBA preview. When the selected
    /// mip is larger than <paramref name="maxDimension"/>, downscaling reads the
    /// decoder buffer directly instead of allocating a full-size RGBA copy
    /// first.
    /// </summary>
    public static DecodedTexture DecodeMipPreview(
        Stream stream,
        TextureEntry texture,
        int mip,
        int maxDimension) =>
        DecodeMipPixels(stream, texture, mip).ToRgba(maxDimension);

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

    internal static DecodedTexturePixels DecodeMip0Pixels(Stream stream, TextureEntry texture) =>
        DecodeMipPixels(stream, texture, 0);

    internal static DecodedTexturePixels DecodeMip0Pixels(
        Stream stream, TextureEntry texture, CancellationToken cancellationToken) =>
        DecodeMipPixels(stream, texture, 0, cancellationToken);

    public static DecodedTexturePixels DecodeMipPixels(
        Stream stream, TextureEntry texture, int mip) =>
        DecodeMipPixels(stream, texture, mip, default);

    private static DecodedTexturePixels DecodeMipPixels(
        Stream stream, TextureEntry texture, int mip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(texture);
        cancellationToken.ThrowIfCancellationRequested();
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

        // A directly constructed header can bypass BitmapHead.Parse's mip cap.
        // Reject it before the mip-offset loop can run pathological work.
        if (head.MipCount is < 1 or > MaxMipCount)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: mip count {head.MipCount} is outside 1 to {MaxMipCount}.");
        }

        if (head.Width < 1 || head.Height < 1)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: {head.Width}x{head.Height} has a non-positive dimension.");
        }

        CompressionFormat? format = head.Format.Codec switch
        {
            TextureCodec.Bc1 => CompressionFormat.Bc1,
            TextureCodec.Bc3 => CompressionFormat.Bc3,
            TextureCodec.Bc4 => CompressionFormat.Bc4,
            TextureCodec.Bc5 => CompressionFormat.Bc5,
            TextureCodec.Bc7 => CompressionFormat.Bc7,
            TextureCodec.Bc6H or TextureCodec.R16Unorm => null,
            _ when IsNeutralBitmapCandidate(head) => null,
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

        if (head.BodySize > ResourceLimits.TextureBodyBytes)
        {
            throw new InvalidDataException(
                $"{Source(texture)}: texture body {head.BodySize} exceeds the measured "
                + $"{ResourceLimits.TextureBodyBytes}-byte cap.");
        }

        // A directly constructed header can bypass BitmapHead.Parse's
        // stored + 4 == body relationship, so the body cap alone does not bound
        // this field for every accepted input.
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
                stream, texture.PayloadOffset + mipOffset, mipBytes, Source(texture), cancellationToken);
        }
        else
        {
            byte[] body = ReadChain(stream, texture, cancellationToken);
            // Mip 0 already occupies the whole decoded chain. Pass it to the
            // decoder directly instead of duplicating the largest slice.
            data = mipOffset == 0 && body.Length == mipBytes
                ? body
                : body.AsSpan((int)mipOffset, mipBytes).ToArray();
        }

        if (head.Format.Codec == TextureCodec.Bc6H)
        {
            return DecodeBc6H(data, mip, mipWidth, mipHeight);
        }

        if (head.Format.Codec == TextureCodec.R16Unorm)
        {
            return DecodeR16(data, mip, mipWidth, mipHeight);
        }

        if (format is null)
        {
            // Format 0x06 is only verified as the neutral white diffuse. A
            // nonuniform 0x06 image is a linear layout whose channel order is
            // not established, so it must stay unsupported rather than being
            // painted with a guessed channel order.
            const int chunkSize = 1024 * 1024;
            for (int offset = 0; offset < data.Length; offset += chunkSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (data.AsSpan(offset, Math.Min(chunkSize, data.Length - offset)).ContainsAnyExcept(byte.MaxValue))
                {
                    throw new NotSupportedException(
                        $"{Source(texture)}: format 0x06 payload is not the verified all-FF neutral pattern.");
                }
            }

            ColorRgba32[] white = new ColorRgba32[(long)mipWidth * mipHeight];
            white.AsSpan().Fill(new ColorRgba32(255, 255, 255, 255));
            return new DecodedTexturePixels(mip, mipWidth, mipHeight, white);
        }

        // BC4 is a single channel. The decoder returns it in red, so copy that
        // value into green and blue for a readable RGB view; the channel
        // selector still exposes the individual components. BC5 remains a
        // two-channel R/G image because its signedness and normal encoding are
        // not established.
        BcDecoder decoder = new();
        ColorRgba32[] pixels = cancellationToken.CanBeCanceled
            ? decoder.DecodeRawAsync(data.AsMemory(), format.Value, mipWidth, mipHeight, cancellationToken)
                .GetAwaiter().GetResult()
            : decoder.DecodeRaw(data, mipWidth, mipHeight, format.Value);
        if (head.Format.Codec == TextureCodec.Bc4)
        {
            for (int index = 0; index < pixels.Length; index++)
            {
                byte value = pixels[index].r;
                pixels[index].g = value;
                pixels[index].b = value;
            }
        }

        return new DecodedTexturePixels(mip, mipWidth, mipHeight, pixels);
    }

    // BC6H stores linear HDR values. PNG and the preview surface are 8-bit, so
    // the display path applies Reinhard compression and a gamma 2.2
    // approximation (not the piecewise sRGB transfer curve). This is a display
    // transform: the decoded output no longer carries the stored HDR values.
    // Signedness is not established by the corpus evidence; the unsigned
    // format is assumed and its decoded values are preserved only through this
    // display transform.
    private static DecodedTexturePixels DecodeBc6H(
        byte[] data,
        int mip,
        int width,
        int height)
    {
        ColorRgba32[] pixels = new ColorRgba32[(long)width * height];
        BcDecoder decoder = new();
        int blocksWide = (width + 3) / 4;
        int blocksHigh = (height + 3) / 4;
        int blockRowsPerStrip = Math.Max(
            1,
            (int)(MaxHdrStagingBytes / ((long)width * 4 * 12)));
        int blockBytes = blocksWide * 16;
        for (int firstBlockRow = 0;
            firstBlockRow < blocksHigh;
            firstBlockRow += blockRowsPerStrip)
        {
            int blockRows = Math.Min(
                blockRowsPerStrip, blocksHigh - firstBlockRow);
            int stagingHeight = blockRows * 4;
            byte[] strip = data.AsSpan(
                firstBlockRow * blockBytes, blockRows * blockBytes).ToArray();
            ColorRgbFloat[] hdr = decoder.DecodeRawHdr(
                strip, width, stagingHeight, CompressionFormat.Bc6U);
            for (int row = 0; row < stagingHeight; row++)
            {
                int destinationRow = firstBlockRow * 4 + row;
                if (destinationRow >= height)
                {
                    break;
                }

                int source = row * width;
                int destination = destinationRow * width;
                for (int column = 0; column < width; column++)
                {
                    ColorRgbFloat value = hdr[source + column];
                    pixels[destination + column] = new ColorRgba32(
                        ToneMap(value.r),
                        ToneMap(value.g),
                        ToneMap(value.b),
                        255);
                }
            }
        }

        return new DecodedTexturePixels(mip, width, height, pixels);
    }

    private static byte ToneMap(float value)
    {
        if (!float.IsFinite(value) || value <= 0)
        {
            return 0;
        }

        float compressed = value / (1.0f + value);
        return (byte)Math.Clamp(
            MathF.Round(MathF.Pow(compressed, 1.0f / 2.2f) * 255.0f),
            0,
            255);
    }

    // Format 0x0C is a two-byte single-channel image. Corpus samples decode as
    // a continuous 16-bit height-like field centred near 0x7FFF, so the unsigned
    // normalized interpretation is used. Signedness is not otherwise claimed.
    private static DecodedTexturePixels DecodeR16(
        byte[] data,
        int mip,
        int width,
        int height)
    {
        int count = width * height;
        if (data.Length < count * 2)
        {
            throw new InvalidDataException(
                $"mip {mip} needs {count * 2} bytes for {width}x{height} R16, has {data.Length}.");
        }

        ushort[] samples = new ushort[count];
        for (int index = 0; index < count; index++)
        {
            samples[index] = BinaryPrimitives.ReadUInt16LittleEndian(
                data.AsSpan(index * 2, 2));
        }

        return DecodedTexturePixels.FromGray16(mip, width, height, samples);
    }

    private static byte[] ReadChain(Stream stream, TextureEntry texture, CancellationToken cancellationToken)
    {
        BitmapHead head = texture.Head;
        byte[] frame = BodyRead.ReadExactlyAt(
            stream, texture.PayloadOffset, 8, Source(texture), cancellationToken);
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
            stream, texture.PayloadOffset, decompressed, compressed, Source(texture), cancellationToken);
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
