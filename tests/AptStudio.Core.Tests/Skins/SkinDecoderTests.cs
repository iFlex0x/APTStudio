// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Containers;
using AptStudio.Core.Skins;
using AptStudio.Core.Tests.IO;
using K4os.Compression.LZ4;

namespace AptStudio.Core.Tests.Skins;

public sealed class SkinDecoderTests
{
    private const int BodyOffset = 32;
    private const int LinkBytes = 24;
    private const int PayloadBytes = 86;
    private const int DefaultStored = 40;

    [Fact]
    public void ReadsExactRow()
    {
        byte[] row = BuildRow();
        GuardedRowStream stream = new(row, BodyOffset, (uint)row.Length);

        SkinData skin = SkinDecoder.Read(
            stream, "test.DPC", Row((uint)row.Length), _ => 0);

        Assert.Single(skin.Parts);
        Assert.Equal(0, skin.Parts[0].VertexCount);
        Assert.Equal(BodyOffset + row.Length, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void ReadsLongBodyOffset()
    {
        byte[] row = BuildRow();
        GuardedRowStream stream = new(row, 0x1_0000_0000, (uint)row.Length);

        SkinData skin = SkinDecoder.Read(
            stream,
            "test.DPC",
            Row((uint)row.Length) with { Offset = 0x0800_0000 },
            _ => 0);

        Assert.Single(skin.Parts);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsRowShorterThanHeader()
    {
        byte[] row = BuildRow();
        GuardedRowStream stream = new(row, BodyOffset, 50);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row(50), _ => 0));

        Assert.Contains("row", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsWrappedLinkSize()
    {
        byte[] row = BuildRow(linkSize: 0x8000_0000);
        GuardedRowStream stream = new(row, BodyOffset, (uint)row.Length);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row((uint)row.Length), _ => 0));

        Assert.Contains("row", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    [InlineData(5u)]
    [InlineData(6u)]
    [InlineData(7u)]
    public void RejectsStoredSizeBelowEight(uint stored)
    {
        byte[] full = BuildRow();
        byte[] row = full[..(PayloadBytes + 8)];
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(0x2C), stored);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(PayloadBytes + 4), stored);
        GuardedRowStream stream = new(row, BodyOffset, (uint)row.Length);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row((uint)row.Length), _ => 0));

