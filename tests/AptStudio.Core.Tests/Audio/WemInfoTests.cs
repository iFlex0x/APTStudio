// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;
using AptStudio.Core.Audio;

namespace AptStudio.Core.Tests.Audio;

public sealed class WemInfoTests
{
    [Fact]
    public void ReadsFormatSamplesAndCue()
    {
        byte[] wem = BuildWem(44100, 2, "mus_test");
        using MemoryStream stream = new(wem);
        WemInfo info = WemInfo.TryRead(stream, 0, wem.Length, "test")!;

        Assert.Equal(0xFFFF, info.FormatTag);
        Assert.Equal("Vorbis", info.Codec);
        Assert.Equal(2, info.Channels);
        Assert.Equal(44100u, info.SampleRate);
        Assert.Equal(44100u, info.SampleCount);
        Assert.Equal(1.0, info.DurationSeconds, 6);
        Assert.Equal("mus_test", info.Cue);
    }

    [Fact]
    public void VersionLabelIsNotAName()
    {
        byte[] wem = BuildWem(48000, 1, "v1.5");
        using MemoryStream stream = new(wem);
        WemInfo info = WemInfo.TryRead(stream, 0, wem.Length, "test")!;
        Assert.Null(info.Cue);
    }

    [Fact]
    public void NonRiffReturnsNull()
    {
        byte[] plugin = new byte[64];
        using MemoryStream stream = new(plugin);
        Assert.Null(WemInfo.TryRead(stream, 0, plugin.Length, "test"));
    }

