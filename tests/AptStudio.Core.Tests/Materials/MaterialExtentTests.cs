// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Materials;

namespace AptStudio.Core.Tests.Materials;

public sealed class MaterialExtentTests
{
    // BodySize == InfoSize + payload, so the header is accepted by Parse even
    // though the header-derived offset cannot be represented in 32 bits.
    private const uint InfoSize = uint.MaxValue - 10;
    private const uint PayloadSize = 5;
    private const uint BodySize = InfoSize + PayloadSize;

    [Fact]
    public void WidensParsedPayloadOffsetAndTotalSize()
    {
        MaterialHead head = MaterialHead.Parse(WrappedHeader(), "test");

        Assert.Equal((long)MaterialHead.HeaderSize + InfoSize, head.PayloadOffset);
        Assert.Equal((long)MaterialHead.HeaderSize + BodySize, head.TotalSize);
    }

    [Fact]
    public void WidensDirectPropertiesAtUintMax()
    {
        MaterialHead head = new(
            NameHash: 0,
            LinkHash: 0,
            ClassHash: MaterialHead.MaterialClass,
            BodySize: uint.MaxValue,
            InfoSize: uint.MaxValue,
            UnpackedSize: 0,
            StoredSize: 0,
            PaddingSize: ushort.MaxValue,
            Storage: MaterialStorage.Raw);

        Assert.Equal(
            (long)MaterialHead.HeaderSize + uint.MaxValue + ushort.MaxValue,
            head.PayloadOffset);
        Assert.Equal((long)MaterialHead.HeaderSize + uint.MaxValue, head.TotalSize);
    }

    [Fact]
    public void ScannerIgnoresWrappedTotalSize()
    {
        byte[] file = new byte[0x200];
        WrappedHeader().CopyTo(file, 0);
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
    public void DecoderDoesNotFollowWrappedPayloadOffset()
    {
        byte[] file = new byte[0x200];
        WrappedHeader().CopyTo(file, 0);
        using MemoryStream stream = new(file, writable: false);
        MaterialHit hit = new(
            0,
            MaterialTestData.Name,
            MaterialTestData.Link,
            MaterialHead.MaterialClass,
            45);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MaterialDecoder.Read(stream, "test.DPC", hit));

        // TotalSize is below HeaderSize, so this pins the pre-header extent
        // guard; it is not a payload-following test.
        Assert.Contains($"outside the {file.Length}-byte stream", error.Message);
        Assert.DoesNotContain("does not match scan total", error.Message);
    }

    [Fact]
    public void CacheRejectsPreWideningParserVersion()
    {
        const uint legacyParserVersion = 1;
        byte[] file = MaterialTestData.Object(MaterialTestData.Body((0, 0x51)));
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
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(15), legacyParserVersion);
            File.WriteAllBytes(cache, bytes);

            IReadOnlyList<MaterialHit> hits = MaterialCache.LoadOrScan(
                path, false, out cached, root);

            Assert.False(cached);
            Assert.Single(hits);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static byte[] WrappedHeader()
    {
        byte[] header = new byte[MaterialHead.HeaderSize];
        BinaryPrimitives.WriteUInt64LittleEndian(header, MaterialHead.MaterialClass);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), MaterialTestData.Name);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(0x10), MaterialTestData.Link);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x20), BodySize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x24), InfoSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x28), PayloadSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x2C), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x30), 0);
        header[0x32] = 0;
        return header;
    }
}
