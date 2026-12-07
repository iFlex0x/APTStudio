// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using K4os.Compression.LZ4;

namespace AptStudio.Core.IO;

/// <summary>
/// Shared read protocol for resource bodies. Callers validate the row or
/// object extent and the format-specific header/frame identity first.
/// <see cref="ReadExactlyAt"/> validates the physical extent and seekability
/// before allocating, then seeks and reads the full count;
/// <see cref="ReadLz4Frame"/> decodes the block after an 8-byte frame whose
/// sizes the caller already matched and applies the measured transient cap.
/// Neither helper disposes the stream.
/// </summary>
internal static class BodyRead
{
    public static byte[] ReadExactlyAt(
        Stream stream,
        long offset,
        int count,
        string source,
        CancellationToken cancellationToken = default)
    {
        ValidateExtent(stream, offset, count, source, cancellationToken);
        byte[] buffer = new byte[count];
        ReadValidated(stream, offset, buffer, source, cancellationToken);
        return buffer;
    }

    /// <summary>
    /// Fills an existing buffer from one validated physical extent without
    /// allocating the extent. Used by bounded streaming comparisons.
    /// </summary>
    public static void ReadExactlyAt(
        Stream stream,
        long offset,
        Span<byte> target,
        string source,
        CancellationToken cancellationToken = default)
    {
        ValidateExtent(stream, offset, target.Length, source, cancellationToken);
        ReadValidated(stream, offset, target, source, cancellationToken);
    }

    private static void ValidateExtent(
        Stream stream,
        long offset,
        int count,
        string source,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        if (offset < 0 || count < 0)
        {
            throw new InvalidDataException(
                $"{source}: negative read at {offset} count {count}.");
        }

        if (!stream.CanSeek)
        {
            throw new InvalidDataException(
                $"{source}: stream is not seekable; cannot read {count} bytes at {offset}.");
        }

        // Validate the physical extent before allocating. Subtraction avoids the
        // offset + count overflow that a hostile header can otherwise trigger.
        long length = stream.Length;
        if (offset > length || count > length - offset)
        {
            throw new InvalidDataException(
                $"{source}: read of {count} bytes at {offset} is outside the {length}-byte stream.");
        }
    }

    private static void ReadValidated(
        Stream stream,
        long offset,
        Span<byte> target,
        string source,
        CancellationToken cancellationToken)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        int read = 0;
        while (read < target.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int n = stream.Read(target[read..]);
            if (n == 0)
            {
                // The length check above can still lose a race with a concurrent
                // truncation, so keep the short-read diagnostic.
                throw new InvalidDataException($"{source}: short read at {offset}.");
            }

            read += n;
        }
    }

    public static byte[] ReadLz4Frame(
        Stream stream,
        long payloadAt,
        uint unpacked,
        uint stored,
        string source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        if (payloadAt < 0 || payloadAt > long.MaxValue - 8)
        {
            throw new InvalidDataException(
                $"{source}: LZ4 frame offset {payloadAt} is outside the addressable range.");
        }

        Lz4Block.Validate(unpacked, stored, source);
        long blockBytes = (long)stored - 8;
        if ((long)unpacked + blockBytes > ResourceLimits.MaxLz4TransientBytes)
        {
            throw new InvalidDataException(
                $"{source}: LZ4 declared output {unpacked} plus {blockBytes} stored bytes "
                + $"exceeds the {ResourceLimits.MaxLz4TransientBytes}-byte transient cap.");
        }

        byte[] block = ReadExactlyAt(
            stream, payloadAt + 8, (int)blockBytes, source, cancellationToken);
        byte[] body = new byte[unpacked];
        int written;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            written = LZ4Codec.Decode(block, body);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException($"{source}: LZ4 block is invalid.", ex);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (written != body.Length)
        {
            throw new InvalidDataException(
                $"{source}: LZ4 wrote {written}, expected {body.Length}.");
        }

        return body;
    }
}