        Assert.Contains("stored", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsLz4OutputBeyondBlockBound()
    {
        const uint declared = 1_000_000;
        const uint stored = 16;
        byte[] row = new byte[PayloadBytes + (int)stored];
        SkinTestData.Header(0x1234, LinkBytes, declared, stored).CopyTo(row, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(PayloadBytes), declared);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(PayloadBytes + 4), stored);
        GuardedRowStream stream = new(row, BodyOffset, (uint)row.Length);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row((uint)row.Length), _ => 0));

        Assert.Contains("block bound", error.Message);
        Assert.Contains("1000000", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsBodySizeAboveMeasuredCap()
    {
        const uint cap = 32u * 1024 * 1024;
        byte[] row = new byte[PayloadBytes];
        SkinTestData.Header(0x1234, linkSize: LinkBytes, bodySize: cap + 1, storedSize: DefaultStored)
            .CopyTo(row, 0);
        GuardedRowStream stream = new(row, BodyOffset, (uint)row.Length);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row((uint)row.Length), _ => 0));

        Assert.Contains("skin", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"{cap + 1}", error.Message);
        Assert.Contains($"{cap}", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void CapCheckAcceptsBodySizeAtMeasuredCap()
    {
        const uint cap = 32u * 1024 * 1024;
        byte[] row = new byte[PayloadBytes + (int)DefaultStored];
        SkinTestData.Header(0x1234, linkSize: LinkBytes, bodySize: cap, storedSize: DefaultStored)
            .CopyTo(row, 0);
        GuardedRowStream stream = new(row, BodyOffset, (uint)row.Length);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row((uint)row.Length), _ => 0));

        Assert.Contains("LZ4 prefix", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsPayloadPastDeclaredRow()
    {
        byte[] row = BuildRow();
        int total = row.Length;
        GuardedRowStream stream = new(row, BodyOffset, (uint)(total - 1));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row((uint)(total - 1)), _ => 0));

        Assert.Contains($"cannot hold the required {total} bytes", error.Message);
        Assert.Equal(BodyOffset + SkinHead.HeaderSize, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsRowExactlyAtTheHeaderSizeButShortOfTheTotalExtent()
    {
        byte[] row = SkinTestData.Header(
            0x1234, linkSize: LinkBytes, bodySize: 256, storedSize: 128);
        GuardedRowStream stream = new(row, BodyOffset, SkinHead.HeaderSize);
        int required = SkinHead.HeaderSize + LinkBytes + 11 + 128;

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(
                stream, "test.DPC", Row(SkinHead.HeaderSize), _ => 0));

        Assert.Contains($"cannot hold the required {required} bytes", error.Message);
        Assert.Equal(BodyOffset + SkinHead.HeaderSize, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void AcceptsVersion3ExactTotalExtent()
    {
        byte[] row = BuildRow(version: 3);
        GuardedRowStream stream = new(row, BodyOffset, (uint)row.Length);

        SkinData skin = SkinDecoder.Read(
            stream, "test.DPC", Row((uint)row.Length), _ => 0);

        Assert.Single(skin.Parts);
        Assert.Equal(3, skin.Head.Version);
        Assert.Equal(BodyOffset + row.Length, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsVersion3RowOneByteShortOfTheTotalExtent()
    {
        byte[] row = BuildRow(version: 3);
        int total = row.Length;
        GuardedRowStream stream = new(row, BodyOffset, (uint)(total - 1));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row((uint)(total - 1)), _ => 0));

        Assert.Contains($"cannot hold the required {total} bytes", error.Message);
        Assert.Equal(BodyOffset + SkinHead.HeaderSize, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsHugeBodyOffsetBeforeHeaderRead()
    {
        byte[] backing = new byte[128];
        GuardedRowStream stream = new(backing, 0, 51);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(
                stream,
                "test.DPC",
                Row(51) with { Offset = uint.MaxValue },
                _ => 0));

        Assert.Contains("outside the", error.Message);
        Assert.Contains("137438953440", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsShortReadOfTheLz4PrefixInsideADeclaredRow()
    {
        byte[] row = BuildRow();
        int payloadAt = BodyOffset + PayloadBytes;
        byte[] content = new byte[payloadAt + 7];
        row.AsSpan(0, PayloadBytes + 7).CopyTo(content.AsSpan(BodyOffset));
        using DeclaredLengthStream stream = new(content, BodyOffset + row.Length);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row((uint)row.Length), _ => 0));

        Assert.Contains($"short read at {payloadAt}", error.Message);
        Assert.True(stream.MaxReadRequest >= 8, $"max request {stream.MaxReadRequest}");
    }

    [Fact]
    public void AcceptsRowWithTrailingBytesBeyondTheTotalExtent()
    {
        byte[] row = BuildRow();
        int total = row.Length;
        byte[] backing = new byte[total + 16];
        row.CopyTo(backing, 0);
        Array.Fill(backing, (byte)0xAA, total, 16);
        GuardedRowStream stream = new(backing, BodyOffset, (uint)(total + 16));

        SkinData skin = SkinDecoder.Read(
            stream, "test.DPC", Row((uint)(total + 16)), _ => 0);

        Assert.Single(skin.Parts);
        Assert.Equal(BodyOffset + total, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsPayloadPastStream()
    {
        byte[] row = BuildRow();
        byte[] file = new byte[BodyOffset + row.Length - 6];
        row.AsSpan(0, row.Length - 6).CopyTo(file.AsSpan(BodyOffset));
        MemoryStream stream = new(file, writable: false);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(stream, "test.DPC", Row((uint)row.Length), _ => 0));

        Assert.Contains("stream", error.Message);
    }

    [Fact]
    public void GuardCrossRowRead()
    {
        byte[] row = BuildRow(storedSize: 41);
        byte[] poisoned = new byte[row.Length];
        Array.Fill(poisoned, (byte)0xAA);
        byte[] backing = [.. row, .. poisoned];
        GuardedRowStream stream = new(backing, BodyOffset, row.Length - 1);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDecoder.Read(
                stream, "test.DPC", Row((uint)(row.Length - 1)), _ => 0));

        Assert.Contains("row", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    private static DpcEntry Row(uint compressedSize, ulong name = 0x1234) =>
        new(name, SkinHead.SkinClass, name, 1, compressedSize, 0, 0, 0, 0);

    private static byte[] BuildRow(
        uint storedSize = DefaultStored,
        uint linkSize = LinkBytes,
        ulong name = 0x1234,
        ushort version = 11)
    {
        byte[] body =
        [
            .. SkinTestData.Body(
                new TestPart(0, 0, 0, Array.Empty<ulong>(), Array.Empty<byte>())),
            0x40,
            0x51,
            0x62,
        ];
        byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
        int written = LZ4Codec.Encode(body, block);
        if (written + 8 > storedSize)
        {
            throw new InvalidOperationException(
                $"skin fixture compresses to {written} bytes, stored {storedSize} is too small.");
        }

        int extra = version == 3 ? 3 : 11;
        long payloadOffset = SkinHead.HeaderSize + (long)linkSize + extra;
        int defaultPayloadAt = SkinHead.HeaderSize + LinkBytes + extra;
        int payloadAt = payloadOffset <= int.MaxValue ? (int)payloadOffset : defaultPayloadAt;
        byte[] row = new byte[payloadAt + (int)storedSize];
        byte[] header = SkinTestData.Header(
            name,
            linkSize: linkSize,
            bodySize: (uint)body.Length,
            storedSize: storedSize,
            version: version);
        header.CopyTo(row, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(payloadAt), (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(payloadAt + 4), storedSize);
        block.AsSpan(0, written).CopyTo(row.AsSpan(payloadAt + 8));
        return row;
    }
}
