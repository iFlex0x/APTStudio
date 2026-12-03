// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Security.Cryptography;
using AptStudio.Core.Containers;
using AptStudio.Core.Textures;
using K4os.Compression.LZ4;

namespace AptStudio.Core.Tests.Textures;

public sealed class TextureDecoderTests
{
    private static readonly byte[] Bc1Red = [0x00, 0xF8, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    private static readonly byte[] Bc1Green = [0xE0, 0x07, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    private static readonly byte[] Bc3RedOpaque =
        [0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, .. Bc1Red];

    // 8x8 BC7 gradient (x*32, y*32, (x+y)*16), mip 0 plus a 4x4 mip 1.
    // Fixture authoring note: encoded by BCnEncoder 2.3.0; the expected hashes
    // were originally recorded with texture2ddecoder (BGRA output reordered to
    // RGBA). The external comparison log is not retained in this checkout; the
    // committed bytes and hashes are the regression oracle.
    private static readonly byte[] Bc7Chain = Convert.FromHexString(
        "A000D8FFCF200180C9C9C9C90155AAFF1B31B3190ECE808E508D00B72CC9C90E60FF3FF0CD220280"
        + "01AA54FFE5E4E4E4A0C0F7FFBF240382CBC9C9C90155AAFFA088F3FF0F7A4240CBC9C9C90155AAFF");

    private const string Bc7Mip0RgbaSha256 =
        "BA95EC4D4661D52AEAD73A7722CAEA869A79CD6C510BD131867F6DCFB75E6047";

    private const string Bc7Mip1RgbaSha256 =
        "B3BF1998648E35676F1680FF7C367E61B969316F9181C8CD315C64338B4EACA5";

    [Fact]
    public void DecodesBc1Mip0()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red);

        DecodedTexture image = TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture);

