// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Materials;

namespace AptStudio.Core.Tests.Materials;

public sealed class MaterialDataTests
{
    [Fact]
    public void ReadsCodeAndSlots()
    {
        byte[] body = MaterialTestData.Body((0, 0xA1), (13, 0xA2), (22, 0xA3));
        byte[] obj = MaterialTestData.Object(body);

        MaterialHead head = MaterialHead.Parse(obj, "TEST");
        MaterialData material = MaterialData.Parse(head, body, "TEST");

        Assert.Equal(5u, material.Version);
        Assert.Equal("CODE_DIFFUSE", material.Code);
        Assert.Equal(MaterialTestData.Name, material.Head.NameHash);
        Assert.Equal(3, material.Slots.Count);
        Assert.Equal([0, 13, 22], material.Slots.Select(slot => slot.Index));
        Assert.Equal("sDiffuse", material.Slots[0].Role.Binding);
        Assert.Equal("sNormalRoughMetal", material.Slots[1].Role.Binding);
    }

    [Fact]
    public void ReadsMaterialInfoSignature()
    {
        byte[] body = MaterialTestData.Body((0, 0xA1));
        byte[] obj = MaterialTestData.Object(body, signature: 0xDE496FBA31FC38CC);
        string path = MaterialTestData.TempFile(obj);
        try
        {
            using FileStream stream = File.OpenRead(path);
            MaterialData material = MaterialDecoder.Read(
                stream, "TEST.DPC", new MaterialHit(0, MaterialTestData.Name,
                    MaterialTestData.Link, MaterialHead.MaterialClass, (uint)obj.Length));

            Assert.Equal(0xDE496FBA31FC38CCUL, material.Signature);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingMaterialInfoHasNoSignature()
    {
        byte[] body = MaterialTestData.Body((0, 0xA1));
        byte[] obj = MaterialTestData.Object(body, info: 4);
        BinaryPrimitives.WriteUInt64LittleEndian(
            obj.AsSpan(MaterialHead.HeaderSize), 0xFAFAFAFAFAFAFAFA);
        string path = MaterialTestData.TempFile(obj);
        try
        {
            using FileStream stream = File.OpenRead(path);
            MaterialData material = MaterialDecoder.Read(
                stream, "TEST.DPC", new MaterialHit(0, MaterialTestData.Name,
                    MaterialTestData.Link, MaterialHead.MaterialClass, (uint)obj.Length));

            Assert.Equal(0UL, material.Signature);
            Assert.Equal("CODE_DIFFUSE", material.Code);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsLz4Object()
    {
        byte[] body = MaterialTestData.Body((0, 0xB1), (2, 0xB2));
        byte[] obj = MaterialTestData.Object(body, lz4: true);
        string path = MaterialTestData.TempFile(obj);
        try
        {
            MaterialHead head = MaterialHead.Parse(obj, "TEST");
            using FileStream stream = File.OpenRead(path);
            MaterialData material = MaterialDecoder.Read(
                stream, "TEST.DPC", new MaterialHit(0, MaterialTestData.Name, MaterialTestData.Link,
                    MaterialHead.MaterialClass, (uint)obj.Length));

            Assert.Equal("CODE_DIFFUSE", material.Code);
            Assert.Equal(2, material.Slots.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsRawUnpackedSizeAboveArrayLimit()
    {
        const uint unpacked = (uint)int.MaxValue + 1;
        byte[] obj = new byte[MaterialHead.HeaderSize];
        BinaryPrimitives.WriteUInt64LittleEndian(obj, MaterialHead.MaterialClass);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(8), MaterialTestData.Name);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(0x10), MaterialTestData.Link);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x20), unpacked);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x24), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x28), unpacked);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x2C), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(0x30), 0);
        obj[0x32] = 0;
        MaterialHit hit = new(
            0,
            MaterialTestData.Name,
            MaterialTestData.Link,
            MaterialHead.MaterialClass,
            (uint)obj.Length);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MaterialDecoder.Read(new MemoryStream(obj), "test.DPC", hit));

        Assert.Contains("unpacked size 2147483648", error.Message);
        Assert.Contains("too large", error.Message);
    }

    [Fact]
    public void RejectsLz4OutputBeyondBlockBound()
    {
        const uint declared = 1_000_000;
        const uint stored = 16;
        const uint info = 12;
        const ushort pad = 9;
        byte[] obj = new byte[MaterialHead.HeaderSize + info + pad + stored];
        BinaryPrimitives.WriteUInt64LittleEndian(obj, MaterialHead.MaterialClass);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(8), MaterialTestData.Name);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(0x10), MaterialTestData.Link);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x20), info + pad + stored);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x24), info);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x28), declared);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x2C), stored);
        BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(0x30), pad);
        obj[0x32] = 2;
        int payloadAt = MaterialHead.HeaderSize + (int)info + pad;
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(payloadAt), declared);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(payloadAt + 4), stored);
        MaterialHit hit = new(
            0,
            MaterialTestData.Name,
            MaterialTestData.Link,
            MaterialHead.MaterialClass,
            (uint)obj.Length);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MaterialDecoder.Read(new MemoryStream(obj), "test.DPC", hit));

        Assert.Contains("block bound", error.Message);
        Assert.Contains("1000000", error.Message);
    }

    [Fact]
    public void ReadsAnimationClass()
    {
        byte[] body = MaterialTestData.Body((0, 0xC1));
        byte[] obj = MaterialTestData.Object(body, classHash: MaterialHead.AnimClass);

        MaterialHead head = MaterialHead.Parse(obj, "TEST");

        Assert.True(head.IsAnimation);
        Assert.Equal(MaterialHead.AnimClass, head.ClassHash);
    }

    [Fact]
    public void RejectsMaskMissingHashBit()
    {
        byte[] body = MaterialTestData.Body((0, 0xD1));
        int table = 0x190 + MaterialTestData.Code.Length + 1;
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(table), 0);
        byte[] obj = MaterialTestData.Object(body);
        MaterialHead head = MaterialHead.Parse(obj, "TEST");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MaterialData.Parse(head, body, "TEST"));
        Assert.Contains("missing bits", error.Message);
    }

    [Fact]
    public void AcceptsEmptyMaskBit()
    {
        // Set-but-zero mask bits are retained deliberately: no retained
        // evidence requires the mask and the nonzero slot table to be
        // bijective, so the parser preserves the bit instead of rejecting it.
        byte[] body = MaterialTestData.Body();
        int table = 0x190 + MaterialTestData.Code.Length + 1;
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(table), 1);
        byte[] obj = MaterialTestData.Object(body);
        MaterialHead head = MaterialHead.Parse(obj, "TEST");

        MaterialData material = MaterialData.Parse(head, body, "TEST");

        Assert.Empty(material.Slots);
        Assert.Equal(1UL, material.Mask);
    }

    [Fact]
    public void KeepsEmbeddedNulInLengthDelimitedCode()
    {
        byte[] code = [0x41, 0x42, 0x00, 0x43, 0x44, 0x00];
        byte[] body = MaterialTestData.Body(code);
        byte[] obj = MaterialTestData.Object(body);
        MaterialHead head = MaterialHead.Parse(obj, "TEST");

        MaterialData material = MaterialData.Parse(head, body, "TEST");

        Assert.Equal("AB\0CD", material.Code);
        Assert.Equal([0x41, 0x42, 0x00, 0x43, 0x44], material.CodeBytes.ToArray());
    }

    [Fact]
    public void KeepsHighCodeBytesWhileAsciiViewReplacesThem()
    {
        byte[] code = [0x41, 0x80, 0xFF, 0x00];
        byte[] body = MaterialTestData.Body(code);
        byte[] obj = MaterialTestData.Object(body);
        MaterialHead head = MaterialHead.Parse(obj, "TEST");

        MaterialData material = MaterialData.Parse(head, body, "TEST");

        Assert.Equal("A??", material.Code);
        Assert.Equal([0x41, 0x80, 0xFF], material.CodeBytes.ToArray());
    }

    [Fact]
    public void ReadsSingleNulCodeAsEmpty()
    {
        byte[] body = MaterialTestData.Body([0x00]);
        byte[] obj = MaterialTestData.Object(body);
        MaterialHead head = MaterialHead.Parse(obj, "TEST");

        MaterialData material = MaterialData.Parse(head, body, "TEST");

        Assert.Equal("", material.Code);
        Assert.True(material.CodeBytes.IsEmpty);
    }

    [Fact]
    public void KeepsSetEmptyAndReservedMaskBits()
    {
        byte[] body = MaterialTestData.Body((13, 0xA2));
        int table = 0x190 + MaterialTestData.Code.Length + 1;
        ulong mask = 1UL | (1UL << 13) | (1UL << 63);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(table), mask);
        byte[] obj = MaterialTestData.Object(body);
        MaterialHead head = MaterialHead.Parse(obj, "TEST");

        MaterialData material = MaterialData.Parse(head, body, "TEST");

        Assert.Equal(mask, material.Mask);
        MaterialSlot slot = Assert.Single(material.Slots);
        Assert.Equal(13, slot.Index);
    }

    [Fact]
    public void ConstructorSnapshotsSlotList()
    {
        MaterialHead head = MaterialHead.Parse(
            MaterialTestData.Object(MaterialTestData.Body((0, 0xA1))), "TEST");
        List<MaterialSlot> slots = [new(0, 0xA1)];
        MaterialData material = new(
            Head: head,
            Version: 5,
            Code: "CODE",
            Mask: 1,
            Refs: 1,
            Slots: slots);
        MaterialSlot first = material.Slots[0];

        slots.Clear();

        Assert.Same(first, Assert.Single(material.Slots));
        IList<MaterialSlot> list =
            Assert.IsAssignableFrom<IList<MaterialSlot>>(material.Slots);
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list[0] = new MaterialSlot(13, 0xA2));
    }

    [Fact]
    public void WithExpressionSnapshotsReplacementSlots()
    {
        byte[] body = MaterialTestData.Body((0, 0xA1));
        MaterialHead head = MaterialHead.Parse(MaterialTestData.Object(body), "TEST");
        MaterialData material = MaterialData.Parse(head, body, "TEST");
        List<MaterialSlot> replacement = [new(13, 0xA2), new(22, 0xA3)];

        MaterialData changed = material with { Slots = replacement };
        replacement.Clear();

        Assert.Equal([13, 22], changed.Slots.Select(slot => slot.Index));
        IList<MaterialSlot> list =
            Assert.IsAssignableFrom<IList<MaterialSlot>>(changed.Slots);
        Assert.True(list.IsReadOnly);
    }

    [Fact]
    public void ParsedSlotsAreReadOnly()
    {
        byte[] body = MaterialTestData.Body((0, 0xA1), (13, 0xA2));
        MaterialHead head = MaterialHead.Parse(MaterialTestData.Object(body), "TEST");

        MaterialData material = MaterialData.Parse(head, body, "TEST");

        IList<MaterialSlot> list =
            Assert.IsAssignableFrom<IList<MaterialSlot>>(material.Slots);
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(
            () => list[0] = new MaterialSlot(0, 0xFF));
    }

    [Fact]
    public void RejectsUnmeasuredVersion()
    {
        byte[] body = MaterialTestData.Body((0, 0xE1));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x130), 4);
        byte[] obj = MaterialTestData.Object(body);
        MaterialHead head = MaterialHead.Parse(obj, "TEST");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MaterialData.Parse(head, body, "TEST"));
        Assert.Contains("version 4", error.Message);
    }

    [Fact]
    public void RejectsShortBody()
    {
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0xF1)));
        MaterialHead head = MaterialHead.Parse(obj, "TEST");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MaterialData.Parse(head, new byte[0x100], "TEST"));
        Assert.Contains("need 876", error.Message);
    }

    [Fact]
    public void DecoderRejectsHitTotalMismatch()
    {
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0x11)));
        MaterialHit hit = new(
            0,
            MaterialTestData.Name,
            MaterialTestData.Link,
            MaterialHead.MaterialClass,
            (uint)obj.Length - 1);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MaterialDecoder.Read(new MemoryStream(obj), "test.DPC", hit));

        Assert.Contains("total", error.Message);
    }

    [Fact]
    public void DecoderRejectsHitExtentBeyondStream()
    {
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0x11)));
        MaterialHit hit = new(
            0,
            MaterialTestData.Name,
            MaterialTestData.Link,
            MaterialHead.MaterialClass,
            (uint)obj.Length + 1);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MaterialDecoder.Read(new MemoryStream(obj), "test.DPC", hit));

        Assert.Contains($"outside the {obj.Length}-byte stream", error.Message);
        Assert.DoesNotContain("does not match scan total", error.Message);
    }

    [Fact]
    public void DecoderRejectsSameNameWrongBodyExtent()
    {
        byte[] bodyA = MaterialTestData.Body((0, 0x11));
        byte[] objA = MaterialTestData.Object(bodyA);
        byte[] bodyB = new byte[bodyA.Length + 0x80];
        bodyA.CopyTo(bodyB, 0);
        byte[] objB = MaterialTestData.Object(bodyB);
        byte[] file = new byte[objA.Length + objB.Length];
        objA.CopyTo(file, 0);
        objB.CopyTo(file, objA.Length);
        MaterialHit hit = new(
            0,
            MaterialTestData.Name,
            MaterialTestData.Link,
            MaterialHead.MaterialClass,
            (uint)objB.Length);

        Assert.Throws<InvalidDataException>(
            () => MaterialDecoder.Read(new MemoryStream(file), "test.DPC", hit));
    }

    [Fact]
    public void RejectsShortHeader()
    {
        Assert.Throws<InvalidDataException>(
            () => MaterialHead.Parse(new byte[MaterialHead.HeaderSize - 1], "test"));
    }

    [Fact]
    public void RejectsBodySizeMismatch()
    {
        byte[] obj = MaterialTestData.Object(MaterialTestData.Body((0, 0x11)));
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x20), 1);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MaterialHead.Parse(obj, "TEST"));
        Assert.Contains("body size", error.Message);
    }
}
