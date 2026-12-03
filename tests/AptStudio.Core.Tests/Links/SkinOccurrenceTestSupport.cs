// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Diagnostics;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Skins;
using AptStudio.Core.Textures;
using K4os.Compression.LZ4;

namespace AptStudio.Core.Tests.Links;

/// <summary>
/// A synthetic skin body and the extent its header declares. The expected
/// extent is computed from the independent layout constants and the LZ4 block
/// size, never from <see cref="SkinHead.TotalSize"/>.
/// </summary>
internal sealed record SkinBody(byte[] Bytes, int RequiredExtent)
{
    public int FullExtent => Bytes.Length;
}

internal static class SkinFixture
{
    public const int HeaderSize = 0x33;
    public const int LinkBytes = 0x18;
    public const int ExtraBytes = 11;
    public const int PayloadOffset = HeaderSize + LinkBytes + ExtraBytes;

    public static SkinBody LinkFile(ulong name, ulong[] meshLinks, int padding = 0)
    {
        byte[] body = LinkBody(meshLinks);
        byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
        int written = LZ4Codec.Encode(body, block);
        int stored = written + 8;
        int required = PayloadOffset + stored;
        byte[] bytes = new byte[required + padding];
        Header(name, LinkBytes, (uint)body.Length, (uint)stored).CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(PayloadOffset), (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(PayloadOffset + 4), (uint)stored);
        block.AsSpan(0, written).CopyTo(bytes.AsSpan(PayloadOffset + 8));
        return new SkinBody(bytes, required);
    }

    public static SkinBody SkeletonFile(ulong root, int padding = 0)
    {
        byte[] block = SkeletonBlock(root);
        int required = HeaderSize + block.Length;
        byte[] bytes = new byte[required + padding];
        Header(0x1234, (uint)block.Length, 0, 0).CopyTo(bytes, 0);
        block.CopyTo(bytes, HeaderSize);
        return new SkinBody(bytes, required);
    }

    /// <summary>Places one body at a nonzero offset, padding the front with zeros.</summary>
    public static byte[] BodyAt(int bodyOffset, SkinBody body)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bodyOffset);
        byte[] bytes = new byte[bodyOffset + body.Bytes.Length];
        body.Bytes.CopyTo(bytes, bodyOffset);
        return bytes;
    }

    /// <summary>Composes multiple bodies into one physical stream.</summary>
    public static byte[] Compose(params (int Offset, SkinBody Body)[] bodies)
    {
        int length = 0;
        foreach ((int offset, SkinBody body) in bodies)
        {
            length = Math.Max(length, offset + body.Bytes.Length);
        }

        byte[] bytes = new byte[length];
        foreach ((int offset, SkinBody body) in bodies)
        {
            body.Bytes.CopyTo(bytes, offset);
        }

        return bytes;
    }

    public static DpcEntry Row(
        ulong name,
        uint offsetUnits,
        uint compressedSize,
        ulong classHash = SkinHead.SkinClass) =>
        new(name, classHash, name, offsetUnits, compressedSize, 0, 0, 0, 0);

    public static AssetEntry Entry(
        string archive,
        string bodyPath,
        ulong name,
        uint offsetUnits,
        uint compressedSize,
        ulong classHash = SkinHead.SkinClass,
        string? bodyError = null,
        SourceRevision? revision = null) =>
        new(archive, bodyPath, false, Row(name, offsetUnits, compressedSize, classHash), null, bodyError)
        {
            Revision = revision,
        };

    public static byte[] Header(
        ulong name,
        uint linkSize,
        uint bodySize,
        uint storedSize,
        ushort version = 11)
    {
        byte[] header = new byte[HeaderSize];
        BinaryPrimitives.WriteUInt64LittleEndian(header, SkinHead.SkinClass);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), name);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(0x10), name);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x24), linkSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x28), bodySize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x2C), storedSize);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x30), version);
        header[0x32] = 2;
        return header;
    }

    private static byte[] LinkBody(ulong[] meshLinks)
    {
        byte[] body = new byte[4 + meshLinks.Length * 8 + 4];
        BinaryPrimitives.WriteInt32LittleEndian(body, meshLinks.Length);
        for (int index = 0; index < meshLinks.Length; index++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(4 + index * 8), meshLinks[index]);
        }

        BinaryPrimitives.WriteInt32LittleEndian(
            body.AsSpan(4 + meshLinks.Length * 8), meshLinks.Length);
        return body;
    }

    private static byte[] SkeletonBlock(ulong root)
    {
        ulong[] entries = root != 0 ? [root, 0xBB] : [0xBB];
        byte[] block = new byte[0x10 + entries.Length * 8 + 8];
        BinaryPrimitives.WriteUInt64LittleEndian(block, 0x9999);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(8), 6);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0x0C), (uint)entries.Length);
        for (int index = 0; index < entries.Length; index++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(
                block.AsSpan(0x10 + index * 8), entries[index]);
        }

        BinaryPrimitives.WriteUInt64LittleEndian(
            block.AsSpan(0x10 + entries.Length * 8), root);
        return block;
    }
}

