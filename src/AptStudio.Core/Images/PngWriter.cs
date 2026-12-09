// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.IO.Compression;

namespace AptStudio.Core.Images;

public static class PngWriter
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    // IDAT payloads are bounded so a stream destination never needs the whole
    // compressed image at once. The zlib stream itself is continuous across
    // chunks; only the chunk framing and CRC are per chunk.
    private const int MaxIdatChunkBytes = 64 * 1024;

    private const string CleanupFailureKey = "PngWriterCleanup";

    public static byte[] EncodeRgba(ReadOnlySpan<byte> rgba, int width, int height)
    {
        using var output = new MemoryStream();
        WriteRgba(output, rgba, width, height);
        return output.ToArray();
    }

    public static void WriteRgba(Stream output, ReadOnlySpan<byte> rgba, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        if (rgba.Length % 4 != 0 || rgba.Length / 4 != (long)width * height)
        {
            throw new ArgumentException("RGBA buffer length does not match the image size.", nameof(rgba));
        }

        WriteCore(output, width, height, channels: 4, colorType: 6, bitDepth: 8, rgba, copyRow: null);
    }

    /// <summary>
    /// Writes a single-channel 8-bit grayscale PNG for BC4 scalar textures.
    /// R16 uses the 16-bit overload to preserve its stored samples.
    /// </summary>
    public static byte[] EncodeGray(ReadOnlySpan<byte> gray, int width, int height)
    {
        using var output = new MemoryStream();
        WriteGray(output, gray, width, height);
        return output.ToArray();
    }

    public static void WriteGray(Stream output, ReadOnlySpan<byte> gray, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        if (gray.Length != (long)width * height)
        {
            throw new ArgumentException("Gray buffer length does not match the image size.", nameof(gray));
        }

        WriteCore(output, width, height, channels: 1, colorType: 0, bitDepth: 8, gray, copyRow: null);
    }

    /// <summary>
    /// Writes 16-bit grayscale samples in PNG's big-endian sample order.
    /// </summary>
    public static byte[] EncodeGray16(ReadOnlySpan<byte> gray16, int width, int height)
    {
        using var output = new MemoryStream();
        WriteGray16(output, gray16, width, height);
        return output.ToArray();
    }

    public static void WriteGray16(Stream output, ReadOnlySpan<byte> gray16, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        if (gray16.Length != (long)width * height * 2)
        {
            throw new ArgumentException("Gray16 buffer length does not match the image size.", nameof(gray16));
        }

        WriteCore(output, width, height, channels: 2, colorType: 0, bitDepth: 16, gray16, copyRow: null);
    }

    internal delegate void RowWriter(int row, Span<byte> destination);

    /// <summary>
    /// Streams a PNG from a row callback so the caller never needs a contiguous image-sized RGBA
    /// buffer. The callback fills exactly <c>width * 4</c> bytes for each row.
    /// </summary>
    internal static void WriteRgbaRows(Stream output, int width, int height, RowWriter copyRow)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(copyRow);
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        WriteCore(output, width, height, channels: 4, colorType: 6, bitDepth: 8, default, copyRow);
    }

    private static void WriteCore(
        Stream output,
        int width,
        int height,
        int channels,
        byte colorType,
        int bitDepth,
        ReadOnlySpan<byte> pixels,
        RowWriter? copyRow)
    {
        byte[] row = copyRow is null ? Array.Empty<byte>() : new byte[width * channels];
        output.Write(Signature);

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..8], height);
        header[8] = (byte)bitDepth;
        header[9] = colorType;
        header[10] = 0;
        header[11] = 0;
        header[12] = 0;
        WriteChunk(output, "IHDR"u8, header);

        IdatChunkWriter idat = new(output);
        ZLibStream? zlib = null;
        try
        {
            zlib = new ZLibStream(idat, CompressionLevel.Optimal, leaveOpen: true);
            int stride = width * channels;
            for (int y = 0; y < height; y++)
            {
                zlib.WriteByte(0);
                if (copyRow is null)
                {
                    zlib.Write(pixels.Slice(y * stride, stride));
                }
                else
                {
                    copyRow(y, row);
                    zlib.Write(row);
                }
            }

            // Disposing the zlib stream writes the Adler-32 trailer before the
            // final partial IDAT chunk is emitted.
            zlib.Dispose();
            zlib = null;
            idat.Finish();
        }
        catch (Exception primary)
        {
            // Stop the chunk writer before zlib cleanup so a failing destination
            // cannot receive more bytes after the primary failure.
            idat.Abandon();
            if (zlib is not null)
            {
                try
                {
                    zlib.Dispose();
                }
                catch (Exception cleanupFailure)
                {
                    primary.Data[CleanupFailureKey] = cleanupFailure;
                }
            }

            throw;
        }

        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
        output.Write(buffer);
        output.Write(type);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(buffer, Crc32.Compute(type, data));
        output.Write(buffer);
    }

    private sealed class IdatChunkWriter : Stream
    {
        private readonly Stream _output;
        private readonly byte[] _buffer = new byte[MaxIdatChunkBytes];
        private int _count;
        private bool _finished;
        private bool _abandoned;

        public IdatChunkWriter(Stream output) => _output = output;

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
            // The buffer is bounded and Finish emits the final chunk. The zlib
            // stream does not call this during normal writes.
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_abandoned)
            {
                return;
            }

            while (!buffer.IsEmpty)
            {
                int take = Math.Min(buffer.Length, _buffer.Length - _count);
                buffer[..take].CopyTo(_buffer.AsSpan(_count));
                _count += take;
                buffer = buffer[take..];
                if (_count == _buffer.Length)
                {
                    EmitChunk();
                }
            }
        }

        public override void WriteByte(byte value)
        {
            if (_abandoned)
            {
                return;
            }

            _buffer[_count++] = value;
            if (_count == _buffer.Length)
            {
                EmitChunk();
            }
        }

        public void Finish()
        {
            if (_abandoned || _finished)
            {
                return;
            }

            _finished = true;
            if (_count > 0)
            {
                EmitChunk();
            }
        }

        public void Abandon()
        {
            _abandoned = true;
            _count = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Abandon();
            }

            base.Dispose(disposing);
        }

        private void EmitChunk()
        {
            WriteChunk(_output, "IDAT"u8, _buffer.AsSpan(0, _count));
            _count = 0;
        }
    }
}
