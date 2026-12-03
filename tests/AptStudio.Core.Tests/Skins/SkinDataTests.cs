// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;
using AptStudio.Core.Skins;

namespace AptStudio.Core.Tests.Skins;

public sealed class SkinDataTests
{
    [Fact]
    public void ParsesTwoParts()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(3, 16, 0xAA, new[] { 0x1234UL }, SkinTestData.Weights16(3)),
            new TestPart(2, 12, 0xBB, Array.Empty<ulong>(), SkinTestData.Rigid(2)));
        SkinHead head = SkinHead.Parse(SkinTestData.Header(0x5678), "test");
        SkinData skin = SkinData.Parse(head, body, "test", hash => hash switch
        {
            0x1000 => 3,
            0x1001 => 2,
            _ => null,
        });

        Assert.Equal(2, skin.MeshLinks.Length);
        Assert.Equal(0x1001UL, skin.MeshLinks[1]);
        Assert.Equal(2, skin.Parts.Length);
        Assert.Equal(3, skin.Parts[0].VertexCount);
        Assert.Equal(16, skin.Parts[0].Stride);
        Assert.Equal(0xAAUL, skin.Parts[0].StreamHash);
        Assert.Equal(0x1234UL, skin.Parts[0].MaterialHash);
        Assert.Equal(1, skin.Parts[0].PacketCount);
        Assert.True(skin.Parts[0].PacketsParsed);
        Assert.Equal(0UL, skin.Parts[1].MaterialHash);
        Assert.False(skin.Parts[1].PacketsParsed);
        Assert.Equal(2, skin.Bones.Length);
        Assert.Equal(0x2000UL, skin.Bones[0].NameHash);
        Assert.Equal(1, skin.Bones[1].Index);
    }

    [Fact]
    public void ReadsBoneTablePastLookalikeCount()
    {
        // three slots in order make the middle slot's index look like a one-bone table
        byte[] body = SkinTestData.Body(
            new TestPart(1, 16, 0xAA, new[] { 1UL }, SkinTestData.Weights16(1)),
            new TestPart(1, 16, 0xBB, new[] { 2UL }, SkinTestData.Weights16(1)),
            new TestPart(1, 16, 0xCC, new[] { 3UL }, SkinTestData.Weights16(1)));
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 1);

        Assert.Equal(3, skin.Bones.Length);
        Assert.Equal(new[] { 0, 1, 2 }, skin.Bones.Select(bone => bone.Index));
        Assert.Equal(
            new ulong[] { 0x2000, 0x2001, 0x2002 },
            skin.Bones.Select(bone => bone.NameHash));
    }

    [Fact]
    public void ReadsSkinPacketSignaturesInOrder()
    {
        ulong[] packets = [0x1111111111111111, 0x2222222222222222, 0x3333333333333333];
        byte[] body = SkinTestData.Body(
            new TestPart(3, 16, 0xAA, packets, SkinTestData.Weights16(3)));
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 3);

        SkinPart part = skin.Parts[0];
        Assert.Equal(packets, skin.ReadMaterialSignatures(part));
        Assert.Equal(packets[0], part.MaterialHash);
        Assert.Equal(3, part.PacketCount);
        Assert.Equal(3, skin.ReadWeights(part).VertexCount);
    }

    [Fact]
    public void FirstPartWithoutPacketsHasNoSignatures()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(2, 12, 0xAA, Array.Empty<ulong>(), SkinTestData.Rigid(2)));
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 2);

        SkinPart part = skin.Parts[0];
        Assert.False(part.PacketsParsed);
        Assert.Equal(0, part.PacketCount);
        Assert.Equal(0UL, part.MaterialHash);
        Assert.Equal(0, part.PacketOffset);
        Assert.Empty(skin.ReadMaterialSignatures(part));
    }

    [Fact]
    public void ReadsPacketPartWithoutMeshVertexCount()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(2, 16, 0xAA, new[] { 0x4444UL }, SkinTestData.Weights16(2)));
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => null);

        SkinPart part = skin.Parts[0];
        Assert.Equal(2, part.VertexCount);
        Assert.True(part.PacketsParsed);
        Assert.Equal(new ulong[] { 0x4444 }, skin.ReadMaterialSignatures(part));
    }

    [Fact]
    public void ReturnsNoSkinPacketSignaturesWithoutPackets()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(3, 16, 0xAA, new[] { 0x1111UL }, SkinTestData.Weights16(3)),
            new TestPart(2, 12, 0xBB, Array.Empty<ulong>(), SkinTestData.Rigid(2)));
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", hash => hash switch
            {
                0x1000 => 3,
                0x1001 => 2,
                _ => null,
            });

        SkinPart part = skin.Parts[1];
        Assert.False(part.PacketsParsed);
        Assert.Equal(0UL, part.MaterialHash);
        Assert.Empty(skin.ReadMaterialSignatures(part));
    }

    [Fact]
    public void ReadsFourInfluences()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(2, 16, 0xAA, new[] { 0x1234UL }, SkinTestData.Weights16(2, 5)));
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 2);

        SkinWeightBuffer weights = skin.ReadWeights(skin.Parts[0]);
        Assert.Equal(2, weights.VertexCount);
        Assert.Equal(16, weights.Stride);
        Assert.Equal(new ushort[] { 5, 6, 0, 0 }, weights.Indices.Take(4));
        Assert.Equal(new ushort[] { 0x3FFF, 0xBFFF, 0, 0 }, weights.Weights.Take(4));
    }

    [Fact]
    public void ReadsEightInfluences()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(1, 32, 0xAA, new[] { 0x1234UL }, SkinTestData.Weights32(1, 9)));
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 1);

        SkinWeightBuffer weights = skin.ReadWeights(skin.Parts[0]);
        Assert.Equal(32, weights.Stride);
        Assert.Equal(8, weights.Indices.Length);
        Assert.Equal(9, weights.Indices[0]);
        Assert.Equal(16, weights.Indices[7]);
        Assert.Equal(8, weights.Weights.Length);
        Assert.All(weights.Weights, value => Assert.Equal(0x2000, value));
    }

    [Fact]
    public void ReadsRigidBinding()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(2, 12, 0xAA, new[] { 0x1234UL }, SkinTestData.Rigid(2, 4)));
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 2);

        SkinWeightBuffer weights = skin.ReadWeights(skin.Parts[0]);
        Assert.Equal(12, weights.Stride);
        Assert.Equal(new ushort[] { 4, 4 }, weights.Indices);
        Assert.Empty(weights.Weights);
    }

    [Fact]
    public void SkipsPartsWithoutGeometry()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(3, 16, 0xAA, new[] { 1UL }, SkinTestData.Weights16(3)),
            new TestPart(0, 0, 0, Array.Empty<ulong>(), Array.Empty<byte>()),
            new TestPart(2, 16, 0xCC, new[] { 3UL }, SkinTestData.Weights16(2)));
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", hash => hash switch
            {
                0x1000 => 3,
                0x1001 => 0,
                0x1002 => 2,
                _ => null,
            });

        Assert.Equal(3, skin.Parts.Length);
        Assert.Equal(0, skin.Parts[1].VertexCount);
        Assert.Equal(2, skin.Parts[2].VertexCount);
        Assert.Equal(0xCCUL, skin.Parts[2].StreamHash);
    }

    [Fact]
    public void RejectsMissingVertexBlock()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(3, 16, 0xAA, new[] { 1UL }, SkinTestData.Weights16(3)));
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinData.Parse(
                SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 4));
        Assert.Contains("no vertex block with 4 vertices", error.Message);
    }

    [Fact]
    public void RejectsBadMeshCount()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(3, 16, 0xAA, new[] { 1UL }, SkinTestData.Weights16(3)));
        BinaryPrimitives.WriteInt32LittleEndian(body, 0);
        Assert.Throws<InvalidDataException>(
            () => SkinData.Parse(
                SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 3));
    }

    [Fact]
    public void RejectsWrappedVertexExtent()
    {
        SkinData skin = SimpleSkin(2, 12);

        SkinPart part = skin.Parts[0] with
        {
            DataOffset = 0x20,
            VertexCount = 0x4000_0001,
            Stride = 16,
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => skin.ReadWeights(part));
        Assert.Contains("part 0", error.Message);
    }

    [Fact]
    public void RejectsWrappedDataOffset()
    {
        SkinData skin = SimpleSkin(2, 12);

        SkinPart part = skin.Parts[0] with
        {
            DataOffset = int.MaxValue - 8,
            VertexCount = 2,
            Stride = 16,
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => skin.ReadWeights(part));
        Assert.Contains("part 0", error.Message);
    }

    [Fact]
    public void AcceptsExactBodyEnd()
    {
        byte[] body = BodyEndingAtPart(2, 12);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 2);

        SkinPart part = skin.Parts[0];
        Assert.Equal(body.Length, part.DataOffset + part.VertexCount * part.Stride);
        SkinWeightBuffer weights = skin.ReadWeights(part);
        Assert.Equal(2, weights.VertexCount);
        Assert.Equal(new ushort[] { 4, 4 }, weights.Indices);
        Assert.Empty(skin.Bones);
    }

    [Fact]
    public void ReadWeightsRejectsCraftedNegativeVertexCount()
    {
        SkinData skin = SimpleSkin(2, 12);
        SkinPart part = skin.Parts[0] with { VertexCount = -1 };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => skin.ReadWeights(part));

        Assert.Contains("vertex count -1 is negative", error.Message);
    }

    [Fact]
    public void ReadWeightsReturnsEmptyForAZeroVertexPart()
    {
        SkinData skin = SimpleSkin(2, 12);
        SkinPart part = skin.Parts[0] with { VertexCount = 0 };

        SkinWeightBuffer weights = skin.ReadWeights(part);

        Assert.Equal(0, weights.VertexCount);
        Assert.Equal(0, weights.Stride);
        Assert.Empty(weights.Indices);
        Assert.Empty(weights.Weights);
    }

    [Fact]
    public void ReadWeightsRejectsCraftedPartWithoutDataOffset()
    {
        SkinData skin = SimpleSkin(2, 12);
        SkinPart part = skin.Parts[0] with { DataOffset = 0 };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => skin.ReadWeights(part));

        Assert.Contains("2 vertices have no data offset", error.Message);
    }

    [Fact]
    public void ReadWeightsRejectsCraftedUnmeasuredStride()
    {
        SkinData skin = SimpleSkin(2, 12);
        SkinPart part = skin.Parts[0] with { Stride = 20 };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => skin.ReadWeights(part));

        Assert.Contains("stride 20 is not measured", error.Message);
    }

    [Fact]
    public void ReadWeightsRejectsMissingPart()
    {
        SkinData skin = SimpleSkin(2, 12);

        Assert.Throws<ArgumentNullException>(() => skin.ReadWeights(null!));
    }

    private static SkinData SimpleSkin(int vertices, int stride)
    {
        byte[] body = SkinTestData.Body(
            new TestPart(
                vertices,
                stride,
                0xAA,
                Array.Empty<ulong>(),
                stride == 16
                    ? SkinTestData.Weights16(vertices)
                    : SkinTestData.Rigid(vertices)));
        return SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => vertices);
    }

    private static byte[] BodyEndingAtPart(int vertices, int stride)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        writer.Write(1u);
        writer.Write(0x1000UL);
        writer.Write(1u);
        writer.Write((uint)vertices);
        writer.Write((uint)stride);
        writer.Write(SkinTestData.VertexFlags);
        writer.Write(0xAAUL);
        writer.Write(stride == 16
            ? SkinTestData.Weights16(vertices)
            : SkinTestData.Rigid(vertices, 4));
        writer.Flush();
        return stream.ToArray();
    }
}
