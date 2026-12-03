// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Containers;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Textures;

public sealed class TextureContractTests
{
    [Fact]
    public void WorkLimiterRejectsNonPositiveLimit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextureWorkLimiter(0));
    }

    [Fact]
    public void WorkLimiterCapsConcurrentHolders()
    {
        using TextureWorkLimiter limiter = new(2);
        using TextureWorkLimiter.Lease first = limiter.Acquire();
        using TextureWorkLimiter.Lease second = limiter.Acquire();
        Assert.Equal(2, limiter.ActiveCount);

        using CancellationTokenSource cancel = new();
        Task<TextureWorkLimiter.Lease> queued = Task.Run(() => limiter.Acquire(cancel.Token));
        SpinWait.SpinUntil(() => limiter.WaitingCount == 1, TimeSpan.FromSeconds(5));
        Assert.Equal(1, limiter.WaitingCount);

        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => queued.GetAwaiter().GetResult());
        Assert.Equal(0, limiter.WaitingCount);
        Assert.Equal(2, limiter.ActiveCount);
    }

    [Fact]
    public void WorkLimiterReleasesAfterFailureAndDoubleDisposeIsSafe()
    {
        using TextureWorkLimiter limiter = new(1);
        Action failing = () =>
        {
            using TextureWorkLimiter.Lease lease = limiter.Acquire();
            throw new InvalidOperationException("simulated operation failure");
        };
        Assert.Throws<InvalidOperationException>(failing);
        Assert.Equal(0, limiter.ActiveCount);

        TextureWorkLimiter.Lease released = limiter.Acquire();
        released.Dispose();
        released.Dispose();
        Assert.Equal(0, limiter.ActiveCount);

        using TextureWorkLimiter.Lease again = limiter.Acquire();
        Assert.Equal(1, limiter.ActiveCount);
    }

    [Fact]
    public async Task WorkLimiterNeverExceedsLimitUnderContention()
    {
        using TextureWorkLimiter limiter = new(2);
        int active = 0;
        int maximum = 0;
        Task[] workers = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            using TextureWorkLimiter.Lease lease = limiter.Acquire();
            int now = Interlocked.Increment(ref active);
            int observed;
            do
            {
                observed = Volatile.Read(ref maximum);
            }
            while (now > observed
                && Interlocked.CompareExchange(ref maximum, now, observed) != observed);

            Thread.Sleep(10);
            Interlocked.Decrement(ref active);
        })).ToArray();

        await Task.WhenAll(workers);
        Assert.InRange(maximum, 1, 2);
        Assert.Equal(0, limiter.ActiveCount);
    }

    [Fact]
    public void PixelContainerCopiesRgbaAndBgraRows()
    {
        DecodedTexturePixels pixels = DecodedTexturePixels.FromRgba(
            0, 2, 1, [10, 20, 30, 255, 200, 150, 100, 128]);

        byte[] rgba = new byte[8];
        pixels.CopyRow(0, rgba);
        Assert.Equal([10, 20, 30, 255, 200, 150, 100, 128], rgba);

        byte[] bgra = new byte[8];
        pixels.CopyRowBgra(0, bgra);
        Assert.Equal([30, 20, 10, 255, 100, 150, 200, 128], bgra);
    }

    [Fact]
    public void PixelContainerRejectsShortDestinationAndRow()
    {
        DecodedTexturePixels pixels = DecodedTexturePixels.FromRgba(
            0, 2, 1, new byte[8]);

        Assert.Throws<ArgumentException>(() => pixels.CopyRow(0, new byte[7]));
        Assert.Throws<ArgumentOutOfRangeException>(() => pixels.CopyRow(1, new byte[8]));
        Assert.Throws<ArgumentOutOfRangeException>(() => pixels.CopyRowBgra(-1, new byte[8]));
    }

    [Fact]
    public void OpenedHeaderValidationAcceptsMatchingHeader()
    {
        (TextureEntry texture, byte[] bytes) = BuildValidTexture();
        TextureSource.RequireOpenedHeader(new MemoryStream(bytes), texture);
    }

    [Fact]
    public void OpenedHeaderValidationRejectsHeaderMismatch()
    {
        (TextureEntry texture, byte[] bytes) = BuildValidTexture();
        bytes[0x08] ^= 0xFF;
        Assert.ThrowsAny<IOException>(() => TextureSource.RequireOpenedHeader(
            new MemoryStream(bytes), texture));
    }

    [Fact]
    public void OpenedHeaderValidationRejectsRowExtentMismatch()
    {
        (TextureEntry texture, byte[] bytes) = BuildValidTexture();
        DpcEntry row = texture.Row with { CompressedSize = texture.Row.CompressedSize + 1 };
        TextureEntry changed = texture with { Row = row };
        Assert.ThrowsAny<IOException>(() => TextureSource.RequireOpenedHeader(
            new MemoryStream(bytes), changed));
    }

    [Fact]
    public void OpenedHeaderValidationRejectsPhysicalTruncation()
    {
        (TextureEntry texture, byte[] bytes) = BuildValidTexture();
        byte[] truncated = bytes[..^4];
        Assert.ThrowsAny<IOException>(() => TextureSource.RequireOpenedHeader(
            new MemoryStream(truncated), texture));
    }

    [Fact]
    public void OpenedHeaderValidationRejectsBodyOffsetOutsideStream()
    {
        (TextureEntry texture, byte[] bytes) = BuildValidTexture();
        TextureEntry outside = texture with { Row = texture.Row with { Offset = uint.MaxValue } };
        Assert.ThrowsAny<IOException>(() => TextureSource.RequireOpenedHeader(
            new MemoryStream(bytes), outside));
    }

    [Fact]
    public void OpenedHeaderValidationDoesNotClaimPayloadIdentity()
    {
        (TextureEntry texture, byte[] bytes) = BuildValidTexture();
        bytes[^1] ^= 0xFF;
        TextureSource.RequireOpenedHeader(new MemoryStream(bytes), texture);
    }

    private static (TextureEntry Texture, byte[] Bytes) BuildValidTexture()
    {
        byte[] header = BitmapTestData.Header(
            4, 4, 1, stored: 8, key: 0x001B, storage: BitmapStorage.Raw);
        byte[] bytes = new byte[BitmapHead.HeaderSize + 12];
        header.CopyTo(bytes, 0);
        BitmapHead head = BitmapHead.Parse(header, "test");
        DpcEntry row = new(
            0x1111, BitmapHead.ClassHash, 0x3333, 0, (uint)bytes.Length, 0, 12, 0, 0);
        return (new TextureEntry("header-test.dpc", row, head), bytes);
    }

    [Fact]
    public void OpenedHeaderValidationRejectsZeroHeader()
    {
        BitmapHead head = new(
            0x1111,
            0x2222,
            BitmapKind.Flat,
            4,
            4,
            1,
            1,
            BitmapStorage.Raw,
            StoredSize: 8,
            BodySize: 12,
            CompressedSize: 0,
            LinkSize: BitmapHead.LinkHeaderSize,
            FormatKeyRaw: 0x001B,
            Format: TextureFormats.FromKey(0x001B),
            PayloadOffset: BitmapHead.HeaderSize);
        DpcEntry row = new(
            0x1111, BitmapHead.ClassHash, 0x3333, 0, 0x78, 0, 12, 0, 0);
        TextureEntry texture = new("header-test.dpc", row, head);

        Assert.ThrowsAny<IOException>(() => TextureSource.RequireOpenedHeader(
            new MemoryStream(new byte[BitmapHead.HeaderSize]), texture));
    }
}
