// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Materials;

namespace AptStudio.Core.Tests.Materials;

public sealed class MaterialScannerTests
{
    // Pins the established policy independently of the production constant.
    private const int MaxHits = 131_072;

    [Fact]
    public void FindsMaterialMagic()
    {
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0x21), (13, 0x22)));
        byte[] file = new byte[0x2000 + obj.Length];
        file[0x100] = 0;
        obj.CopyTo(file, 0x2000);
        string path = MaterialTestData.TempFile(file);
        try
        {
            IReadOnlyList<MaterialHit> hits = MaterialScanner.Scan(path);

            MaterialHit hit = Assert.Single(hits);
            Assert.Equal(0x2000, hit.Offset);
            Assert.Equal(MaterialTestData.Name, hit.NameHash);
            Assert.Equal(MaterialHead.MaterialClass, hit.ClassHash);
            Assert.Equal((uint)obj.Length, hit.TotalSize);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SkipsCommonArchives()
    {
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0x31)));
        byte[] file = new byte[0x2000 + obj.Length];
        file[0x100] = 2;
        obj.CopyTo(file, 0x2000);
        string path = MaterialTestData.TempFile(file);
        try
        {
            Assert.Empty(MaterialScanner.Scan(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IgnoresTruncatedObject()
    {
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0x41)));
        byte[] file = new byte[0x2000 + 0x40];
        file[0x100] = 0;
        obj.AsSpan(0, 0x40).CopyTo(file.AsSpan(0x2000));
        string path = MaterialTestData.TempFile(file);
        try
        {
            Assert.Empty(MaterialScanner.Scan(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CacheRoundTripsAndReopensChangedFile()
    {
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0x51)));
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
            IReadOnlyList<MaterialHit> first = MaterialCache.LoadOrScan(
                path, false, out bool cached, root);
            Assert.False(cached);
            Assert.Single(first);

            IReadOnlyList<MaterialHit> second = MaterialCache.LoadOrScan(
                path, false, out cached, root);
            Assert.True(cached);
            Assert.Equal(first.Single().Offset, second.Single().Offset);

            byte[] changed = new byte[file.Length + 1];
            file.CopyTo(changed, 0);
            File.WriteAllBytes(path, changed);
            MaterialCache.LoadOrScan(path, false, out cached, root);
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FindsObjectAtChunkBoundary()
    {
        const int chunk = 8 * 1024 * 1024;
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0x71)));
        byte[] file = new byte[chunk - 4 + obj.Length];
        file[0x100] = 0;
        obj.CopyTo(file, chunk - 4);
        string path = MaterialTestData.TempFile(file);
        try
        {
            MaterialHit hit = Assert.Single(MaterialScanner.Scan(path));
            Assert.Equal(chunk - 4, hit.Offset);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AcceptsDenseScanBelowHitCap()
    {
        string path = MaterialTestData.TempFile(MaterialTestData.RepeatedHeaders(MaxHits - 1));
        try
        {
            Assert.Equal(MaxHits - 1, MaterialScanner.Scan(path).Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AcceptsDenseScanAtHitCap()
    {
        string path = MaterialTestData.TempFile(MaterialTestData.RepeatedHeaders(MaxHits));
        try
        {
            Assert.Equal(MaxHits, MaterialScanner.Scan(path).Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsDenseAnimationScanAboveHitCap()
    {
        string path = MaterialTestData.TempFile(
            MaterialTestData.RepeatedHeaders(MaxHits + 1, MaterialHead.AnimClass));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => MaterialScanner.Scan(path));

            Assert.Contains("exceeded", error.Message);
            Assert.Contains(MaxHits.ToString(), error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsDenseScanAboveHitCap()
    {
        string path = MaterialTestData.TempFile(MaterialTestData.RepeatedHeaders(MaxHits + 1));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => MaterialScanner.Scan(path));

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
        string path = MaterialTestData.TempFile(MaterialTestData.RepeatedHeaders(MaxHits));
        try
        {
            using CancellationTokenSource cancellation = new();
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(1));

            Assert.Throws<OperationCanceledException>(
                () => MaterialScanner.Scan(path, cancellation.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CacheRejectsOldParserVersion()
    {
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0x61)));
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
            MaterialCache.LoadOrScan(path, false, out bool cached, root);
            Assert.False(cached);
            string cache = Directory.GetFiles(root, "*.mat").Single();
            byte[] bytes = File.ReadAllBytes(cache);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(15), 0);
            File.WriteAllBytes(cache, bytes);

            MaterialCache.LoadOrScan(path, false, out cached, root);
            Assert.False(cached);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
