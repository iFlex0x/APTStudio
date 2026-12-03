// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Tests.IO;

/// <summary>
/// Reports a declared length while serving only a small backing buffer. Reads
/// beyond the backing return zero bytes, so a validated read that outlives its
/// data surfaces as a short read rather than an out-of-range seek.
/// </summary>
internal sealed class DeclaredLengthStream : Stream
{
    private readonly byte[] _content;
    private readonly long _declaredLength;
    private long _position;

    public DeclaredLengthStream(byte[] content, long declaredLength)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfNegative(declaredLength);

        _content = content;
        _declaredLength = declaredLength;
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
        long remaining = _content.Length - _position;
        if (remaining <= 0)
        {
            return 0;
        }

        int taken = (int)Math.Min(buffer.Length, remaining);
        _content.AsSpan((int)_position, taken).CopyTo(buffer);
        _position += taken;
        return taken;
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
