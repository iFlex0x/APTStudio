// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Animations;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;
using AptStudio.Core.Tests.IO;
using K4os.Compression.LZ4;

namespace AptStudio.Core.Tests.Animations;

public sealed class AnimationDecoderTests
{
    private const int BodyOffset = 32;
    private const int LinkBytes = 26;
    private const int PayloadBytes = 88;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsExactRows(bool lz4)
    {
        byte[] row = BuildRow(lz4);
        GuardedRowStream stream = new(row, BodyOffset, (uint)row.Length);

        AnimationData data = AnimationDecoder.Read(
            stream, "test.DPC", Row((uint)row.Length));

        Assert.Equal(AnimationEncoding.Packed, data.Encoding);
        Assert.Equal(BodyOffset + row.Length, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsRowShorterThanHeader()
    {
        byte[] row = BuildRow(lz4: false);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(RowStream(row), "test.DPC", Row(8)));

        Assert.Contains("row", error.Message);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(AnimationHead.HeaderSize - 1)]
    public void RejectsRowsBelowTheHeaderBoundary(uint rowSize)
    {
        byte[] row = BuildRow(lz4: false);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(RowStream(row), "test.DPC", Row(rowSize)));

        Assert.Contains("row", error.Message);
    }

    [Fact]
    public void RejectsNonAnimationRowClassBeforeHeaderRead()
    {
        const ulong otherClass = 0x7703A856BA5776DD;
        byte[] row = BuildRow(lz4: false, classHash: otherClass);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                RowStream(row), "test.DPC", Row((uint)row.Length, classHash: otherClass)));

        Assert.Contains("class is not Animation_Z", error.Message);
    }

    [Fact]
    public void RejectsBodyNameThatDiffersFromTheRowName()
    {
        byte[] row = BuildRow(lz4: false, name: 0x9999);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(RowStream(row), "test.DPC", Row((uint)row.Length)));

        Assert.Contains("body name 0x0000000000009999", error.Message);
        Assert.Contains("row name 0x0000000000001234", error.Message);
    }

    [Fact]
    public void RejectsLz4PrefixThatDiffersFromTheHeader()
    {
        byte[] row = BuildRow(lz4: true);
        uint declared = BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(PayloadBytes));
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(PayloadBytes), declared + 1);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                RowStream(row), "test.DPC", Row((uint)row.Length)));

        Assert.Contains("LZ4 prefix", error.Message);
        Assert.Contains($"{declared + 1}", error.Message);
    }

    [Fact]
    public void RejectsWrappedLink()
    {
        byte[] row = BuildRow(lz4: false, linkSize: 0x8000_0000);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                RowStream(row), "test.DPC", Row((uint)row.Length)));

        Assert.Contains("row", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsPayloadPastRow(bool lz4)
    {
        byte[] row = BuildRow(lz4);
        int total = row.Length;
        GuardedRowStream stream = new(row, BodyOffset, (uint)(total - 1));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                stream, "test.DPC", Row((uint)(total - 1))));

        Assert.Contains($"cannot hold the required {total} bytes", error.Message);
        Assert.Equal(BodyOffset + AnimationHead.HeaderSize, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsRowExactlyAtTheHeaderSizeButShortOfTheTotalExtent()
    {
        byte[] row = AnimationTestData.Header(
            0x1234, linkSize: LinkBytes, extra: 11, bodySize: 128, storedSize: 0, storage: 0);
        GuardedRowStream stream = new(row, BodyOffset, AnimationHead.HeaderSize);
        int required = AnimationHead.HeaderSize + LinkBytes + 11 + 128;

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                stream, "test.DPC", Row(AnimationHead.HeaderSize)));

        Assert.Contains($"cannot hold the required {required} bytes", error.Message);
        Assert.Equal(BodyOffset + AnimationHead.HeaderSize, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsShortReadOfTheRawPayloadInsideADeclaredRow()
    {
        byte[] row = BuildRow(lz4: false);
        int bodySize = AnimationTestData.PackedBody().Length;
        byte[] content = new byte[BodyOffset + row.Length - 5];
        row.AsSpan(0, row.Length - 5).CopyTo(content.AsSpan(BodyOffset));
        using DeclaredLengthStream stream = new(content, BodyOffset + row.Length);
        int payloadAt = BodyOffset + PayloadBytes;

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(stream, "test.DPC", Row((uint)row.Length)));

        Assert.Contains($"short read at {payloadAt}", error.Message);
        Assert.Equal(bodySize, stream.MaxReadRequest);
    }

    [Fact]
    public void RejectsShortReadOfTheLinkBlockInsideADeclaredRow()
    {
        byte[] row = BuildRow(lz4: false);
        byte[] header = row[..AnimationHead.HeaderSize];
        byte[] body = row[PayloadBytes..];
        int payloadAt = BodyOffset + PayloadBytes;
        using SegmentedRowStream stream = new(
            BodyOffset + row.Length,
            (BodyOffset, header),
            (payloadAt, body));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(stream, "test.DPC", Row((uint)row.Length)));

        Assert.Contains(
            $"short read at {BodyOffset + AnimationHead.HeaderSize}", error.Message);
    }

    [Fact]
    public void ReadsRawRowAtBodyOffsetAboveInt32()
    {
        byte[] row = BuildRow(lz4: false);
        GuardedRowStream stream = new(row, 0x1_0000_0000, (uint)row.Length);

        AnimationData data = AnimationDecoder.Read(
            stream,
            "test.DPC",
            Row((uint)row.Length) with { Offset = 0x0800_0000 });

        Assert.Equal(AnimationEncoding.Packed, data.Encoding);
        Assert.Equal(0x1_0000_0000 + row.Length, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsHugeBodyOffsetBeforeHeaderRead()
    {
        byte[] backing = new byte[128];
        GuardedRowStream stream = new(backing, 0, 51);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                stream,
                "test.DPC",
                Row(51) with { Offset = uint.MaxValue }));

        Assert.Contains("outside the", error.Message);
        Assert.Contains("137438953440", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void AcceptsMaximumExtraSizeInTheRowExtent()
    {
        const ushort extra = 15;
        byte[] row = new byte[AnimationHead.HeaderSize + LinkBytes + extra + 128];
        AnimationTestData.Header(
            0x1234,
            linkSize: LinkBytes,
            extra: extra,
            bodySize: 128,
            storedSize: 0,
            storage: 0).CopyTo(row, 0);
        AnimationTestData.LinkBlock(1f).CopyTo(row, AnimationHead.HeaderSize);
        GuardedRowStream stream = new(row, BodyOffset, (uint)row.Length);

        AnimationData data = AnimationDecoder.Read(
            stream, "test.DPC", Row((uint)row.Length));

        Assert.Equal(extra, data.Head.ExtraSize);
        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(BodyOffset + row.Length, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void AcceptsRowWithTrailingBytesBeyondTheTotalExtent()
    {
        byte[] row = BuildRow(lz4: false);
        int total = row.Length;
        byte[] backing = new byte[total + 16];
        row.CopyTo(backing, 0);
        Array.Fill(backing, (byte)0xAA, total, 16);
        GuardedRowStream stream = new(backing, BodyOffset, (uint)(total + 16));

        AnimationData data = AnimationDecoder.Read(
            stream, "test.DPC", Row((uint)(total + 16)));

        Assert.Equal(AnimationEncoding.Packed, data.Encoding);
        Assert.Equal(BodyOffset + total, stream.MaxReadEnd);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void GuardCrossRowRead()
    {
        byte[] row = BuildRow(lz4: true);
        byte[] poisoned = new byte[row.Length];
        Array.Fill(poisoned, (byte)0xAA);
        byte[] backing = [.. row, .. poisoned];
        GuardedRowStream stream = new(backing, BodyOffset, PayloadBytes + 8);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                stream, "test.DPC", Row(PayloadBytes + 8)));

        Assert.Contains("row", error.Message);
        Assert.Equal(0, stream.Violations);
    }

    [Fact]
    public void RejectsLz4OutputBeyondBlockBound()
    {
        const uint declared = 1_000_000;
        const uint stored = 16;
        byte[] row = new byte[PayloadBytes + (int)stored];
        AnimationTestData.Header(
            0x1234,
            linkSize: LinkBytes,
            extra: 11,
            bodySize: declared,
            storedSize: stored).CopyTo(row, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(PayloadBytes), declared);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(PayloadBytes + 4), stored);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                RowStream(row), "test.DPC", Row((uint)row.Length)));

        Assert.Contains("block bound", error.Message);
        Assert.Contains("1000000", error.Message);
    }

    [Fact]
    public void RejectsBodySizeAboveMeasuredCap()
    {
        const uint cap = 32u * 1024 * 1024;
        byte[] row = new byte[PayloadBytes];
        AnimationTestData.Header(
            0x1234, linkSize: LinkBytes, extra: 11, bodySize: cap + 1, storedSize: 0, storage: 0)
            .CopyTo(row, 0);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                RowStream(row), "test.DPC", Row((uint)row.Length)));

        Assert.Contains("animation", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"{cap + 1}", error.Message);
        Assert.Contains($"{cap}", error.Message);
    }

    [Fact]
    public void CapCheckAcceptsBodySizeAtMeasuredCap()
    {
        const uint cap = 32u * 1024 * 1024;
        byte[] row = new byte[PayloadBytes];
        AnimationTestData.Header(
            0x1234, linkSize: LinkBytes, extra: 11, bodySize: cap, storedSize: 0, storage: 0)
            .CopyTo(row, 0);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(
                RowStream(row), "test.DPC", Row((uint)row.Length)));

        Assert.Contains("cannot hold", error.Message);
    }

    [Fact]
    public void RejectsLinkSizeAboveMeasuredLinkCapBeforeAllocation()
    {
        const uint linkSize = ResourceLimits.AnimationLinkBytes + 1u;
        const uint bodySize = 4;
        const uint payloadAt = (uint)AnimationHead.HeaderSize + linkSize + 11u;
        const uint total = payloadAt + bodySize;
        byte[] header = AnimationTestData.Header(
            0x1234, linkSize: linkSize, extra: 11, bodySize: bodySize, storedSize: 0, storage: 0);
        byte[] body = [0x11, 0x22, 0x33, 0x44];
        using SegmentedRowStream stream = new(
            BodyOffset + total,
            ((long)BodyOffset, header),
            (BodyOffset + (long)payloadAt, body));
        long before = GC.GetAllocatedBytesForCurrentThread();

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(stream, "test.DPC", Row(total)));

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Contains("animation link block", error.Message);
        Assert.Contains($"{linkSize}", error.Message);
        Assert.Contains($"{ResourceLimits.AnimationLinkBytes}", error.Message);
        Assert.True(allocated < 1024 * 1024, $"allocated {allocated} bytes");

        // ReadExactlyAt allocates before it calls Read; if the link request was
        // never made, the over-cap link allocation was never made either.
        Assert.True(
            stream.MaxReadRequest < linkSize,
            $"the link read request {stream.MaxReadRequest} was reached");
    }

    [Fact]
    public void CapCheckAcceptsLinkSizeAtMeasuredLinkCap()
    {
        const uint linkSize = ResourceLimits.AnimationLinkBytes;
        const uint bodySize = 4;
        const uint payloadAt = (uint)AnimationHead.HeaderSize + linkSize + 11u;
        const uint total = payloadAt + bodySize;
        int rowLength = BodyOffset + (int)total;
        byte[] content = new byte[rowLength];
        AnimationTestData.Header(
            0x1234, linkSize: linkSize, extra: 11, bodySize: bodySize, storedSize: 0, storage: 0)
            .CopyTo(content, BodyOffset);
        int bodyAt = BodyOffset + (int)payloadAt;
        content[bodyAt] = 0x11;
        content[bodyAt + 1] = 0x22;
        content[bodyAt + 2] = 0x33;
        content[bodyAt + 3] = 0x44;
        using DeclaredLengthStream stream = new(content, rowLength);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(stream, "test.DPC", Row(total)));

        Assert.DoesNotContain("cap", error.Message);
        Assert.DoesNotContain("short read", error.Message);
        Assert.Contains("need 14", error.Message);
        Assert.True(
            stream.MaxReadRequest >= (int)linkSize,
            $"the link read request {stream.MaxReadRequest} was below {linkSize}");
    }

    [Fact]
    public void RejectsBodySizeAboveIntMaxBeforeAllocation()
    {
        const uint bodySize = 0x8000_0000;
        const uint linkSize = LinkBytes;
        byte[] header = AnimationTestData.Header(
            0x1234,
            linkSize: linkSize,
            extra: 11,
            bodySize: bodySize,
            storedSize: 0,
            storage: 0);
        long total = AnimationHead.HeaderSize + linkSize + 11L + bodySize;
        byte[] content = new byte[BodyOffset + header.Length];
        header.CopyTo(content, BodyOffset);
        using DeclaredLengthStream stream = new(content, BodyOffset + total);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(stream, "test.DPC", Row((uint)total)));

        Assert.Contains($"body size {bodySize} is too large", error.Message);
    }

    [Fact]
    public void RejectsLinkSizeAboveIntMaxBeforeAllocation()
    {
        const uint linkSize = 0x8000_0000;
        const uint bodySize = 4;
        byte[] header = AnimationTestData.Header(
            0x1234,
            linkSize: linkSize,
            extra: 11,
            bodySize: bodySize,
            storedSize: 0,
            storage: 0);
        long total = AnimationHead.HeaderSize + linkSize + 11L + bodySize;
        byte[] content = new byte[BodyOffset + header.Length];
        header.CopyTo(content, BodyOffset);
        using DeclaredLengthStream stream = new(content, BodyOffset + total);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationDecoder.Read(stream, "test.DPC", Row((uint)total)));

        Assert.Contains($"link block {linkSize} is too large", error.Message);
    }

    [Fact]
    public void StoredSizeEightRejected()
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationHead.Parse(
                AnimationTestData.Header(1, storage: 2, storedSize: 8), "test"));

        Assert.Contains("stored size 8", error.Message);
    }

    private static DpcEntry Row(
        uint compressedSize,
        ulong name = 0x1234,
        ulong classHash = AnimationHead.AnimationClass) =>
        new(name, classHash, name, 1, compressedSize, 0, 0, 0, 0);

    private static MemoryStream RowStream(byte[] row)
    {
        byte[] file = new byte[BodyOffset + row.Length];
        row.CopyTo(file, BodyOffset);
        return new MemoryStream(file, writable: false);
    }

    /// <summary>
    /// Reports a declared length but serves only explicit segments. Reads that
    /// do not exactly match a segment return zero bytes, so a read that reaches
    /// the unbacked link region becomes a short read.
    /// </summary>
    private sealed class SegmentedRowStream : Stream
    {
        private readonly long _declaredLength;
        private readonly (long Start, byte[] Bytes)[] _segments;
        private long _position;

        public SegmentedRowStream(long declaredLength, params (long Start, byte[] Bytes)[] segments)
        {
            _declaredLength = declaredLength;
            _segments = segments;
        }

        public int MaxReadRequest { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => _declaredLength;

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            MaxReadRequest = Math.Max(MaxReadRequest, buffer.Length);
            foreach ((long start, byte[] bytes) in _segments)
            {
                if (_position == start && buffer.Length == bytes.Length)
                {
                    bytes.AsSpan().CopyTo(buffer);
                    _position += buffer.Length;
                    return buffer.Length;
                }
            }

            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _declaredLength + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            _position = target;
            return _position;
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private static byte[] BuildRow(
        bool lz4,
        uint linkSize = LinkBytes,
        ulong name = 0x1234,
        ulong classHash = AnimationHead.AnimationClass)
    {
        byte[] body = AnimationTestData.PackedBody();
        byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
        int written = LZ4Codec.Encode(body, block);
        uint stored = (uint)(written + 8);
        int length = PayloadBytes + (lz4 ? (int)stored : body.Length);
        byte[] row = new byte[length];
        byte[] header = AnimationTestData.Header(
            name,
            linkSize: linkSize,
            extra: 11,
            bodySize: (uint)body.Length,
            storedSize: lz4 ? stored : 0,
            classHash: classHash,
            storage: lz4 ? (byte)2 : (byte)0);
        header.CopyTo(row, 0);
        AnimationTestData.LinkBlock(1f).CopyTo(row, 0x33);
        if (lz4)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(PayloadBytes), (uint)body.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(PayloadBytes + 4), stored);
            block.AsSpan(0, written).CopyTo(row.AsSpan(PayloadBytes + 8));
        }
        else
        {
            body.CopyTo(row, PayloadBytes);
        }

        return row;
    }
}