    [Fact]
    public void RejectsChunkPastBody()
    {
        byte[] wem = BuildWem(48000, 1, null);
        BinaryPrimitives.WriteUInt32LittleEndian(wem.AsSpan(16), 10_000);
        using MemoryStream stream = new(wem);
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => WemInfo.TryRead(stream, 0, wem.Length, "test"));
        Assert.Contains("runs past the WEM", error.Message);
    }

    [Fact]
    public void RejectsMissingFormat()
    {
        byte[] wem = BuildWem(48000, 1, null);
        Encoding.ASCII.GetBytes("junk").CopyTo(wem, 12);
        using MemoryStream stream = new(wem);
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => WemInfo.TryRead(stream, 0, wem.Length, "test"));
        Assert.Contains("no measured fmt chunk", error.Message);
    }

    [Fact]
    public void RejectsZeroChannels()
    {
        byte[] wem = BuildWem(48_000, 0, null);
        using MemoryStream stream = new(wem);
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => WemInfo.TryRead(stream, 0, wem.Length, "test"));
        Assert.Contains("channel", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0", error.Message);
    }

    [Fact]
    public void RejectsZeroSampleRate()
    {
        byte[] wem = BuildWem(0, 2, null);
        using MemoryStream stream = new(wem);
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => WemInfo.TryRead(stream, 0, wem.Length, "test"));
        Assert.Contains("rate", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0", error.Message);
    }

    [Fact]
    public void RejectsVorbisChannelsAboveFormatWidth()
    {
        byte[] wem = BuildWem(48_000, 256, null);
        using MemoryStream stream = new(wem);
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => WemInfo.TryRead(stream, 0, wem.Length, "test"));
        Assert.Contains("channel", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("256", error.Message);
    }

    [Fact]
    public void ReadsChannelsAtVorbisFormatWidth()
    {
        byte[] wem = BuildWem(48_000, 255, null);
        using MemoryStream stream = new(wem);
        WemInfo info = WemInfo.TryRead(stream, 0, wem.Length, "test")!;
        Assert.Equal(255, info.Channels);
        Assert.Equal(48_000u, info.SampleRate);
    }

    [Fact]
    public void ReadsFmtAfterThirtyTwoAncillaryChunks()
    {
        byte[] wem = BuildWem(48_000, 2, null, junkChunks: 40);
        using MemoryStream stream = new(wem);
        WemInfo info = WemInfo.TryRead(stream, 0, wem.Length, "test")!;
        Assert.Equal(2, info.Channels);
        Assert.Equal(48_000u, info.SampleRate);
        Assert.Null(info.Cue);
    }

    [Fact]
    public void ReadsFmtAfterManyAncillaryChunks()
    {
        // The chunk walk is bounded by the caller extent, not an arbitrary count.
        byte[] wem = BuildWem(44_100, 1, null, junkChunks: 1_500);
        using MemoryStream stream = new(wem);
        WemInfo info = WemInfo.TryRead(stream, 0, wem.Length, "test")!;
        Assert.Equal(1, info.Channels);
        Assert.Equal(44_100u, info.SampleRate);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(4096u)]
    public void AcceptsStaleRiffSizeWithinCallerExtent(uint riffSize)
    {
        byte[] wem = BuildWem(48_000, 2, "mus_test");
        BinaryPrimitives.WriteUInt32LittleEndian(wem.AsSpan(4), riffSize);
        using MemoryStream stream = new(wem);
        WemInfo info = WemInfo.TryRead(stream, 0, wem.Length, "test")!;
        Assert.Equal(2, info.Channels);
        Assert.Equal(48_000u, info.SampleRate);
        Assert.Equal("mus_test", info.Cue);
    }

    [Fact]
    public void RejectsChunkBodyPastCallerExtent()
    {
        byte[] wem = BuildWem(48_000, 1, null);
        using MemoryStream stream = new(wem);
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => WemInfo.TryRead(stream, 0, wem.Length - 1, "test"));
        Assert.Contains("runs past the WEM", error.Message);
    }

    [Fact]
    public void RejectsChunkSizeAtUIntMax()
    {
        byte[] wem = new byte[20];
        "RIFF"u8.CopyTo(wem);
        BinaryPrimitives.WriteUInt32LittleEndian(wem.AsSpan(4), 12u);
        "WAVE"u8.CopyTo(wem.AsSpan(8));
        "JUNK"u8.CopyTo(wem.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(wem.AsSpan(16), uint.MaxValue);
        using MemoryStream stream = new(wem);
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => WemInfo.TryRead(stream, 0, wem.Length, "test"));
        Assert.Contains("runs past the WEM", error.Message);
    }

    [Fact]
    public void ObservesCancellationDuringChunkWalk()
    {
        byte[] wem = BuildWem(48_000, 2, "mus_test");
        using CancellationTokenSource cts = new();
        using CancellingReadStream stream = new(wem, cts, cancelAfterReads: 2);
        Assert.Throws<OperationCanceledException>(
            () => WemInfo.TryRead(stream, 0, wem.Length, "test", cts.Token));
    }

    [Fact]
    public void RejectsPresentFormatWithZeroTag()
    {
        byte[] wem = BuildWem(48_000, 2, null, formatTag: 0);
        using MemoryStream stream = new(wem);
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => WemInfo.TryRead(stream, 0, wem.Length, "test"));
        Assert.Contains("format tag 0", error.Message);
        Assert.DoesNotContain("no measured fmt chunk", error.Message);
    }

    [Fact]
    public void AcceptsNonVorbisChannelsAboveFormatWidth()
    {
        byte[] wem = BuildWem(48_000, 256, null, formatTag: 0x0001);
        using MemoryStream stream = new(wem);
        WemInfo info = WemInfo.TryRead(stream, 0, wem.Length, "test")!;
        Assert.Equal(0x0001, info.FormatTag);
        Assert.Equal(256, info.Channels);
    }

    private static byte[] BuildWem(
        uint rate,
        ushort channels,
        string? cue,
        ushort formatTag = 0xFFFF,
        int junkChunks = 0)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        writer.Write("RIFF"u8);
        writer.Write(0u);
        writer.Write("WAVE"u8);

        for (int i = 0; i < junkChunks; i++)
        {
            writer.Write("JUNK"u8);
            writer.Write(4u);
            writer.Write(0u);
        }

        writer.Write("fmt "u8);
        writer.Write(66u);
        writer.Write(formatTag);
        writer.Write(channels);
        writer.Write(rate);
        writer.Write(rate * channels * 2);
        writer.Write((ushort)(channels * 2));
        writer.Write((ushort)16);
        writer.Write((ushort)48);
        byte[] extra = new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(6), rate);
        writer.Write(extra);

        if (cue is not null)
        {
            byte[] text = Encoding.UTF8.GetBytes(cue);
            writer.Write("LIST"u8);
            writer.Write((uint)(4 + 8 + 4 + text.Length + 1 + ((text.Length + 1) & 1)));
            writer.Write("adtl"u8);
            writer.Write("labl"u8);
            writer.Write((uint)(4 + text.Length + 1));
            writer.Write(0u);
            writer.Write(text);
            writer.Write((byte)0);
            if ((text.Length + 1) % 2 != 0)
            {
                writer.Write((byte)0);
            }
        }

        writer.Write("data"u8);
        writer.Write(16u);
        writer.Write(new byte[16]);
        writer.Flush();
        byte[] bytes = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)bytes.Length - 8);
        return bytes;
    }

    /// <summary>
    /// Cancels the supplied token after a fixed number of reads so the chunk
    /// walk observes cancellation deterministically rather than by timing.
    /// </summary>
    private sealed class CancellingReadStream : Stream
    {
        private readonly MemoryStream _inner;
        private readonly CancellationTokenSource _cts;
        private readonly int _cancelAfterReads;
        private int _reads;

        public CancellingReadStream(byte[] data, CancellationTokenSource cts, int cancelAfterReads)
        {
            _inner = new MemoryStream(data);
            _cts = cts;
            _cancelAfterReads = cancelAfterReads;
        }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = _inner.Read(buffer, offset, count);
            CountRead();
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = _inner.Read(buffer);
            CountRead();
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }

        private void CountRead()
        {
            if (++_reads == _cancelAfterReads)
            {
                _cts.Cancel();
            }
        }
    }
}
