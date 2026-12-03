// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Tests.IO;

namespace AptStudio.Core.Tests.Skeletons;

public sealed class SkeletonDataTests
{
    [Fact]
    public void ReadsBonesHierarchyAndTail()
    {
        byte[] body = SkeletonTestData.Body(
            tail: 8,
            new TestBone(0x11, Parent: -1, FirstChild: 1, X: 1f, Y: 2f, Z: 3f),
            new TestBone(0x22, Parent: 0, FirstChild: 2, X: 4f, Y: 5f, Z: 6f),
            new TestBone(0x33, Parent: 1, FirstChild: -1, X: 7f, Y: 8f, Z: 9f));
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        SkeletonData data = SkeletonData.Parse(head, body, "test");

        Assert.Equal(3, data.Bones.Count);
        Assert.Equal(0x11UL, data.Bones[0].NameHash);
        Assert.Equal(-1, data.Bones[0].ParentIndex);
        Assert.Equal(1, data.Bones[0].FirstChildIndex);
        Assert.Equal(new Vector3(1f, 2f, 3f), data.Bones[0].Position);
        Assert.Equal(1, data.Bones[2].ParentIndex);
        Assert.Equal(new Vector3(7f, 8f, 9f), data.Bones[2].Position);
        Assert.Equal(4 + 3 * SkeletonData.BoneRecordSize, data.TailOffset);
        Assert.Equal(8, data.TailLength);
        Assert.Equal(4f, data.Bones[1].BindWorld.M41);
        Assert.Equal(5f, data.Bones[1].BindWorld.M42);
        Assert.Equal(6f, data.Bones[1].BindWorld.M43);
    }

    [Fact]
    public void FindsBoneByName()
    {
        byte[] body = SkeletonTestData.Body(
            new TestBone(0x11),
            new TestBone(0x22, Parent: 0));
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        SkeletonData data = SkeletonData.Parse(head, body, "test");

        Assert.Equal(0x22UL, data.Find(0x22)?.NameHash);
        Assert.Null(data.Find(0x44));
    }

