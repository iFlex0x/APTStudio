// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.IO;
using K4os.Compression.LZ4;

namespace AptStudio.Core.Tests.IO;

public sealed class BodyReadTests
{
    private const string Source = "TEST.DPC 0x1234";

    [Fact]
    public void ReadsExactBytesAtOffset()
    {
        byte[] file = [0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x80];
        using MemoryStream stream = new(file);

        byte[] actual = BodyRead.ReadExactlyAt(stream, 2, 4, Source);

        Assert.Equal([0x30, 0x40, 0x50, 0x60], actual);
        Assert.Equal(6L, stream.Position);
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void RejectsShortReadWhenTheStreamShrinksAfterValidation()
    {
        // Validation sees 16 bytes; the stream then yields only 10, like a concurrent truncation.
        using DeclaredLengthStream stream = new(new byte[10], declaredLength: 16);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadExactlyAt(stream, 8, 4, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("short read at 8", error.Message);
    }

    [Fact]
    public void RejectsNegativeOffset()
    {
        using MemoryStream stream = new(new byte[10]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadExactlyAt(stream, -1, 4, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("negative read at -1", error.Message);
    }

    [Fact]
    public void RejectsOneBytePastThePhysicalEnd()
    {
        using MemoryStream stream = new(new byte[10]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadExactlyAt(stream, 8, 3, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("read of 3 bytes at 8 is outside the 10-byte stream", error.Message);
    }

    [Fact]
    public void RejectsOffsetOverflowBeforeAllocation()
    {
        using MemoryStream stream = new(new byte[10]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadExactlyAt(stream, long.MaxValue, 4, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("outside the 10-byte stream", error.Message);
    }

    [Fact]
    public void RejectsHostileCountBeforeAllocationOrRead()
    {
        const int hostileCount = 64 * 1024 * 1024;
        byte[] backing = new byte[64];
        GuardedRowStream stream = new(backing, bodyOffset: 0, compressedSize: backing.Length);
        long before = GC.GetAllocatedBytesForCurrentThread();

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadExactlyAt(stream, 0, hostileCount, Source));

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Contains(Source, error.Message);
        Assert.Contains("outside the 64-byte stream", error.Message);
        Assert.Equal(0, stream.Violations);
        Assert.True(allocated < 1024 * 1024, $"allocated {allocated} bytes");
    }

    [Fact]
    public void RejectsNonSeekableStreamBeforeAllocation()
    {
        using NonSeekableStream stream = new();
        long before = GC.GetAllocatedBytesForCurrentThread();

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadExactlyAt(stream, 0, 1024, Source));

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Contains(Source, error.Message);
        Assert.Contains("not seekable", error.Message);
        Assert.True(allocated < 1024 * 1024, $"allocated {allocated} bytes");
    }

    [Fact]
    public void RejectsNegativeCount()
    {
        using MemoryStream stream = new(new byte[10]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadExactlyAt(stream, 0, -1, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("negative read at 0", error.Message);
    }

    [Fact]
    public void DecodesLz4FrameExactly()
    {
        byte[] body = "fixture shared LZ4 frame"u8.ToArray();
        (byte[] file, uint stored) = Frame(body);
        using MemoryStream stream = new(file);

        byte[] actual = BodyRead.ReadLz4Frame(stream, 0, (uint)body.Length, stored, Source);

        Assert.Equal(body, actual);
        Assert.Equal(file.Length, stream.Position);
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void DecodesFrameAtNonzeroPayloadOffset()
    {
        byte[] body = "fixture offset frame"u8.ToArray();
        (byte[] frame, uint stored) = Frame(body);
        byte[] file = new byte[32 + frame.Length];
        frame.CopyTo(file, 32);
        using MemoryStream stream = new(file);

        byte[] actual = BodyRead.ReadLz4Frame(stream, 32, (uint)body.Length, stored, Source);

        Assert.Equal(body, actual);
        Assert.Equal(file.Length, stream.Position);
    }

    [Fact]
    public void RejectsBlockBeyondPhysicalEnd()
    {
        const int payloadAt = 24;
        const uint stored = 24;
        byte[] file = new byte[payloadAt + 8];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(payloadAt), 64);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(payloadAt + 4), stored);
        using MemoryStream stream = new(file);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadLz4Frame(stream, payloadAt, 64, stored, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains(
            $"read of {stored - 8} bytes at {payloadAt + 8} is outside the {file.Length}-byte stream",
            error.Message);
    }

    [Fact]
    public void RejectsNegativeFrameOffset()
    {
        using MemoryStream stream = new(new byte[16]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadLz4Frame(stream, -1, 0, 8, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("frame offset", error.Message);
    }

    [Fact]
    public void RejectsFrameOffsetOverflow()
    {
        using MemoryStream stream = new(new byte[16]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadLz4Frame(stream, long.MaxValue - 7, 0, 8, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("frame offset", error.Message);
    }

    [Fact]
    public void RejectsTransientBytesAboveCapBeforeAllocation()
    {
        const uint unpacked = 512u * 1024 * 1024 + 1;
        const uint stored = 2_105_384;
        using MemoryStream stream = new();
        long before = GC.GetAllocatedBytesForCurrentThread();

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadLz4Frame(stream, 0, unpacked, stored, Source));

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Contains(Source, error.Message);
        Assert.Contains("transient cap", error.Message);
        Assert.True(allocated < 1024 * 1024, $"allocated {allocated} bytes");
    }

    [Fact]
    public void DecodesZeroLengthBlock()
    {
        byte[] file = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(file, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length);
        using MemoryStream stream = new(file);

        byte[] actual = BodyRead.ReadLz4Frame(stream, 0, 0, (uint)file.Length, Source);

        Assert.Empty(actual);
        Assert.Equal(8L, stream.Position);
    }

    [Fact]
    public void RejectsStoredSizeBelowTheFrame()
    {
        using MemoryStream stream = new(new byte[8]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadLz4Frame(stream, 0, 1, 7, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("stored size 7", error.Message);
        Assert.Contains("below the 8-byte frame", error.Message);
    }

    [Fact]
    public void RejectsDeclaredOutputBeyondBlockBound()
    {
        using MemoryStream stream = new(new byte[16]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadLz4Frame(stream, 0, 1_000_000, 16, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("block bound", error.Message);
        Assert.Contains("1000000", error.Message);
        Assert.Contains("2104", error.Message);
    }

    [Fact]
    public void RejectsInvalidLz4Block()
    {
        byte[] block = new byte[16];
        Array.Fill(block, (byte)0xFF);
        byte[] file = new byte[8 + block.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(file, 64);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length);
        block.CopyTo(file, 8);
        using MemoryStream stream = new(file);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadLz4Frame(stream, 0, 64, (uint)file.Length, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains("LZ4", error.Message);
    }

    [Fact]
    public void RejectsDecodedLengthMismatch()
    {
        byte[] body = "fixture short frame"u8.ToArray();
        (byte[] file, uint stored) = Frame(body);
        using MemoryStream stream = new(file);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BodyRead.ReadLz4Frame(
                stream, 0, (uint)body.Length + 1, stored, Source));

        Assert.Contains(Source, error.Message);
        Assert.Contains($"LZ4 wrote {body.Length}, expected {body.Length + 1}", error.Message);
    }

    private static (byte[] File, uint Stored) Frame(byte[] body)
    {
        byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
        int written = LZ4Codec.Encode(body, block);
        uint stored = (uint)(written + 8);
        byte[] file = new byte[stored];
        BinaryPrimitives.WriteUInt32LittleEndian(file, (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), stored);
        block.AsSpan(0, written).CopyTo(file.AsSpan(8));
        return (file, stored);
    }

    private sealed class NonSeekableStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => 0;

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }
}
