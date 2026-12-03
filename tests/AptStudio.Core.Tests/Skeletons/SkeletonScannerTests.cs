// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Skeletons;

namespace AptStudio.Core.Tests.Skeletons;

public sealed class SkeletonScannerTests
{
    // Pins the established policy independently of the production constant.
    private const int MaxHits = 131_072;

    [Fact]
    public void FindsSkeletonObject()
    {
        byte[] obj = SkeletonTestData.Object(SkeletonTestData.Body(new TestBone(0x11)));
        byte[] file = new byte[0x2000 + obj.Length];
        file[0x100] = 0;
        obj.CopyTo(file, 0x2000);
        string path = SkeletonTestData.TempFile(file);
        try
        {
            IReadOnlyList<SkeletonHit> hits = SkeletonScanner.Scan(path);

            SkeletonHit hit = Assert.Single(hits);
            Assert.Equal(0x2000, hit.Offset);
            Assert.Equal(SkeletonTestData.Name, hit.NameHash);
            Assert.Equal((uint)obj.Length, hit.TotalSize);
            Assert.Equal(1, hit.Version);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SkipsCommonArchives()
    {
        byte[] obj = SkeletonTestData.Object(SkeletonTestData.Body(new TestBone(0x11)));
        byte[] file = new byte[0x2000 + obj.Length];
        file[0x100] = 2;
        obj.CopyTo(file, 0x2000);
        string path = SkeletonTestData.TempFile(file);
        try
        {
            Assert.Empty(SkeletonScanner.Scan(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IgnoresTruncatedObject()
    {
        byte[] obj = SkeletonTestData.Object(SkeletonTestData.Body(new TestBone(0x11)));
        byte[] file = new byte[0x2000 + 0x40];
        file[0x100] = 0;
        obj.AsSpan(0, 0x40).CopyTo(file.AsSpan(0x2000));
        string path = SkeletonTestData.TempFile(file);
        try
        {
            Assert.Empty(SkeletonScanner.Scan(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CacheRoundTripsAndReopensChangedFile()
    {
        byte[] obj = SkeletonTestData.Object(SkeletonTestData.Body(new TestBone(0x11)));
        byte[] file = new byte[0x2000 + obj.Length];
        file[0x100] = 0;
        obj.CopyTo(file, 0x2000);
        string root = Path.Combine(
            Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "TEST.DPC");
        File.WriteAllBytes(path, file);
        try
        {
            IReadOnlyList<SkeletonHit> first = SkeletonCache.LoadOrScan(
                path, false, out bool cached, root);
            Assert.False(cached);
            Assert.Single(first);

            IReadOnlyList<SkeletonHit> second = SkeletonCache.LoadOrScan(
                path, false, out cached, root);
            Assert.True(cached);
            Assert.Equal(first.Single().Offset, second.Single().Offset);
            Assert.Equal(first.Single().TotalSize, second.Single().TotalSize);

            byte[] changed = new byte[file.Length + 1];
            file.CopyTo(changed, 0);
            File.WriteAllBytes(path, changed);
            SkeletonCache.LoadOrScan(path, false, out cached, root);
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheRejectsOldParserVersion()
    {
        byte[] obj = SkeletonTestData.Object(SkeletonTestData.Body(new TestBone(0x11)));
        byte[] file = new byte[0x2000 + obj.Length];
        file[0x100] = 0;
        obj.CopyTo(file, 0x2000);
        string root = Path.Combine(
            Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "TEST.DPC");
        File.WriteAllBytes(path, file);
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            string cache = Directory.GetFiles(root, "*.skel").Single();
            byte[] bytes = File.ReadAllBytes(cache);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 0);
            File.WriteAllBytes(cache, bytes);

            SkeletonCache.LoadOrScan(path, false, out cached, root);
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheRejectsBadChecksum()
    {
        byte[] obj = SkeletonTestData.Object(SkeletonTestData.Body(new TestBone(0x11)));
        byte[] file = new byte[0x2000 + obj.Length];
        file[0x100] = 0;
        obj.CopyTo(file, 0x2000);
        string root = Path.Combine(
            Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "TEST.DPC");
        File.WriteAllBytes(path, file);
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            string cache = Directory.GetFiles(root, "*.skel").Single();
            byte[] bytes = File.ReadAllBytes(cache);
            bytes[^1] ^= 0xFF;
            File.WriteAllBytes(cache, bytes);

            SkeletonCache.LoadOrScan(path, false, out cached, root);
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheRejectsLyingCount()
    {
        byte[] obj = SkeletonTestData.Object(SkeletonTestData.Body(new TestBone(0x11)));
        byte[] file = new byte[0x2000 + obj.Length];
        file[0x100] = 0;
        obj.CopyTo(file, 0x2000);
        string root = Path.Combine(
            Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "TEST.DPC");
        File.WriteAllBytes(path, file);
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            string cache = Directory.GetFiles(root, "*.skel").Single();
            byte[] bytes = File.ReadAllBytes(cache);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(36), int.MaxValue);
            File.WriteAllBytes(cache, bytes);

            SkeletonCache.LoadOrScan(path, false, out cached, root);
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CacheRebuildsOnRequest()
    {
        byte[] obj = SkeletonTestData.Object(SkeletonTestData.Body(new TestBone(0x11)));
        byte[] file = new byte[0x2000 + obj.Length];
        file[0x100] = 0;
        obj.CopyTo(file, 0x2000);
        string root = Path.Combine(
            Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "TEST.DPC");
        File.WriteAllBytes(path, file);
        try
        {
            SkeletonCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);

            SkeletonCache.LoadOrScan(path, false, out cached, root);
            Assert.True(cached);

            SkeletonCache.LoadOrScan(path, true, out cached, root);
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void AcceptsDenseScanBelowHitCap()
    {
        string path = SkeletonTestData.TempFile(SkeletonTestData.RepeatedHeaders(MaxHits - 1));
        try
        {
            Assert.Equal(MaxHits - 1, SkeletonScanner.Scan(path).Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AcceptsDenseScanAtHitCap()
    {
        string path = SkeletonTestData.TempFile(SkeletonTestData.RepeatedHeaders(MaxHits));
        try
        {
            Assert.Equal(MaxHits, SkeletonScanner.Scan(path).Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsDenseScanAboveHitCap()
    {
        string path = SkeletonTestData.TempFile(SkeletonTestData.RepeatedHeaders(MaxHits + 1));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => SkeletonScanner.Scan(path));

            Assert.Contains("exceeded", error.Message);
            Assert.Contains(MaxHits.ToString(), error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DenseScanObservesCancellation()
    {
        string path = SkeletonTestData.TempFile(SkeletonTestData.RepeatedHeaders(MaxHits));
        try
        {
            using CancellationTokenSource cancellation = new();
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(1));

            Assert.Throws<OperationCanceledException>(
                () => SkeletonScanner.Scan(path, cancellation.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FindsObjectAtChunkBoundary()
    {
        const int chunk = 8 * 1024 * 1024;
        byte[] obj = SkeletonTestData.Object(SkeletonTestData.Body(new TestBone(0x11)));
        byte[] file = new byte[chunk - 4 + obj.Length];
        file[0x100] = 0;
        obj.CopyTo(file, chunk - 4);
        string path = SkeletonTestData.TempFile(file);
        try
        {
            SkeletonHit hit = Assert.Single(SkeletonScanner.Scan(path));
            Assert.Equal(chunk - 4, hit.Offset);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