        Assert.Equal(4, image.Width);
        Assert.Equal(4, image.Height);
        Assert.Equal(64, image.Rgba.Length);
        for (int i = 0; i < image.Rgba.Length; i += 4)
        {
            Assert.Equal(255, image.Rgba[i]);
            Assert.Equal(0, image.Rgba[i + 1]);
            Assert.Equal(0, image.Rgba[i + 2]);
            Assert.Equal(255, image.Rgba[i + 3]);
        }
    }

    [Fact]
    public void PixelDecodeMatchesByteDecode()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc3RedOpaque, key: 0x001D);

        DecodedTexture image = TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture);
        DecodedTexturePixels pixels = TextureDecoder.DecodeMip0Pixels(
            new MemoryStream(bytes), texture);

        Assert.Equal(image.Mip, pixels.Mip);
        Assert.Equal(image.Width, pixels.Width);
        Assert.Equal(image.Height, pixels.Height);
        byte[] rgba = new byte[pixels.Width * pixels.Height * 4];
        int stride = pixels.Width * 4;
        for (int y = 0; y < pixels.Height; y++)
        {
            pixels.CopyRow(y, rgba.AsSpan(y * stride, stride));
        }

        Assert.Equal(image.Rgba, rgba);
    }

    [Fact]
    public void OpenedHeaderValidationRejectsTruncatedLz4Row()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red, storage: BitmapStorage.Lz4);
        byte[] truncated = bytes[..^4];
        Assert.ThrowsAny<IOException>(() => TextureSource.RequireOpenedHeader(
            new MemoryStream(truncated), texture));
    }

    [Fact]
    public void PixelRowsMatchByteDecodeForLz4Mip()
    {
        (TextureEntry texture, byte[] bytes) = Build(
            [.. Bc1Red, .. Bc1Green], storage: BitmapStorage.Lz4, mips: 2);

        DecodedTexture image = TextureDecoder.DecodeMip(new MemoryStream(bytes), texture, 1);
        DecodedTexturePixels pixels = TextureDecoder.DecodeMipPixels(
            new MemoryStream(bytes), texture, 1);

        byte[] rgba = new byte[pixels.Width * pixels.Height * 4];
        int stride = pixels.Width * 4;
        for (int y = 0; y < pixels.Height; y++)
        {
            pixels.CopyRow(y, rgba.AsSpan(y * stride, stride));
        }

        Assert.Equal(image.Rgba, rgba);
    }

    [Fact]
    public void DecodesBc3Mip0()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc3RedOpaque, key: 0x001D);

        DecodedTexture image = TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture);

        Assert.Equal(4, image.Width);
        Assert.Equal(4, image.Height);
        Assert.Equal(255, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
        Assert.Equal(0, image.Rgba[2]);
        Assert.Equal(255, image.Rgba[3]);
    }

    [Fact]
    public void DecodesLz4()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red, storage: BitmapStorage.Lz4);

        DecodedTexture image = TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture);

        Assert.Equal(255, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
        Assert.Equal(0, image.Rgba[2]);
        Assert.Equal(255, image.Rgba[3]);
    }

    [Fact]
    public void DecodesFirstMipOnly()
    {
        (TextureEntry texture, byte[] bytes) = Build([.. Bc1Red, .. Bc1Green], mips: 2);

        DecodedTexture image = TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture);

        Assert.Equal(255, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
    }

    [Fact]
    public void DecodesSelectedMip()
    {
        (TextureEntry texture, byte[] bytes) = Build(
            [.. Bc1Red, .. Bc1Red, .. Bc1Red, .. Bc1Red, .. Bc1Green],
            width: 8, height: 8, mips: 2);

        DecodedTexture image = TextureDecoder.DecodeMip(new MemoryStream(bytes), texture, 1);

        Assert.Equal(1, image.Mip);
        Assert.Equal(4, image.Width);
        Assert.Equal(4, image.Height);
        Assert.Equal(0, image.Rgba[0]);
        Assert.Equal(255, image.Rgba[1]);
    }

    [Fact]
    public void DecodesSelectedLz4Mip()
    {
        (TextureEntry texture, byte[] bytes) = Build(
            [.. Bc1Red, .. Bc1Red, .. Bc1Red, .. Bc1Red, .. Bc1Green],
            width: 8, height: 8, mips: 2, storage: BitmapStorage.Lz4);

        DecodedTexture image = TextureDecoder.DecodeMip(new MemoryStream(bytes), texture, 1);

        Assert.Equal(1, image.Mip);
        Assert.Equal(4, image.Width);
        Assert.Equal(0, image.Rgba[0]);
        Assert.Equal(255, image.Rgba[1]);
    }

    [Fact]
    public void RejectsMipOutsideChain()
    {
        (TextureEntry texture, byte[] bytes) = Build([.. Bc1Red, .. Bc1Green], mips: 2);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TextureDecoder.DecodeMip(new MemoryStream(bytes), texture, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TextureDecoder.DecodeMip(new MemoryStream(bytes), texture, -1));
    }

    [Fact]
    public void RejectsMipBeyondStoredSize()
    {
        TextureEntry texture = DirectEntry(4, 4, 8, 12, mips: 2);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            TextureDecoder.DecodeMip(new MemoryStream(new byte[0x80]), texture, 1));

        Assert.Contains("chain has 8", error.Message);
    }

    [Fact]
    public void RejectsUnknownCodec()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red, key: 0x001E);

        NotSupportedException error = Assert.Throws<NotSupportedException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("0x1E", error.Message);
    }

    [Fact]
    public void RejectsVolume()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red, key: 0x0013, kind: BitmapKind.Volume);

        NotSupportedException error = Assert.Throws<NotSupportedException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("volume", error.Message);
    }

    [Fact]
    public void RejectsMultipleSurfaces()
    {
        (TextureEntry texture, byte[] bytes) = Build([.. Bc1Red, .. Bc1Red], surfaces: 2);

        NotSupportedException error = Assert.Throws<NotSupportedException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("2 surfaces", error.Message);
    }

    [Fact]
    public void RejectsCube()
    {
        (TextureEntry texture, byte[] bytes) = Build(
            new byte[48], kind: BitmapKind.Cube, surfaces: 6);

        NotSupportedException error = Assert.Throws<NotSupportedException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("cube", error.Message);
    }

    [Fact]
    public void RejectsLz4DecompressedSizeMismatch()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red, storage: BitmapStorage.Lz4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(BitmapHead.HeaderSize), 999);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("decompressed", error.Message);
    }

    [Fact]
    public void RejectsLz4CompressedSizeMismatch()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red, storage: BitmapStorage.Lz4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(BitmapHead.HeaderSize + 4), 999);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("compressed", error.Message);
    }

    [Fact]
    public void RejectsMalformedLz4Block()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red, storage: BitmapStorage.Lz4);
        bytes.AsSpan(BitmapHead.HeaderSize + 8).Fill(0xFF);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("LZ4", error.Message);
    }

    [Fact]
    public void RejectsLz4OutputBeyondBlockBound()
    {
        const uint declared = 516;
        const uint stored = 512;
        const uint compressed = 9;
        byte[] header = BitmapTestData.Header(
            32, 32, 1, stored, 0x001B, storage: BitmapStorage.Lz4, compressed: compressed);
        byte[] bytes = new byte[BitmapHead.HeaderSize + (int)compressed];
        header.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(BitmapHead.HeaderSize), declared);
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(BitmapHead.HeaderSize + 4), compressed);
        BitmapHead head = BitmapHead.Parse(header, "test");
        DpcEntry row = new(
            0x1111, BitmapHead.ClassHash, 0x3333, 0, (uint)bytes.Length, 0, declared, 0, 0);
        TextureEntry texture = new("test.dpc", row, head);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("block bound", error.Message);
        Assert.Contains("516", error.Message);
    }

    [Fact]
    public void RejectsLargeBody()
    {
        TextureEntry texture = DirectEntry(4, 4, 100, (uint)int.MaxValue + 1);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(), texture));

        Assert.Contains("too large", error.Message);
    }

    [Fact]
    public void RejectsBodySizeAboveMeasuredCap()
    {
        const uint cap = 256u * 1024 * 1024;
        TextureEntry texture = DirectEntry(4, 4, 8, cap + 1);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(new byte[0x80]), texture));

        Assert.Contains("texture", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"{cap + 1}", error.Message);
        Assert.Contains($"{cap}", error.Message);
    }

    [Fact]
    public void DecodesBodySizeAtMeasuredCap()
    {
        const uint cap = 256u * 1024 * 1024;
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red);
        TextureEntry atCap = texture with { Head = texture.Head with { BodySize = cap } };

        DecodedTexture image = TextureDecoder.DecodeMip0(new MemoryStream(bytes), atCap);

        Assert.Equal(64, image.Rgba.Length);
    }

    [Fact]
    public void RejectsOversizeDimensions()
    {
        TextureEntry texture = DirectEntry(16384, 16384, 8, 12);

        NotSupportedException error = Assert.Throws<NotSupportedException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(new byte[0x80]), texture));

        Assert.Contains("8192", error.Message);
    }

    [Fact]
    public void ReportsDecodableRows()
    {
        Assert.True(TextureDecoder.CanDecodeMip0(Build(Bc1Red).Texture));
        Assert.True(TextureDecoder.CanDecodeMip0(Build(Bc3RedOpaque, key: 0x001D).Texture));
        Assert.False(TextureDecoder.CanDecodeMip0(
            Build(Bc1Red, key: 0x0013, kind: BitmapKind.Volume).Texture));
        Assert.False(TextureDecoder.CanDecodeMip0(
            Build(new byte[48], kind: BitmapKind.Cube, surfaces: 6).Texture));
        Assert.False(TextureDecoder.CanDecodeMip0(
            Build([.. Bc1Red, .. Bc1Red], surfaces: 2).Texture));
        Assert.False(TextureDecoder.CanDecodeMip0(Build(Bc1Red, key: 0x001E).Texture));
        Assert.False(TextureDecoder.CanDecodeMip0(DirectEntry(16384, 16384, 8, 12)));
    }

    [Fact]
    public void DecodesBc3AlphaRamp()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc3AlphaRamp(), key: 0x001D);

        DecodedTexture image = TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture);

        Assert.Equal(255, image.Rgba[3]);
        Assert.Equal(0, image.Rgba[7]);
        Assert.InRange(image.Rgba[11], 1, 254);
    }

    [Fact]
    public void DecodesBc7Mip0()
    {
        (TextureEntry texture, byte[] bytes) = Build(
            Bc7Chain, key: 0x0023, width: 8, height: 8, mips: 2);

        DecodedTexture image = TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture);

        Assert.Equal(8, image.Width);
        Assert.Equal(8, image.Height);
        Assert.Equal(Bc7Mip0RgbaSha256, Convert.ToHexString(SHA256.HashData(image.Rgba)));
        Assert.Equal(0, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
        Assert.Equal(24, image.Rgba[2]);
        Assert.Equal(255, image.Rgba[3]);
        Assert.Equal(223, image.Rgba[^4]);
        Assert.Equal(224, image.Rgba[^3]);
        Assert.Equal(201, image.Rgba[^2]);
    }

    [Fact]
    public void DecodesBc7WithFlaggedKeyMip0()
    {
        (TextureEntry texture, byte[] bytes) = Build(
            Bc7Chain, key: 0x0223, width: 8, height: 8, mips: 2);

        DecodedTexture image = TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture);

        Assert.Equal(Bc7Mip0RgbaSha256, Convert.ToHexString(SHA256.HashData(image.Rgba)));
    }

    [Fact]
    public void DecodesBc7SecondMipFrom16ByteBlocks()
    {
        (TextureEntry texture, byte[] bytes) = Build(
            Bc7Chain, key: 0x0023, width: 8, height: 8, mips: 2);

        DecodedTexture image = TextureDecoder.DecodeMip(new MemoryStream(bytes), texture, 1);

        Assert.Equal(1, image.Mip);
        Assert.Equal(4, image.Width);
        Assert.Equal(4, image.Height);
        Assert.Equal(Bc7Mip1RgbaSha256, Convert.ToHexString(SHA256.HashData(image.Rgba)));
        Assert.Equal(16, image.Rgba[0]);
        Assert.Equal(16, image.Rgba[1]);
        Assert.Equal(64, image.Rgba[2]);
    }

    [Fact]
    public void SizesBc7MipChainIn16ByteBlocks()
    {
        Assert.Equal(64, TextureFormats.MipBytes(TextureFamily.Block16, 8, 8));
        Assert.Equal(16, TextureFormats.MipBytes(TextureFamily.Block16, 4, 4));
        TextureEntry texture = DirectEntry(8, 8, 79, 83, mips: 2, key: 0x0023);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            TextureDecoder.DecodeMip(new MemoryStream(new byte[0x80]), texture, 1));

        Assert.Contains("needs 80 bytes, chain has 79", error.Message);
    }

    [Fact]
    public void ReportsBc7RowsDecodable()
    {
        Assert.Equal(TextureCodec.Bc7, TextureFormats.FromKey(0x0023).Codec);
        Assert.Equal(TextureCodec.Bc7, TextureFormats.FromKey(0x0223).Codec);
        Assert.Equal("BC7", TextureFormats.FromKey(0x0023).DisplayName);
        Assert.True(TextureDecoder.CanDecodeMip0(
            Build(Bc7Chain, key: 0x0023, width: 8, height: 8, mips: 2).Texture));
        Assert.True(TextureDecoder.CanDecodeMip0(
            Build(Bc7Chain, key: 0x0223, width: 8, height: 8, mips: 2).Texture));
        Assert.False(TextureDecoder.CanDecodeMip0(Build(Bc1Red, key: 0x0022).Texture));
    }

    [Theory]
    [InlineData(0x0020)]
    [InlineData(0x0021)]
    public void KeepsUnverifiedBlockKeysRefused(ushort key)
    {
        // unverified block formats; not decoded as color
        Assert.Equal(TextureCodec.Unknown, TextureFormats.FromKey(key).Codec);
        Assert.False(TextureDecoder.CanDecodeMip0(Build([.. Bc1Red, .. Bc1Red], key: key).Texture));
    }

    [Fact]
    public void RejectsUnknownCodec0x22()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red, key: 0x0022);

        NotSupportedException error = Assert.Throws<NotSupportedException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("0x22", error.Message);
        Assert.Contains("not decoded", error.Message);
    }

    [Fact]
    public void RejectsShortPayload()
    {
        (TextureEntry texture, byte[] bytes) = Build(Bc1Red);
        byte[] truncated = bytes[..(BitmapHead.HeaderSize + 4)];

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            TextureDecoder.DecodeMip0(new MemoryStream(truncated), texture));

        Assert.Contains("outside the", error.Message);
        Assert.Contains($"{truncated.Length}-byte stream", error.Message);
    }

    [Fact]
    public void DecodesMultiMipLz4ChainToIndependentRgbaHashes()
    {
        (TextureEntry texture, byte[] bytes) = Build(
            [.. Bc1Red, .. Bc1Red, .. Bc1Red, .. Bc1Red, .. Bc1Green],
            width: 8, height: 8, mips: 2, storage: BitmapStorage.Lz4);

        DecodedTexture mip0 = TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture);
        DecodedTexture mip1 = TextureDecoder.DecodeMip(new MemoryStream(bytes), texture, 1);

        byte[] expectedMip0 = ExpectedRgba(255, 0, 0, 255, pixels: 64);
        byte[] expectedMip1 = ExpectedRgba(0, 255, 0, 255, pixels: 16);

        Assert.Equal(expectedMip0, mip0.Rgba);
        Assert.Equal(expectedMip1, mip1.Rgba);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(expectedMip0)),
            Convert.ToHexString(SHA256.HashData(mip0.Rgba)));
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(expectedMip1)),
            Convert.ToHexString(SHA256.HashData(mip1.Rgba)));
    }

    [Fact]
    public void RawAndLz4ChainsDecodeToIdenticalRgba()
    {
        byte[] chain = [.. Bc1Red, .. Bc1Red, .. Bc1Red, .. Bc1Red, .. Bc1Green];
        (TextureEntry rawTexture, byte[] rawBytes) = Build(
            chain, width: 8, height: 8, mips: 2);
        (TextureEntry lz4Texture, byte[] lz4Bytes) = Build(
            chain, width: 8, height: 8, mips: 2, storage: BitmapStorage.Lz4);

        Assert.Equal(
            TextureDecoder.DecodeMip0(new MemoryStream(rawBytes), rawTexture).Rgba,
            TextureDecoder.DecodeMip0(new MemoryStream(lz4Bytes), lz4Texture).Rgba);
        Assert.Equal(
            TextureDecoder.DecodeMip(new MemoryStream(rawBytes), rawTexture, 1).Rgba,
            TextureDecoder.DecodeMip(new MemoryStream(lz4Bytes), lz4Texture, 1).Rgba);
    }

    [Fact]
    public void RejectsStoredChainLargerThanDecodedLz4Body()
    {
        byte[] body = Bc1Red;
        byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
        int blockLength = LZ4Codec.Encode(body, block);
        uint compressed = (uint)(blockLength + 8);
        byte[] bytes = new byte[BitmapHead.HeaderSize + compressed];
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(BitmapHead.HeaderSize), (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(BitmapHead.HeaderSize + 4), compressed);
        block.AsSpan(0, blockLength).CopyTo(bytes.AsSpan(BitmapHead.HeaderSize + 8));

        // A constructed entry can bypass BitmapHead.Parse's stored + 4 == body
        // invariant. The 4x4 BC1 mip slice is 8 bytes and fits the claimed
        // 16-byte stored chain; the decoded LZ4 body is only 8 bytes.
        BitmapHead head = new(
            0x1111,
            0x2222,
            BitmapKind.Flat,
            4,
            4,
            1,
            1,
            BitmapStorage.Lz4,
            StoredSize: 16,
            BodySize: (uint)body.Length,
            CompressedSize: compressed,
            LinkSize: BitmapHead.LinkHeaderSize,
            FormatKeyRaw: 0x001B,
            Format: TextureFormats.FromKey(0x001B),
            PayloadOffset: BitmapHead.HeaderSize);
        DpcEntry row = new(
            0x1234567890ABCDEF,
            BitmapHead.ClassHash,
            0x3333,
            0,
            (uint)bytes.Length,
            0,
            (uint)body.Length,
            0,
            0);
        TextureEntry texture = new("stored-chain.dpc", row, head);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => TextureDecoder.DecodeMip0(new MemoryStream(bytes), texture));

        Assert.Contains("stored chain 16 exceeds decoded body 8", error.Message);
        Assert.Contains("stored-chain.dpc 0x1234567890ABCDEF", error.Message);
    }

    private static byte[] ExpectedRgba(byte red, byte green, byte blue, byte alpha, int pixels)
    {
        byte[] rgba = new byte[pixels * 4];
        for (int pixel = 0; pixel < pixels; pixel++)
        {
            rgba[pixel * 4] = red;
            rgba[pixel * 4 + 1] = green;
            rgba[pixel * 4 + 2] = blue;
            rgba[pixel * 4 + 3] = alpha;
        }

        return rgba;
    }

    private static TextureEntry DirectEntry(
        int width, int height, uint stored, uint bodySize, int mips = 1, ushort key = 0x001B)
    {
        BitmapHead head = new(
            0x1111, 0x2222, BitmapKind.Flat, width, height, 1, mips,
            BitmapStorage.Raw, stored, bodySize, 0, 63, key,
            TextureFormats.FromKey(key), BitmapHead.HeaderSize);
        DpcEntry row = new(0x1111, BitmapHead.ClassHash, 0, 0, 0, 0, 0, 0, 0);
        return new TextureEntry("test.dpc", row, head);
    }

    private static byte[] Bc3AlphaRamp()
    {
        byte[] block = new byte[16];
        block[0] = 255;
        block[1] = 0;
        for (int pixel = 0; pixel < 16; pixel++)
        {
            int index = pixel % 8;
            int bit = pixel * 3;
            block[2 + bit / 8] |= (byte)(index << (bit % 8));
            if (bit % 8 > 5)
            {
                block[2 + bit / 8 + 1] |= (byte)(index >> (8 - bit % 8));
            }
        }

        Bc1Red.CopyTo(block, 8);
        return block;
    }

    private static (TextureEntry Texture, byte[] Bytes) Build(
        byte[] chain,
        ushort key = 0x001B,
        BitmapStorage storage = BitmapStorage.Raw,
        BitmapKind kind = BitmapKind.Flat,
        int surfaces = 1,
        int width = 4,
        int height = 4,
        int mips = 1)
    {
        uint stored = (uint)chain.Length;
        uint compSize = 0;
        byte[] bytes;
        if (storage == BitmapStorage.Raw)
        {
            bytes = new byte[BitmapHead.HeaderSize + stored + 4];
            chain.CopyTo(bytes, BitmapHead.HeaderSize);
        }
        else
        {
            byte[] body = new byte[stored + 4];
            chain.CopyTo(body, 0);
            byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
            int blockLength = LZ4Codec.Encode(body, block);
            compSize = (uint)(blockLength + 8);
            bytes = new byte[BitmapHead.HeaderSize + compSize];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(BitmapHead.HeaderSize), (uint)body.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(BitmapHead.HeaderSize + 4), compSize);
            block.AsSpan(0, blockLength).CopyTo(bytes.AsSpan(BitmapHead.HeaderSize + 8));
        }

        byte[] header = BitmapTestData.Header(
            width, height, mips, stored, key,
            kind: kind, storage: storage, surfaces: surfaces, compressed: compSize);
        header.CopyTo(bytes, 0);

        BitmapHead head = BitmapHead.Parse(header, "test");
        DpcEntry row = new(
            0x1111, BitmapHead.ClassHash, 0x3333, 0,
            (uint)bytes.Length, 0, stored + 4, 0, 0);
        return (new TextureEntry("test.dpc", row, head), bytes);
    }
}
