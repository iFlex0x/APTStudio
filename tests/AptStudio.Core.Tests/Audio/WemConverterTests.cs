// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Audio;

namespace AptStudio.Core.Tests.Audio;

public sealed class WemConverterTests
{
    private const string Source = "test.DPC 0x1234";

    [Fact]
    public void ReadWemReturnsExactExtent()
    {
        byte[] payload = [0, 1, 2, 3, 4, 5, 6, 7];
        using MemoryStream stream = new(payload);

        byte[] wem = WemConverter.ReadWem(stream, 2, 4, Source);

        Assert.Equal([2, 3, 4, 5], wem);
    }

    [Fact]
    public void ReadWemRejectsOversizedExtentBeforeCheckingTheStream()
    {
        using MemoryStream stream = new();
        long before = GC.GetAllocatedBytesForCurrentThread();

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            WemConverter.ReadWem(
                stream,
                0,
                WemConverter.MaxWemBytes + 1u,
                Source));

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Contains("retained limit", error.Message, StringComparison.Ordinal);
        Assert.True(allocated < 1024 * 1024, $"allocated {allocated} bytes");
    }

    [Fact]
    public void ReadWemReportsAShortReadFromTheStream()
    {
        using ShortReadStream stream = new(16);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            WemConverter.ReadWem(stream, 0, 16, Source));

        Assert.Contains("short read after 0 of 16 bytes", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadWemRejectsShortPhysicalExtent()
    {
        using MemoryStream stream = new(new byte[10]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            WemConverter.ReadWem(stream, 2, 16, Source));

        Assert.Contains("outside the 10-byte stream", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadWemRejectsNegativeOffsetAndEmptyExtent()
    {
        using MemoryStream stream = new(new byte[10]);

        Assert.Throws<InvalidDataException>(() =>
            WemConverter.ReadWem(stream, -1, 1, Source));
        Assert.Throws<InvalidDataException>(() =>
            WemConverter.ReadWem(stream, 0, 0, Source));
    }

    [Fact]
    public void ReadWemObservesCancellationBeforeAndDuringTheCopy()
    {
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        using MemoryStream stream = new(new byte[10]);
        Assert.Throws<OperationCanceledException>(() =>
            WemConverter.ReadWem(stream, 0, 4, Source, canceled.Token));

        using CancellationTokenSource during = new();
        using CancelingStream canceling = new(128 * 1024, during);
        Assert.Throws<OperationCanceledException>(() =>
            WemConverter.ReadWem(canceling, 0, 128 * 1024, Source, during.Token));
    }

    [Fact]
    public void OneArgumentToOggShapeIsPreserved()
    {
        Assert.NotNull(typeof(WemConverter).GetMethod(
            nameof(WemConverter.ToOgg), [typeof(byte[])]));
    }

    [Fact]
    public void ToOggRejectsOversizedArrayAndCancellation()
    {
        byte[] oversized = GC.AllocateUninitializedArray<byte>(WemConverter.MaxWemBytes + 1);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            WemConverter.ToOgg(oversized));
        Assert.Contains("retained limit", error.Message, StringComparison.Ordinal);

        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            WemConverter.ToOgg([1, 2, 3], canceled.Token));
    }

    private sealed class ShortReadStream : MemoryStream
    {
        public ShortReadStream(int size)
            : base(new byte[size], writable: false)
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => 0;

        public override int Read(Span<byte> buffer) => 0;
    }

    private sealed class CancelingStream : MemoryStream
    {
        private readonly CancellationTokenSource _cancel;
        private bool _canceled;

        public CancelingStream(int size, CancellationTokenSource cancel)
            : base(new byte[size], writable: false) =>
            _cancel = cancel;

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = base.Read(buffer, offset, count);
            if (!_canceled)
            {
                _canceled = true;
                _cancel.Cancel();
            }

            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = base.Read(buffer);
            if (!_canceled)
            {
                _canceled = true;
                _cancel.Cancel();
            }

            return read;
        }
    }
}