/// <summary>
/// Counts product-opened body streams and asserts that the returned lease is
/// disposed exactly once. Instance-based so parallel tests cannot interfere.
/// </summary>
internal sealed class CountingBodyOpener
{
    private readonly Func<string, Stream> _factory;

    public CountingBodyOpener(Func<string, Stream> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    public int Opens { get; private set; }

    public int Active { get; private set; }

    public int Peak { get; private set; }

    public List<string> Paths { get; } = new();

    public Func<string, Stream> Factory => Open;

    public Stream Open(string path)
    {
        Opens++;
        Active++;
        Peak = Math.Max(Peak, Active);
        Paths.Add(path);
        try
        {
            return new LeaseStream(_factory(path), Release);
        }
        catch
        {
            Release();
            throw;
        }
    }

    private void Release() => Active--;

    private sealed class LeaseStream : Stream
    {
        private readonly Stream _inner;
        private readonly Action _release;
        private bool _released;

        public LeaseStream(Stream inner, Action release)
        {
            _inner = inner;
            _release = release;
        }

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => _inner.CanSeek;

        public override bool CanWrite => _inner.CanWrite;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush() => _inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => _inner.Read(buffer);

        public override long Seek(long offset, SeekOrigin origin) =>
            _inner.Seek(offset, origin);

        public override void SetLength(long value) => _inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count) =>
            _inner.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_released)
            {
                _released = true;
                try
                {
                    _inner.Dispose();
                }
                finally
                {
                    _release();
                }
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// Seekable in-memory stream that records every read request. Recording happens
/// in the <see cref="Stream.Read(Span{byte})"/> overload; the array overload
/// delegates to it so a read is counted once.
/// </summary>
internal class TrackingStream : Stream
{
    private readonly byte[] _bytes;
    private long _position;

    public TrackingStream(byte[] bytes, long position = 0)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        _bytes = bytes;
        _position = position;
    }

    public List<(long Position, int Count)> Reads { get; } = new();

    public bool IsDisposed { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _bytes.Length;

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
        long at = _position;
        int available = (int)Math.Clamp(_bytes.Length - at, 0, buffer.Length);
        if (available > 0)
        {
            _bytes.AsSpan((int)at, available).CopyTo(buffer);
        }

        _position += available;
        Reads.Add((at, buffer.Length));
        AfterRead(Reads.Count, at, buffer.Length);
        return available;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        _position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _bytes.Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        return _position;
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    protected virtual void AfterRead(int readNumber, long position, int count)
    {
    }

    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }
}

/// <summary>
/// Records header, payload and link-block reads against the synthetic layout.
/// </summary>
internal sealed class RecordingStream : TrackingStream
{
    private readonly long _bodyOffset;
    private readonly long _payloadAt;
    private readonly long _linkAt;

    public RecordingStream(byte[] bytes, long bodyOffset, long payloadAt, long linkAt)
        : base(bytes)
    {
        _bodyOffset = bodyOffset;
        _payloadAt = payloadAt;
        _linkAt = linkAt;
    }

    public int HeaderReads => Reads.Count(
        read => read.Position == _bodyOffset && read.Count == SkinFixture.HeaderSize);

    /// <summary>Reads that start at or after the declared payload offset.</summary>
    public int PayloadReads => Reads.Count(read => read.Position >= _payloadAt);

    /// <summary>Payload reads after the 8-byte LZ4 frame (the compressed block).</summary>
    public int PayloadBlockReads => Reads.Count(read => read.Position > _payloadAt);

    public int LinkReads => Reads.Count(read => read.Position == _linkAt);
}

/// <summary>
/// Cancels a token when a read reaches an absolute position. It never throws
/// itself, so a passing test proves the builder checked after the stage.
/// </summary>
internal sealed class CancelOnReadStream : TrackingStream
{
    private readonly CancellationTokenSource _cancellation;
    private readonly long _cancelAt;

    public CancelOnReadStream(byte[] bytes, long cancelAt, CancellationTokenSource cancellation)
        : base(bytes)
    {
        _cancelAt = cancelAt;
        _cancellation = cancellation;
    }

