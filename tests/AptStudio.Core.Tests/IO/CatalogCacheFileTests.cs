// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.IO;

namespace AptStudio.Core.Tests.IO;

public sealed class CatalogCacheFileTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("aptstudio-cache-").FullName;
    private static readonly byte[] Magic = "TESTCACHE"u8.ToArray();
    private const int CacheLimit = 64 * 1024 * 1024;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ReadsCompleteEnvelope()
    {
        FileInfo archive = CreateArchive();
        string cache = Path.Combine(_root, "test.cache");
        byte[] data = [7, 13, 29];
        Assert.True(Write(cache, archive, data));
        Assert.True(Read(cache, archive, out int count, out CachePayload payload));
        Assert.Equal(3, count);
        Assert.Equal(data, payload.Span.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(40)]
    public void RejectsTruncatedEnvelope(int length)
    {
        FileInfo archive = CreateArchive();
        string cache = Path.Combine(_root, "test.cache");
        Assert.True(Write(cache, archive, [7, 13, 29]));
        using (FileStream file = File.OpenWrite(cache))
        {
            file.SetLength(length);
        }

        Assert.False(Read(cache, archive, out _, out _));
    }

    [Fact]
    public void RejectsTrailingDataAndOversizedFile()
    {
        FileInfo archive = CreateArchive();
        string cache = Path.Combine(_root, "test.cache");
        Assert.True(Write(cache, archive, [7, 13, 29]));
        using (FileStream file = new(cache, FileMode.Append))
        {
            file.WriteByte(0);
        }
        Assert.False(Read(cache, archive, out _, out _));
        using (FileStream file = File.OpenWrite(cache))
        {
            file.SetLength(CacheLimit + 1L);
        }
        Assert.False(Read(cache, archive, out _, out _));
    }

    [Fact]
    public void OversizedWriteLeavesPreviousEnvelopeIntact()
    {
        FileInfo archive = CreateArchive();
        string cache = Path.Combine(_root, "test.cache");
        Assert.True(Write(cache, archive, [7, 13, 29]));
        byte[] previous = File.ReadAllBytes(cache);
        Assert.False(Write(cache, archive, new byte[CacheLimit]));
        Assert.Equal(previous, File.ReadAllBytes(cache));
    }

    private FileInfo CreateArchive()
    {
        string path = Path.Combine(_root, "source.DPC");
        File.WriteAllBytes(path, [1, 2, 3]);
        return new FileInfo(path);
    }

    private static bool Write(string cache, FileInfo archive, byte[] bytes) =>
        CatalogCacheFile.TryWrite(cache, archive.FullName, archive, Magic,
            1, 1, 1, bytes.Length, bytes, CancellationToken.None);

    private static bool Read(string cache, FileInfo archive, out int count, out CachePayload payload) =>
        CatalogCacheFile.TryRead(cache, archive.FullName, archive, Magic,
            1, 1, 1, int.MaxValue, CancellationToken.None, out count, out payload);
}
