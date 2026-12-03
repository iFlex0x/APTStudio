// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Tests.IO;

internal sealed class RowGuardViolationException : Exception
{
    public RowGuardViolationException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Presents one logical DPC row as a stream. The backing store holds only the
/// row bytes; the logical position starts at the row's physical body offset.
/// Any seek or read outside the half-open row range throws a test-only
/// exception, so a passing reader proves it stayed inside the declared row.
/// </summary>
internal sealed class GuardedRowStream : Stream
{
    private readonly byte[] _backing;
    private readonly long _bodyOffset;
    private readonly long _rowEnd;
    private long _position;

    public GuardedRowStream(byte[] backing, long bodyOffset, long compressedSize)
    {
        ArgumentNullException.ThrowIfNull(backing);
        ArgumentOutOfRangeException.ThrowIfNegative(bodyOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(compressedSize);

        _backing = backing;
        _bodyOffset = bodyOffset;
        _rowEnd = bodyOffset + compressedSize;
    }

    public int Violations { get; private set; }

    public long MaxReadEnd { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _bodyOffset + _backing.Length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_position < _bodyOffset || _position >= _rowEnd)
        {
            throw Violation(
                $"read at {_position} is outside row [{_bodyOffset}, {_rowEnd}).");
        }

        long within = _position - _bodyOffset;
        if (within >= _backing.Length)
        {
            return 0;
        }

        int available = (int)Math.Min(
            buffer.Length,
            Math.Min(_rowEnd - _position, _backing.Length - within));
        if (available == 0)
        {
            return 0;
        }

        _backing.AsSpan((int)within, available).CopyTo(buffer);
        _position += available;
        MaxReadEnd = Math.Max(MaxReadEnd, _position);
        return available;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < _bodyOffset || target > _rowEnd)
        {
            throw Violation(
                $"seek to {target} is outside row [{_bodyOffset}, {_rowEnd}).");
        }

        _position = target;
        return _position;
    }

    public override void SetLength(long value) =>
        throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    private RowGuardViolationException Violation(string message)
    {
        Violations++;
        return new RowGuardViolationException(message);
    }
}
