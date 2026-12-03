// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AptStudio.Core.Skeletons;

namespace AptStudio.Core.Tests.Skeletons;

public sealed class SkeletonCacheTests
{
    private const int MagicLength = 12;
    private const int ChecksumSize = 32;
    private const int RecordSize = 40;

    // Pins the established policy independently of the production constant.
    private const int HitCap = 131_072;

    [Fact]
    public void CacheRejectsWrappedRowOffset()
    {
        (string root, string path) = CreateArchive();
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            RewriteRecord(
                CachePath(root),
                payload =>
                {
                    BinaryPrimitives.WriteInt64LittleEndian(payload, long.MaxValue - 10);
                });

            IReadOnlyList<SkeletonHit> hits = SkeletonCache.LoadOrScan(
                path, false, out cached, root);

            Assert.False(cached);
            Assert.Equal(0x2000, Assert.Single(hits).Offset);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheRejectsRowBodyPastArchiveEnd()
    {
        (string root, string path) = CreateArchive();
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            long length = new FileInfo(path).Length;
            RewriteRecord(
                CachePath(root),
                payload =>
                {
                    BinaryPrimitives.WriteInt64LittleEndian(payload, length - 10);
                });

            Assert.NotEmpty(SkeletonCache.LoadOrScan(path, false, out cached, root));
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheRejectsAnyInvalidRowInMultiRowEnvelope()
    {
        (string root, string path) = CreateArchive(2);
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            IReadOnlyList<SkeletonHit> valid = SkeletonCache.LoadOrScan(
                path, false, out cached, root);
            Assert.True(cached);
            Assert.Equal(2, valid.Count);
            long length = new FileInfo(path).Length;
            RewriteRecord(
                CachePath(root),
                payload => BinaryPrimitives.WriteInt64LittleEndian(
                    payload.AsSpan(RecordSize), length + 4096));

            IReadOnlyList<SkeletonHit> hits = SkeletonCache.LoadOrScan(
                path, false, out cached, root);

            Assert.False(cached);
            Assert.Equal(2, hits.Count);
            Assert.NotEqual(hits[0].Offset, hits[1].Offset);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheAcceptsExactHitCapAndRejectsOneMore()
    {
        (string root, string path) = CreateArchive();
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            string cache = CachePath(root);

            WriteCache(cache, path, HitCap);
            IReadOnlyList<SkeletonHit> exact = SkeletonCache.LoadOrScan(
                path, false, out cached, root);

            Assert.True(cached);
            Assert.Equal(HitCap, exact.Count);

            WriteCache(cache, path, HitCap + 1);
            IReadOnlyList<SkeletonHit> rebuilt = SkeletonCache.LoadOrScan(
                path, false, out cached, root);

            Assert.False(cached);
            Assert.Equal(0x2000, Assert.Single(rebuilt).Offset);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheWritesExactHitCapCount()
    {
        (string root, string path) = CreateDenseArchive(HitCap);
        try
        {
            IReadOnlyList<SkeletonHit> hits = SkeletonCache.LoadOrScan(
                path, false, out bool cached, root);

            Assert.False(cached);
            Assert.Equal(HitCap, hits.Count);
            byte[] bytes = File.ReadAllBytes(CachePath(root));
            Assert.Equal(
                HitCap,
                BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(CountOffset(bytes))));

            IReadOnlyList<SkeletonHit> cachedHits = SkeletonCache.LoadOrScan(
                path, false, out cached, root);

            Assert.True(cached);
            Assert.Equal(HitCap, cachedHits.Count);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheDoesNotWriteWhenScanExceedsHitCap()
    {
        (string root, string path) = CreateDenseArchive(HitCap + 1);
        try
        {
            Assert.Throws<InvalidDataException>(
                () => SkeletonCache.LoadOrScan(path, false, out _, root));

            Assert.Empty(Directory.GetFiles(root, "*.skel"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void LoadOrScanHonorsCancellationBeforeCacheRead()
    {
        (string root, string path) = CreateArchive();
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            using CancellationTokenSource cancellation = new();
            cancellation.Cancel();

            Assert.Throws<OperationCanceledException>(
                () => SkeletonCache.LoadOrScan(
                    path, false, out _, root, cancellation.Token));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ScanMutationAfterScanIsNotCached()
    {
        (string root, string path) = CreateArchive();
        try
        {
            IReadOnlyList<SkeletonHit> hits = SkeletonCache.LoadOrScan(
                path, true, out bool cached, root, default,
                afterScan: changed => File.AppendAllText(changed, "x"));

            Assert.False(cached);
            Assert.Equal(0x2000, Assert.Single(hits).Offset);
            Assert.Empty(Directory.GetFiles(root, "*.skel"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ConcurrentWritersPublishOneValidCache()
    {
        (string root, string path) = CreateArchive();
        try
        {
            Task<IReadOnlyList<SkeletonHit>> first = Task.Run(
                () => SkeletonCache.LoadOrScan(path, true, out _, root));
            Task<IReadOnlyList<SkeletonHit>> second = Task.Run(
                () => SkeletonCache.LoadOrScan(path, true, out _, root));
            IReadOnlyList<SkeletonHit>[] results = await Task.WhenAll(first, second);

            Assert.All(results, hits => Assert.Single(hits));
            Assert.Equal(results[0], results[1]);
            IReadOnlyList<SkeletonHit> cachedHits = SkeletonCache.LoadOrScan(
                path, false, out bool cached, root);
            Assert.True(cached);
            Assert.Equal(results[0], cachedHits);
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FailedCacheMoveLeavesNoTempFile()
    {
        (string root, string path) = CreateArchive();
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            string cache = CachePath(root);
            File.Delete(cache);
            Directory.CreateDirectory(cache);

            IReadOnlyList<SkeletonHit> hits = SkeletonCache.LoadOrScan(
                path, true, out cached, root);

            Assert.False(cached);
            Assert.Equal(0x2000, Assert.Single(hits).Offset);
            Assert.True(Directory.Exists(cache));
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheRejectsEnvelopeFromAnotherArchiveWithMatchingStat()
    {
        (string root, string firstPath) = CreateArchive();
        try
        {
            string secondPath = Path.Combine(root, "OTHER.DPC");
            byte[] secondObject = SkeletonTestData.Object(
                SkeletonTestData.Body(new TestBone(0x11)), name: 0x9876);
            byte[] secondFile = new byte[0x2000 + secondObject.Length];
            secondFile[0x100] = 0;
            secondObject.CopyTo(secondFile, 0x2000);
            File.WriteAllBytes(secondPath, secondFile);
            DateTime stamp = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(firstPath, stamp);
            File.SetLastWriteTimeUtc(secondPath, stamp);

            SkeletonCache.LoadOrScan(firstPath, false, out _, root);
            string firstCache = CachePath(root);
            byte[] firstBytes = File.ReadAllBytes(firstCache);
            SkeletonCache.LoadOrScan(secondPath, false, out _, root);
            IReadOnlyList<SkeletonHit> secondOwn = SkeletonCache.LoadOrScan(
                secondPath, false, out bool secondOwnCached, root);
            Assert.True(secondOwnCached);
            Assert.Equal(0x9876UL, Assert.Single(secondOwn).NameHash);
            string secondCache = Directory
                .GetFiles(root, "*.skel")
                .Single(path => !string.Equals(path, firstCache, StringComparison.Ordinal));

            File.WriteAllBytes(secondCache, firstBytes);
            IReadOnlyList<SkeletonHit> hits = SkeletonCache.LoadOrScan(
                secondPath, false, out bool cached, root);

            Assert.False(cached);
            Assert.Equal(0x9876UL, Assert.Single(hits).NameHash);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheRejectsOldFormatVersion()
    {
        (string root, string path) = CreateArchive();
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            string cache = CachePath(root);
            byte[] bytes = File.ReadAllBytes(cache);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(MagicLength), 1);
            File.WriteAllBytes(cache, bytes);

            Assert.NotEmpty(SkeletonCache.LoadOrScan(path, false, out cached, root));
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheRejectsShortEnvelope()
    {
        (string root, string path) = CreateArchive();
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            File.WriteAllBytes(CachePath(root), new byte[10]);

            Assert.NotEmpty(SkeletonCache.LoadOrScan(path, false, out cached, root));
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static (string Root, string Path) CreateArchive(
        int count = 1, ulong name = SkeletonTestData.Name, string fileName = "TEST.DPC")
    {
        byte[] obj = SkeletonTestData.Object(
            SkeletonTestData.Body(new TestBone(0x11)), name: name);
        byte[] file = new byte[0x2000 + count * obj.Length];
        file[0x100] = 0;
        for (int index = 0; index < count; index++)
        {
            obj.CopyTo(file, 0x2000 + index * obj.Length);
        }

        string root = Path.Combine(
            Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, fileName);
        File.WriteAllBytes(path, file);
        return (root, path);
    }

    private static (string Root, string Path) CreateDenseArchive(int count)
    {
        string root = Path.Combine(
            Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "TEST.DPC");
        File.WriteAllBytes(path, SkeletonTestData.RepeatedHeaders(count));
        return (root, path);
    }

    private static string CachePath(string root)
    {
        return Directory.GetFiles(root, "*.skel").Single();
    }

    private static void RewriteRecord(string cachePath, Action<byte[]> mutate)
    {
        byte[] bytes = File.ReadAllBytes(cachePath);
        int payloadStart = PayloadStart(bytes);
        int payloadLength = bytes.Length - payloadStart - ChecksumSize;
        byte[] payload = bytes.AsSpan(payloadStart, payloadLength).ToArray();
        mutate(payload);
        payload.CopyTo(bytes, payloadStart);
        SHA256.HashData(payload).CopyTo(bytes.AsSpan(payloadStart + payload.Length));
        File.WriteAllBytes(cachePath, bytes);
    }

    private static int PayloadStart(byte[] bytes) =>
        MagicLength + 10
        + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(MagicLength + 8))
        + 20;

    private static int CountOffset(byte[] bytes) => PayloadStart(bytes) - 4;

    private static void WriteCache(string cachePath, string archivePath, int count)
    {
        FileInfo archive = new(archivePath);
        byte[] path = Encoding.UTF8.GetBytes(Path.GetFullPath(archivePath));
        int payloadStart = MagicLength + 10 + path.Length + 20;
        int payloadLength = checked(count * RecordSize);
        byte[] bytes = new byte[payloadStart + payloadLength + ChecksumSize];
        "APTSKELCACHE"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(MagicLength), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(MagicLength + 4), SkeletonScanner.ParserVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(
            bytes.AsSpan(MagicLength + 8), (ushort)path.Length);
        path.CopyTo(bytes, MagicLength + 10);
        int at = MagicLength + 10 + path.Length;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(at), archive.Length);
        BinaryPrimitives.WriteInt64LittleEndian(
            bytes.AsSpan(at + 8), archive.LastWriteTimeUtc.Ticks);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at + 16), count);
        for (int index = 0; index < count; index++)
        {
            Span<byte> record = bytes.AsSpan(
                payloadStart + index * RecordSize, RecordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(record[24..], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(record[28..], 9);
            BinaryPrimitives.WriteUInt16LittleEndian(record[36..], 1);
        }

        ReadOnlySpan<byte> payload = bytes.AsSpan(payloadStart, payloadLength);
        SHA256.HashData(payload).CopyTo(
            bytes.AsSpan(payloadStart + payloadLength));
        File.WriteAllBytes(cachePath, bytes);
    }
}