    [Fact]
    public void RejectsWrongOwner()
    {
        byte[] body = SkeletonTestData.Body(0x9999, 8, new TestBone(0x11));
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonData.Parse(head, body, "test"));
        Assert.Contains("owner", error.Message);
    }

    [Fact]
    public void RejectsParentOutOfRange()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11, Parent: 5));
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        Assert.Throws<InvalidDataException>(() => SkeletonData.Parse(head, body, "test"));
    }

    [Theory]
    [InlineData(new[] { 0 })]
    [InlineData(new[] { 1, 0 })]
    [InlineData(new[] { 1, 2, 0 })]
    public void ParseRejectsParentCycles(int[] parents)
    {
        TestBone[] bones = new TestBone[parents.Length];
        for (int index = 0; index < bones.Length; index++)
        {
            bones[index] = new TestBone(0x11 + (ulong)index, Parent: parents[index]);
        }

        byte[] body = SkeletonTestData.Body(bones);
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonData.Parse(head, body, "test"));

        Assert.Contains("parent cycle", error.Message);
        Assert.Contains("bone 0", error.Message);
    }

    [Fact]
    public void ParseRejectsNonzeroIndexParentCycle()
    {
        byte[] body = SkeletonTestData.Body(
            new TestBone(0x10),
            new TestBone(0x11, Parent: 3),
            new TestBone(0x12, Parent: 1),
            new TestBone(0x13, Parent: 2),
            new TestBone(0x14, Parent: 0));
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonData.Parse(head, body, "test"));

        Assert.Contains("parent cycle", error.Message);
        Assert.Contains("bone 1", error.Message);
    }

    [Fact]
    public void ParseRejectsTailIntoParentCycle()
    {
        byte[] body = SkeletonTestData.Body(
            new TestBone(0x10, Parent: 1),
            new TestBone(0x11, Parent: 2),
            new TestBone(0x12, Parent: 1));
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonData.Parse(head, body, "test"));

        Assert.Contains("parent cycle", error.Message);
        Assert.Contains("bone 1", error.Message);
    }

    [Fact]
    public void ParseAcceptsMultipleRootsAndDeepChain()
    {
        TestBone[] bones = new TestBone[4096];
        bones[0] = new TestBone(0x1000);
        for (int index = 1; index < bones.Length - 1; index++)
        {
            bones[index] = new TestBone(0x1000 + (ulong)index, Parent: index - 1, X: index);
        }

        bones[^1] = new TestBone(0x2000);
        byte[] body = SkeletonTestData.Body(0, bones);
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        SkeletonData data = SkeletonData.Parse(head, body, "test");

        Assert.Equal(4096, data.Bones.Count);
        Assert.Equal(-1, data.Bones[0].ParentIndex);
        Assert.Equal(-1, data.Bones[^1].ParentIndex);
        Assert.Equal(4093, data.Bones[4094].ParentIndex);
        Assert.Equal(4 + 4096 * SkeletonData.BoneRecordSize, data.TailOffset);
        Assert.Equal(0, data.TailLength);
    }

    [Fact]
    public void ParseDoesNotEnforceUnverifiedFirstChildReciprocity()
    {
        byte[] body = SkeletonTestData.Body(
            new TestBone(0x11, Parent: -1, FirstChild: 1),
            new TestBone(0x22, Parent: -1, FirstChild: -1));
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        SkeletonData data = SkeletonData.Parse(head, body, "test");

        Assert.Equal(1, data.Bones[0].FirstChildIndex);
        Assert.Equal(-1, data.Bones[1].ParentIndex);
    }

    [Fact]
    public void RejectsNonAffineMatrix()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11));
        BinaryPrimitives.WriteSingleLittleEndian(
            body.AsSpan(4 + 0xD4 + 60), 2f);
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonData.Parse(head, body, "test"));
        Assert.Contains("affine", error.Message);
    }

    [Theory]
    [InlineData(0, float.NaN)]
    [InlineData(4, float.PositiveInfinity)]
    [InlineData(8, float.NegativeInfinity)]
    [InlineData(12, float.NaN)]
    [InlineData(16, float.NegativeInfinity)]
    [InlineData(20, float.PositiveInfinity)]
    [InlineData(24, float.NaN)]
    [InlineData(28, float.PositiveInfinity)]
    [InlineData(32, float.NegativeInfinity)]
    [InlineData(36, float.NaN)]
    [InlineData(40, float.PositiveInfinity)]
    [InlineData(44, float.NegativeInfinity)]
    [InlineData(48, float.NaN)]
    [InlineData(52, float.PositiveInfinity)]
    [InlineData(56, float.NegativeInfinity)]
    [InlineData(60, float.NaN)]
    public void RejectsNonFiniteMatrixElements(int offset, float value)
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11));
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(4 + 0xD4 + offset), value);
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonData.Parse(head, body, "test"));

        Assert.Contains("bone 0", error.Message);
        Assert.Contains("non-finite", error.Message);
    }

    [Fact]
    public void AcceptsFiniteAffineMatrix()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11, X: 2f, Y: -3f, Z: 4f));
        int matrix = 4 + 0xD4;
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(matrix), 0f);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(matrix + 4), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(matrix + 16), -1f);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(matrix + 20), 0f);
        SkeletonHead head = SkeletonHead.Parse(
            SkeletonTestData.Header(bodySize: (uint)body.Length, storedSize: (uint)body.Length),
            "test");

        SkeletonData data = SkeletonData.Parse(head, body, "test");

        Assert.Equal(0f, data.Bones[0].BindWorld.M11);
        Assert.Equal(1f, data.Bones[0].BindWorld.M12);
        Assert.Equal(-1f, data.Bones[0].BindWorld.M21);
        Assert.Equal(0f, data.Bones[0].BindWorld.M22);
        Assert.Equal(new Vector3(2f, -3f, 4f), data.Bones[0].Position);
    }

    [Fact]
    public void RejectsShortAndEmptyBodies()
    {
        SkeletonHead head = SkeletonHead.Parse(SkeletonTestData.Header(), "test");

        Assert.Throws<InvalidDataException>(
            () => SkeletonData.Parse(head, [0, 0], "test"));
        Assert.Throws<InvalidDataException>(
            () => SkeletonData.Parse(head, [0, 0, 0, 0], "test"));
    }

    [Fact]
    public void DecoderRoundTrips()
    {
        byte[] body = SkeletonTestData.Body(
            new TestBone(0x11, X: 1f),
            new TestBone(0x22, Parent: 0, X: 2f));
        byte[] obj = SkeletonTestData.Object(body);

        SkeletonData data = SkeletonDecoder.Read(
            new MemoryStream(obj), "test", SkeletonTestData.Hit(obj));

        Assert.Equal(SkeletonTestData.Name, data.Head.NameHash);
        Assert.Equal(2, data.Bones.Count);
        Assert.Equal(2f, data.Bones[1].Position.X);
    }

    [Fact]
    public void DecoderRejectsBadHitFields()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11));
        byte[] obj = SkeletonTestData.Object(body);
        SkeletonHit hit = SkeletonTestData.Hit(obj) with { NameHash = 0x999 };

        Assert.Throws<InvalidDataException>(
            () => SkeletonDecoder.Read(new MemoryStream(obj), "test", hit));
    }

    [Fact]
    public void DecoderRejectsFrameMismatch()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11));
        byte[] obj = SkeletonTestData.Object(body);
        int frame = SkeletonHead.HeaderSize + (int)SkeletonTestData.LinkSize
            + SkeletonHead.ExtraSize;
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(frame), 1);

        Assert.Throws<InvalidDataException>(
            () => SkeletonDecoder.Read(
                new MemoryStream(obj), "test", SkeletonTestData.Hit(obj)));
    }

    [Fact]
    public void DecoderRejectsShortRead()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11));
        byte[] obj = SkeletonTestData.Object(body);
        SkeletonHit hit = SkeletonTestData.Hit(obj);
        int payloadAt = SkeletonHead.HeaderSize + (int)SkeletonTestData.LinkSize
            + SkeletonHead.ExtraSize;
        byte[] content = obj.AsSpan(0, obj.Length - 1).ToArray();
        using DeclaredLengthStream stream = new(content, obj.Length);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonDecoder.Read(stream, "test", hit));

        Assert.Contains($"short read at {payloadAt + 8}", error.Message);
    }

    [Fact]
    public void DecoderRejectsOutputBeyondBlockBound()
    {
        const uint declared = 1_000_000;
        const uint stored = 16;
        int frame = SkeletonHead.HeaderSize + (int)SkeletonTestData.LinkSize
            + SkeletonHead.ExtraSize;
        byte[] obj = new byte[frame + (int)stored];
        SkeletonTestData.Header(
            SkeletonTestData.Name,
            SkeletonTestData.LinkSize,
            declared,
            stored).CopyTo(obj, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(frame), declared);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(frame + 4), stored);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonDecoder.Read(
                new MemoryStream(obj), "test", SkeletonTestData.Hit(obj)));

        Assert.Contains("block bound", error.Message);
        Assert.Contains("1000000", error.Message);
    }

    [Fact]
    public void DecoderRejectsBadLz4()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11));
        byte[] obj = SkeletonTestData.Object(body);
        int block = SkeletonHead.HeaderSize + (int)SkeletonTestData.LinkSize
            + SkeletonHead.ExtraSize + 8;
        obj.AsSpan(block).Fill(0xFF);

        Assert.Throws<InvalidDataException>(
            () => SkeletonDecoder.Read(
                new MemoryStream(obj), "test", SkeletonTestData.Hit(obj)));
    }

    [Fact]
    public void DecoderRejectsUnmeasuredStorage()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11));
        byte[] obj = SkeletonTestData.Object(body);
        obj[0x32] = 0;

        Assert.Throws<InvalidDataException>(
            () => SkeletonDecoder.Read(
                new MemoryStream(obj), "test", SkeletonTestData.Hit(obj)));
    }

    [Fact]
    public void DecoderRejectsHitTotalMismatch()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11));
        byte[] obj = SkeletonTestData.Object(body);
        SkeletonHit hit = SkeletonTestData.Hit(obj) with
        {
            TotalSize = (uint)obj.Length - 1,
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonDecoder.Read(new MemoryStream(obj), "test", hit));

        Assert.Contains("total", error.Message);
    }

    [Fact]
    public void DecoderRejectsHitExtentBeyondStream()
    {
        byte[] body = SkeletonTestData.Body(new TestBone(0x11));
        byte[] obj = SkeletonTestData.Object(body);
        SkeletonHit hit = SkeletonTestData.Hit(obj) with
        {
            TotalSize = (uint)obj.Length + 1,
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkeletonDecoder.Read(new MemoryStream(obj), "test", hit));

        Assert.Contains($"outside the {obj.Length}-byte stream", error.Message);
        Assert.DoesNotContain("does not match scan total", error.Message);
    }

    [Fact]
    public void DecoderRejectsSameNameWrongBodyExtent()
    {
        byte[] objA = SkeletonTestData.Object(
            SkeletonTestData.Body(new TestBone(0x11)));
        byte[] objB = SkeletonTestData.Object(
            SkeletonTestData.Body(new TestBone(0x11), new TestBone(0x22, Parent: 0)));
        byte[] file = new byte[objA.Length + objB.Length];
        objA.CopyTo(file, 0);
        objB.CopyTo(file, objA.Length);
        SkeletonHit hit = SkeletonTestData.Hit(objA) with
        {
            TotalSize = (uint)objB.Length,
        };

        Assert.Throws<InvalidDataException>(
            () => SkeletonDecoder.Read(new MemoryStream(file), "test", hit));
    }
}