    protected override void AfterRead(int readNumber, long position, int count)
    {
        if (position + count >= _cancelAt)
        {
            _cancellation.Cancel();
        }
    }
}

/// <summary>Runs a callback after the configured read completes.</summary>
internal sealed class MutatingStream : TrackingStream
{
    private readonly int _readNumber;
    private readonly Action _afterRead;

    public MutatingStream(byte[] bytes, int readNumber, Action afterRead)
        : base(bytes)
    {
        _readNumber = readNumber;
        _afterRead = afterRead;
    }

    protected override void AfterRead(int readNumber, long position, int count)
    {
        if (readNumber == _readNumber)
        {
            _afterRead();
        }
    }
}

/// <summary>Throws a supplied non-IO exception on the configured read.</summary>
internal sealed class ThrowingStream : TrackingStream
{
    private readonly int _readNumber;
    private readonly Exception _exception;

    public ThrowingStream(byte[] bytes, int readNumber, Exception exception)
        : base(bytes)
    {
        _readNumber = readNumber;
        _exception = exception;
    }

    protected override void AfterRead(int readNumber, long position, int count)
    {
        if (readNumber == _readNumber)
        {
            throw _exception;
        }
    }
}

/// <summary>
/// Throws a supplied non-IO exception on a configured read and an IO exception
/// from <see cref="Dispose(bool)"/>. Used to prove cleanup does not replace the
/// primary failure.
/// </summary>
internal sealed class ThrowingDisposeStream : TrackingStream
{
    private readonly int _readNumber;
    private readonly Exception _readException;
    private readonly Exception _disposeException;

    public ThrowingDisposeStream(
        byte[] bytes,
        int readNumber,
        Exception readException,
        Exception disposeException)
        : base(bytes)
    {
        _readNumber = readNumber;
        _readException = readException;
        _disposeException = disposeException;
    }

    protected override void AfterRead(int readNumber, long position, int count)
    {
        if (readNumber == _readNumber)
        {
            throw _readException;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            throw _disposeException;
        }
    }
}

/// <summary>
/// Counts every <c>MoveNext</c>, including the final false result, and invokes
/// the optional callback after each. The callback may cancel but must keep
/// yielding.
/// </summary>
internal sealed class CountingEnumerable<T> : IEnumerable<T>
{
    private readonly IReadOnlyList<T> _items;
    private readonly Action<int>? _afterMove;

    public CountingEnumerable(IReadOnlyList<T> items, Action<int>? afterMove = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items;
        _afterMove = afterMove;
    }

    public int MoveNextCount { get; private set; }

    public IEnumerator<T> GetEnumerator()
    {
        for (int index = 0; index < _items.Count; index++)
        {
            MoveNextCount++;
            _afterMove?.Invoke(MoveNextCount);
            yield return _items[index];
        }

        MoveNextCount++;
        _afterMove?.Invoke(MoveNextCount);
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
        GetEnumerator();
}

/// <summary>
/// Validates one index diagnostic against the identity fields the contract
/// requires: kind, logical archive, 16-hex name, body path, byte offset and any
/// stage-specific fragments, and rejects stack-trace text.
/// </summary>
internal static class AssertDiagnostic
{
    public static void Matches(
        CatalogFailure failure,
        CatalogFailureKind kind,
        string logicalArchive,
        ulong name,
        string bodyPath,
        long bodyOffset,
        params string[] fragments)
    {
        Assert.Equal(kind, failure.Kind);
        Assert.Equal(logicalArchive, failure.Path);
        Assert.Contains($"0x{name:X16}", failure.Message);
        Assert.Contains(bodyPath, failure.Message);
        Assert.Contains($"offset {bodyOffset}", failure.Message);
        foreach (string fragment in fragments)
        {
            Assert.Contains(fragment, failure.Message);
        }

        Assert.DoesNotContain("\n   at ", failure.Message);
    }
}

/// <summary>Enables per-directory case sensitivity and reports the actual result.</summary>
internal static class CaseSensitiveDirectory
{
    public static string Enable(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Per-directory case sensitivity is only available on Windows.");
        }

        string arguments = $"file setCaseSensitiveInfo \"{path}\" enable";
        ProcessStartInfo start = new("fsutil", arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using Process process = Process.Start(start)
            ?? throw new PlatformNotSupportedException($"fsutil {arguments} could not start.");
        string standardOutput = process.StandardOutput.ReadToEnd();
        string standardError = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new PlatformNotSupportedException(
                $"fsutil {arguments} exited {process.ExitCode}: {standardOutput}{standardError}");
        }

        return $"fsutil {arguments}";
    }
}
