// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AptStudio.Core.Images;

namespace AptStudio.Core.Tests.Images;

public sealed class PngWriterTests
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private const int MaxIdatBytes = 64 * 1024;

    [Fact]
    public void EncodesSignatureAndChunks()
    {
        byte[] png = PngWriter.EncodeRgba([255, 0, 0, 255, 0, 255, 0, 255], 2, 1);

        Assert.Equal(Signature, png[..8]);
        Assert.Equal("IHDR", Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal(13u, ReadBigEndian(png, 8));
        Assert.Equal(2u, ReadBigEndian(png, 16));
        Assert.Equal(1u, ReadBigEndian(png, 20));
        Assert.Equal(8, png[24]);
        Assert.Equal(6, png[25]);
        Assert.Equal("IEND", Encoding.ASCII.GetString(png, png.Length - 8, 4));
    }

    [Fact]
    public void IdatDecompressesToFilteredRows()
    {
        byte[] png = PngWriter.EncodeRgba([255, 0, 0, 255, 0, 255, 0, 255], 2, 1);
        byte[] compressed = ConcatenateIdat(png);

        using var input = new MemoryStream(compressed);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);

        Assert.Equal(new byte[] { 0, 255, 0, 0, 255, 0, 255, 0, 255 }, output.ToArray());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(-1, 1)]
    public void RejectsInvalidDimensions(int width, int height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PngWriter.EncodeRgba([], width, height));
    }

    [Fact]
    public void RejectsWrappedBufferArithmetic()
    {
        // 65536 * 16384 * 4 wraps to 0 in 32-bit arithmetic, which would match an empty buffer.
        ArgumentException error = Assert.Throws<ArgumentException>(
            () => PngWriter.EncodeRgba([], 65536, 16384));

        Assert.Equal("rgba", error.ParamName);
    }

    [Fact]
    public void RejectsMismatchedBuffer()
    {
        Assert.Throws<ArgumentException>(() => PngWriter.EncodeRgba(new byte[3], 1, 1));
    }

    [Fact]
    public void Crc32KnownAnswer()
    {
        Assert.Equal(0xCBF43926u, Crc32.Compute("123456789"u8));
    }

    [Fact]
    public void EmitsBoundedCrcValidIdatChunksForALargeHighEntropyImage()
    {
        const int width = 512;
        const int height = 512;
        byte[] rgba = HighEntropyRgba(width, height);

        byte[] png = PngWriter.EncodeRgba(rgba, width, height);
        List<PngChunk> chunks = ReadChunks(png);
        List<PngChunk> idat = chunks.Where(chunk => chunk.Type == "IDAT").ToList();

        Assert.True(idat.Count > 1, $"expected multiple IDAT chunks, got {idat.Count}.");
        Assert.All(idat, chunk =>
        {
            Assert.InRange(chunk.Data.Length, 1, MaxIdatBytes);
        });

        byte[] filtered = InflateIdat(png);
        Assert.Equal(checked(height * (1 + width * 4)), filtered.Length);
        AssertPixelRoundtrip(filtered, rgba, width, height);
    }

    [Fact]
    public void StreamWriteMatchesEncodeRgba()
    {
        const int width = 128;
        const int height = 96;
        byte[] rgba = HighEntropyRgba(width, height);

        using var output = new MemoryStream();
        PngWriter.WriteRgba(output, rgba, width, height);

        Assert.Equal(PngWriter.EncodeRgba(rgba, width, height), output.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoundTripsPixels(bool highEntropy)
    {
        int width = 256;
        int height = 128;
        byte[] rgba = highEntropy
            ? HighEntropyRgba(width, height)
            : GradientRgba(width, height);

        byte[] png = PngWriter.EncodeRgba(rgba, width, height);

        byte[] filtered = InflateIdat(png);
        Assert.Equal(checked(height * (1 + width * 4)), filtered.Length);
        AssertPixelRoundtrip(filtered, rgba, width, height);
    }

    [Fact]
    public void EncodesOneRowAndSinglePixelImages()
    {
        byte[] single = [10, 20, 30, 40];
        byte[] singlePng = PngWriter.EncodeRgba(single, 1, 1);
        AssertPixelRoundtrip(InflateIdat(singlePng), single, 1, 1);

        const int width = 1024;
        byte[] row = GradientRgba(width, 1);
        byte[] rowPng = PngWriter.EncodeRgba(row, width, 1);
        AssertPixelRoundtrip(InflateIdat(rowPng), row, width, 1);
    }

    [Theory]
    [InlineData(64, 64, false)]
    [InlineData(512, 512, true)]
    public void WriterFailureMidStreamPropagatesWithoutFurtherWrites(
        int width,
        int height,
        bool fillsIdatChunk)
    {
        FailingStream output = new(failAfter: 50);
        byte[] rgba = HighEntropyRgba(width, height);

        IOException error = Assert.Throws<IOException>(
            () => PngWriter.WriteRgba(output, rgba, width, height));

        Assert.Equal("injected output failure", error.Message);
        Assert.Equal(0, output.WritesAfterFailure);

        if (fillsIdatChunk)
        {
            // A full 64 KiB payload reached the output during zlib.Write, so
            // the failure unwinds with zlib still owned (the non-null catch
            // branch) instead of waiting for IdatChunkWriter.Finish. The total
            // IDAT length not being a multiple of 64 KiB rules out the final
            // chunk coincidentally filling the buffer at Finish.
            int idatBytes = ReadChunks(PngWriter.EncodeRgba(rgba, width, height))
                .Where(chunk => chunk.Type == "IDAT")
                .Sum(chunk => chunk.Data.Length);
            Assert.NotEqual(0, idatBytes % (64 * 1024));
            Assert.Equal(64 * 1024, output.LastRequestedLength);
        }
        else
        {
            // The small image's compressed stream fits the buffer and fails
            // from Finish; keep this case as the contrasting control.
            Assert.InRange(output.LastRequestedLength, 1, (64 * 1024) - 1);
        }
    }

    private static void AssertPixelRoundtrip(
        ReadOnlySpan<byte> filtered,
        ReadOnlySpan<byte> rgba,
        int width,
        int height)
    {
        int stride = width * 4;
        Assert.Equal(checked(height * (1 + stride)), filtered.Length);
        for (int y = 0; y < height; y++)
        {
            int row = y * (1 + stride);
            Assert.Equal(0, filtered[row]);
            Assert.True(
                filtered.Slice(row + 1, stride).SequenceEqual(rgba.Slice(y * stride, stride)),
                $"pixel mismatch at row {y}.");
        }
    }

    private static byte[] InflateIdat(byte[] png)
    {
        using var input = new MemoryStream(ConcatenateIdat(png));
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] ConcatenateIdat(byte[] png)
    {
        using var buffer = new MemoryStream();
        foreach (PngChunk chunk in ReadChunks(png))
        {
            if (chunk.Type == "IDAT")
            {
                buffer.Write(chunk.Data);
            }
        }

        Assert.True(buffer.Length > 0, "the PNG has no IDAT data.");
        return buffer.ToArray();
    }

    private static List<PngChunk> ReadChunks(byte[] png)
    {
        Assert.Equal(Signature, png[..8]);
        List<PngChunk> chunks = [];
        int at = Signature.Length;
        while (at < png.Length)
        {
            Assert.True(at + 12 <= png.Length, "truncated chunk header.");
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at, 4));
            Assert.InRange(length, 0, png.Length - at - 12);
            string type = Encoding.ASCII.GetString(png, at + 4, 4);
            byte[] data = png[(at + 8)..(at + 8 + length)];
            uint expected = BinaryPrimitives.ReadUInt32BigEndian(
                png.AsSpan(at + 8 + length, 4));
            Assert.Equal(Crc32.Compute(Encoding.ASCII.GetBytes(type), data), expected);
            chunks.Add(new PngChunk(type, data));
            at += 12 + length;
        }

        Assert.Equal(png.Length, at);
        return chunks;
    }

    private static byte[] HighEntropyRgba(int width, int height)
    {
        byte[] rgba = new byte[checked(width * height * 4)];
        ulong state = 0x9E3779B97F4A7C15;
        for (int index = 0; index < rgba.Length; index++)
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            rgba[index] = (byte)state;
        }

        return rgba;
    }

    private static byte[] GradientRgba(int width, int height)
    {
        byte[] rgba = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = (y * width + x) * 4;
                rgba[at] = (byte)x;
                rgba[at + 1] = (byte)y;
                rgba[at + 2] = (byte)(x ^ y);
                rgba[at + 3] = 255;
            }
        }

        return rgba;
    }

    private static uint ReadBigEndian(byte[] data, int offset) =>
        (uint)(data[offset] << 24 | data[offset + 1] << 16 | data[offset + 2] << 8 | data[offset + 3]);

    private sealed record PngChunk(string Type, byte[] Data);

    private sealed class FailingStream(int failAfter) : Stream
    {
        private int _written;
        private bool _failed;

        public int WritesAfterFailure { get; private set; }

        public int LastRequestedLength { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteCore(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer) => WriteCore(buffer);

        public override void WriteByte(byte value) => WriteCore([value]);

        private void WriteCore(ReadOnlySpan<byte> buffer)
        {
            LastRequestedLength = buffer.Length;
            if (_failed)
            {
                WritesAfterFailure++;
                throw new InvalidOperationException("write after failure");
            }

            int take = Math.Min(buffer.Length, failAfter - _written);
            _written += take;
            if (take < buffer.Length)
            {
                _failed = true;
                throw new IOException("injected output failure");
            }
        }
    }
}
