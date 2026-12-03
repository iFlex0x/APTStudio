// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;
using AptStudio.Core.Meshes;

namespace AptStudio.Core.Tests.Meshes;

public sealed class MeshDataTests
{
    [Fact]
    public void ReadsRawPayload()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload());
        using MemoryStream stream = new(body);

        MeshData mesh = MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(11, mesh.Head.Version);
        Assert.Equal(MeshStorage.Raw, mesh.Head.Storage);
        MeshStream vertices = Assert.Single(mesh.Streams);
        Assert.Equal(4, vertices.VertexCount);
        Assert.Equal(32, vertices.Stride);
        MeshIndexSet indices = Assert.Single(mesh.IndexSets);
        Assert.Equal(6, indices.IndexCount);
    }

    [Fact]
    public void ReadsLz4Payload()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload(), lz4: true);
        using MemoryStream stream = new(body);

        MeshData mesh = MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(MeshStorage.Lz4, mesh.Head.Storage);
        Assert.Equal(4, mesh.Streams[0].VertexCount);
        Assert.Equal(6, mesh.IndexSets[0].IndexCount);
    }

    [Fact]
    public void BuildsGeometryFromFirstStream()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload(secondStream: true));
        using MemoryStream stream = new(body);

        MeshData mesh = MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body));
        MeshGeometry geometry = mesh.ToGeometry();

        Assert.Equal(2, mesh.Streams.Count);
        Assert.Equal(20, mesh.Streams[1].Stride);
        Assert.Equal(4, geometry.Positions.Length);
        Assert.Equal(new Vector3(0, 0, 0), geometry.Positions[0]);
        Assert.Equal(new Vector3(1, 1, 0), geometry.Positions[2]);
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3 }, geometry.Indices);
        Assert.Equal(Vector3.Zero, geometry.Min);
        Assert.Equal(new Vector3(1, 1, 0), geometry.Max);
    }

    [Fact]
    public void PreviewAppendsIndexedStreamsOnly()
    {
        // second stream has no index set, so it stays out of the preview
        byte[] body = MeshTestData.Body(MeshTestData.Payload(secondStream: true));
        using MemoryStream stream = new(body);
        MeshSurface surface = MeshDecoder.ReadSurface(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(4, surface.Geometry.Positions.Length);
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3 }, surface.Geometry.Indices);
        MeshDraw draw = Assert.Single(surface.Draws);
        Assert.Equal(0, draw.IndexOffset);
        Assert.Equal(6, draw.IndexCount);

        // both indexed streams are appended in set order with rebased indices
        byte[] splitBody = MeshTestData.Body(MeshTestData.SplitPayload());
        using MemoryStream splitStream = new(splitBody);
        MeshSurface split = MeshDecoder.ReadSurface(
            splitStream, "TEST.DPC", MeshTestData.Row(splitBody));

        Assert.Equal(7, split.Geometry.Positions.Length);
        Assert.Equal(new Vector3(2, 0, 0), split.Geometry.Positions[4]);
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6 }, split.Geometry.Indices);
        Assert.Equal(new Vector2(0.75f, 0.5f), split.Uvs[2]);
        Assert.Equal(new Vector2(0.75f, 0.875f), split.Uvs[4]);
        Assert.Equal(new Vector2(0.25f, 0.375f), split.Uvs[6]);
        Assert.Equal(2, split.Draws.Count);
        Assert.Equal(new MeshDraw(0, 6), split.Draws[0]);
        Assert.Equal(new MeshDraw(6, 3), split.Draws[1]);
        Assert.Equal(new Vector3(0, 0, 0), split.Geometry.Min);
        Assert.Equal(new Vector3(2, 2, 0), split.Geometry.Max);
    }

    [Fact]
    public void ParsedMultiSetMeshRejectsSingleGeometryProjection()
    {
        byte[] body = MeshTestData.Body(MeshTestData.SplitPayload());
        using MemoryStream stream = new(body);

        MeshData mesh = MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(2, mesh.IndexSets.Count);
        NotSupportedException error = Assert.Throws<NotSupportedException>(
            () => mesh.ToGeometry());
        Assert.Contains("2 index sets", error.Message);
        Assert.Contains("ToSurface", error.Message);
    }

    [Fact]
    public void SurfaceReadsHalfUvsAndCountedDependencies()
    {
        Vector2[] uvs =
        [
            new(0.25f, 0.5f),
            new(0.5f, 0.25f),
            new(0.75f, 0.5f),
            new(0.5f, 0.75f),
        ];
        ulong[] names = [0xAAAA000000000001, 0xBBBB000000000002];
        byte[] body = MeshTestData.Body(
            MeshTestData.Payload(uvs: uvs),
            linkSize: MeshTestData.MaterialLinkSize(names.Length),
            materialNames: names);
        using MemoryStream stream = new(body);

        MeshSurface surface = MeshDecoder.ReadSurface(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(uvs, surface.Uvs);
        Assert.Equal(names, surface.MaterialNames);
        Assert.Equal(4, surface.Geometry.Positions.Length);
    }

    [Fact]
    public void SurfaceKeepsGeometryWhenMaterialCountIsMalformed()
    {
        ulong[] names = [0xAAAA000000000001, 0xBBBB000000000002];
        byte[] body = MeshTestData.Body(
            MeshTestData.Payload(),
            linkSize: MeshTestData.MaterialLinkSize(names.Length),
            materialNames: names);
        BinaryPrimitives.WriteUInt32LittleEndian(
            body.AsSpan(MeshTestData.LinkBlock + 12), 1000);
        using MemoryStream stream = new(body);

        MeshSurface surface = MeshDecoder.ReadSurface(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(4, surface.Geometry.Positions.Length);
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3 }, surface.Geometry.Indices);
        Assert.Empty(surface.MaterialNames);
    }

    [Fact]
    public void SurfaceIgnoresNonRepeatingLeadingMaterial()
    {
        ulong[] names = [0xAAAA000000000001, 0xBBBB000000000002];
        byte[] body = MeshTestData.Body(
            MeshTestData.Payload(),
            linkSize: MeshTestData.MaterialLinkSize(names.Length),
            materialNames: names);
        BinaryPrimitives.WriteUInt64LittleEndian(
            body.AsSpan(MeshTestData.LinkBlock + 16 + (names.Length + 1) * 8), 0x1234);
        using MemoryStream stream = new(body);

        MeshSurface surface = MeshDecoder.ReadSurface(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(4, surface.Geometry.Positions.Length);
        Assert.Empty(surface.MaterialNames);
    }

    [Fact]
    public void CompactSurfaceHasNoUv()
    {
        byte[] body = MeshTestData.Body(MeshTestData.CompactPayload());
        using MemoryStream stream = new(body);

        MeshSurface surface = MeshDecoder.ReadSurface(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(4, surface.Geometry.Positions.Length);
        Assert.Equal(4, surface.Uvs.Length);
        Assert.All(surface.Uvs, uv =>
        {
            Assert.False(float.IsFinite(uv.X));
            Assert.False(float.IsFinite(uv.Y));
        });
        Assert.Empty(surface.MaterialNames);
    }

    [Fact]
    public void EmptySurfaceKeepsCountedNames()
    {
        ulong[] names = [0xCCCC000000000003];
        byte[] body = MeshTestData.Body(
            new byte[48],
            linkSize: MeshTestData.MaterialLinkSize(names.Length),
            materialNames: names);
        using MemoryStream stream = new(body);

        MeshSurface surface = MeshDecoder.ReadSurface(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Empty(surface.Geometry.Positions);
        Assert.Empty(surface.Geometry.Indices);
        Assert.Empty(surface.Uvs);
        Assert.Empty(surface.Draws);
        Assert.Equal(names, surface.MaterialNames);
    }

    [Fact]
    public void SurfaceSkipsLinkTailBytesBeyondCountedNames()
    {
        // largest measured link block; only the prefix and counted names may be read
        const int linkSize = 2_633_874;
        ulong[] names = [0xAAAA000000000001, 0xBBBB000000000002];
        byte[] body = MeshTestData.Body(
            MeshTestData.Payload(),
            linkSize: linkSize,
            materialNames: names);
        long tailStart = MeshTestData.LinkBlock + 16 + (names.Length + 1) * 8 + 8;
        using GuardedStream stream = new(body, tailStart, MeshTestData.LinkBlock + linkSize);

        MeshSurface surface = MeshDecoder.ReadSurface(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(4, surface.Geometry.Positions.Length);
        Assert.Equal(names, surface.MaterialNames);
    }

    [Fact]
    public void SurfaceRejectsMaterialCountOverMeasuredCap()
    {
        // 65 counted names is one over the measured maximum of 64 including the leading name
        ulong[] names = new ulong[64];
        for (int index = 0; index < names.Length; index++)
        {
            names[index] = 0xCCCC000000000000UL + (ulong)index;
        }

        byte[] body = MeshTestData.Body(
            MeshTestData.Payload(),
            linkSize: MeshTestData.MaterialLinkSize(names.Length),
            materialNames: names);
        using MemoryStream stream = new(body);

        MeshSurface surface = MeshDecoder.ReadSurface(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(4, surface.Geometry.Positions.Length);
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3 }, surface.Geometry.Indices);
        Assert.Empty(surface.MaterialNames);
    }

    private sealed class GuardedStream(byte[] body, long tailStart, long tailEnd) : MemoryStream(body)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            Guard(count);
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            Guard(buffer.Length);
            return base.Read(buffer);
        }

        private void Guard(int count)
        {
            if (Position < tailEnd && Position + count > tailStart)
            {
                throw new InvalidOperationException("read of the link tail");
            }
        }
    }

    [Fact]
    public void AppliesGroupVertexOffsets()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload(twoGroups: true));
        using MemoryStream stream = new(body);

        MeshData mesh = MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body));
        MeshIndexSet set = Assert.Single(mesh.IndexSets);
        Assert.Equal(2, set.Groups.Count);
        MeshGeometry geometry = mesh.ToGeometry();

        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, geometry.Indices);
        Assert.Equal(new Vector3(0, 0, 1), geometry.Positions[3]);
    }

    [Fact]
    public void ReadsWideIndices()
    {
        byte[] body = MeshTestData.Body(
            MeshTestData.Payload(twoGroups: true, wideIndices: true));
        using MemoryStream stream = new(body);

        MeshData mesh = MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body));
        MeshIndexSet set = Assert.Single(mesh.IndexSets);
        Assert.Equal(4, set.IndexSize);
        Assert.Equal(2, set.Groups.Count);
        MeshGeometry geometry = mesh.ToGeometry();

        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, geometry.Indices);
    }

    [Fact]
    public void RejectsUnknownIndexFormat()
    {
        byte[] payload = MeshTestData.Payload();
        BinaryPrimitives.WriteUInt16LittleEndian(
            payload.AsSpan(MeshTestData.IndexDescriptor + 6), 4);
        byte[] body = MeshTestData.Body(payload);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));
        Assert.Contains("format 4", error.Message);
    }

    [Fact]
    public void ReadsCompactPayload()
    {
        byte[] body = MeshTestData.Body(MeshTestData.CompactPayload());
        using MemoryStream stream = new(body);

        MeshData mesh = MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body));

        MeshStream vertices = Assert.Single(mesh.Streams);
        Assert.Equal(4, vertices.VertexCount);
        Assert.Equal(12, vertices.Stride);
        MeshIndexSet set = Assert.Single(mesh.IndexSets);
        Assert.Equal(6, set.IndexCount);
        MeshGeometry geometry = mesh.ToGeometry();
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3 }, geometry.Indices);
        Assert.Equal(new Vector3(1, 1, 0), geometry.Positions[2]);
    }

    [Fact]
    public void StreamedPrefixIsNotReinterpretedAsCompactFallback()
    {
        // This payload is valid compact geometry, but it also carries a
        // streamed first-stream header. Variant selection must keep it in the
        // streamed path and report the corrupt streamed table, not silently
        // accept the compact interpretation.
        byte[] payload = MeshTestData.CompactPayload();
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x14), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x18), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x1C), 32);
        byte[] body = MeshTestData.Body(payload);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));

        Assert.Contains("index set", error.Message);
    }

    [Fact]
    public void EmptyPayloadHasNoGeometry()
    {
        byte[] body = MeshTestData.Body(new byte[48]);
        using MemoryStream stream = new(body);

        MeshData mesh = MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Empty(mesh.Streams);
        Assert.Empty(mesh.IndexSets);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => mesh.ToGeometry());
        Assert.Contains("no geometry", error.Message);
    }

    [Fact]
    public void RejectsBrokenGroupTable()
    {
        byte[] payload = MeshTestData.Payload();
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(MeshTestData.GroupTable + 16), 5);
        byte[] body = MeshTestData.Body(payload);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));
        Assert.Contains("group", error.Message);
    }

    [Fact]
    public void RejectsBodyNameMismatch()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload(), name: 0x9999);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));
        Assert.Contains("body name", error.Message);
    }

    [Fact]
    public void RejectsRowEndMismatch()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload());
        using MemoryStream stream = new(body);
        var row = MeshTestData.Row(body) with { CompressedSize = (uint)body.Length + 1 };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", row));
        Assert.Contains("payload ends", error.Message);
    }

    [Theory]
    [InlineData((ushort)1)]
    [InlineData((ushort)13)]
    public void ReadsEveryMeasuredVersion(ushort version)
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload(), version: version);
        using MemoryStream stream = new(body);

        MeshData mesh = MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body));

        Assert.Equal(version, mesh.Head.Version);
        Assert.Equal(6, mesh.IndexSets[0].IndexCount);
    }

    [Fact]
    public void RejectsUnmeasuredVersion()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload(), version: 17);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));
        Assert.Contains("version 17", error.Message);
    }

    [Fact]
    public void RejectsIndexPastVertexCount()
    {
        byte[] payload = MeshTestData.Payload();
        payload[MeshTestData.IndexData] = 9;
        byte[] body = MeshTestData.Body(payload);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));
        Assert.Contains("index 0 is 9", error.Message);
    }

    [Fact]
    public void RejectsUnmeasuredPositionStride()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload(firstStride: 40));
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));
        Assert.Contains("stride 40", error.Message);
    }

    [Fact]
    public void RejectsTruncatedPayload()
    {
        byte[] payload = MeshTestData.Payload();
        byte[] body = MeshTestData.Body(payload[..^80]);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));
        Assert.Contains("needs", error.Message);
    }

    [Fact]
    public void RejectsOversizeLz4Body()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload(), lz4: true);
        uint huge = (uint)int.MaxValue + 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x28), huge);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(MeshTestData.PayloadOffset), huge);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));
        Assert.Contains("too large", error.Message);
    }

    [Fact]
    public void RejectsBodySizeAboveMeasuredCap()
    {
        const uint cap = 256u * 1024 * 1024;
        byte[] body = MeshTestData.Body(MeshTestData.Payload());
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x28), cap + 1);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));

        Assert.Contains("mesh", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"{cap + 1}", error.Message);
        Assert.Contains($"{cap}", error.Message);
    }

    [Fact]
    public void CapCheckAcceptsBodySizeAtMeasuredCap()
    {
        const uint cap = 256u * 1024 * 1024;
        byte[] body = MeshTestData.Body(MeshTestData.Payload());
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x28), cap);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));

        Assert.Contains("payload ends at", error.Message);
    }

    [Fact]
    public void RejectsLz4OutputBeyondBlockBound()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload(), lz4: true);
        const uint declared = 1_000_000;
        const uint stored = 9;
        byte[] tiny = body[..(MeshTestData.PayloadOffset + (int)stored)];
        BinaryPrimitives.WriteUInt32LittleEndian(tiny.AsSpan(0x28), declared);
        BinaryPrimitives.WriteUInt32LittleEndian(tiny.AsSpan(0x2C), stored);
        BinaryPrimitives.WriteUInt32LittleEndian(
            tiny.AsSpan(MeshTestData.PayloadOffset), declared);
        BinaryPrimitives.WriteUInt32LittleEndian(
            tiny.AsSpan(MeshTestData.PayloadOffset + 4), stored);
        using MemoryStream stream = new(tiny);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(tiny)));

        Assert.Contains("block bound", error.Message);
        Assert.Contains("1000000", error.Message);
    }

    [Fact]
    public void RejectsMissingIndexSetCount()
    {
        byte[] payload = MeshTestData.Payload()[..(0x18 + 20 + 4 * 32)];
        byte[] body = MeshTestData.Body(payload);
        using MemoryStream stream = new(body);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", MeshTestData.Row(body)));
        Assert.Contains("index set count", error.Message);
    }

    [Fact]
    public void RejectsNonMeshRow()
    {
        byte[] body = MeshTestData.Body(MeshTestData.Payload());
        using MemoryStream stream = new(body);
        var row = MeshTestData.Row(body) with { ClassHash = 0x1234 };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => MeshDecoder.Read(stream, "TEST.DPC", row));
        Assert.Contains("not Mesh_Z", error.Message);
    }

    [Fact]
    public void MeshGeometryFromOwnedTransfersTheArrayReferences()
    {
        Vector3[] positions = [new Vector3(1, 2, 3), new Vector3(4, 5, 6)];
        int[] indices = [0, 1, 1];
        Vector3 min = new(1, 2, 3);
        Vector3 max = new(4, 5, 6);

        MeshGeometry geometry = MeshGeometry.FromOwned(positions, indices, min, max);

        Assert.Same(positions, geometry.Positions);
        Assert.Same(indices, geometry.Indices);
    }

    [Fact]
    public void MeshGeometryConstructorSnapshotsArrayInputs()
    {
        Vector3[] positions = [new Vector3(1, 2, 3), new Vector3(4, 5, 6)];
        int[] indices = [0, 1, 1];
        MeshGeometry geometry = new(
            positions, indices, new Vector3(1, 2, 3), new Vector3(4, 5, 6));

        positions[0] = new Vector3(9, 9, 9);
        indices[0] = 1;

        Assert.NotSame(positions, geometry.Positions);
        Assert.NotSame(indices, geometry.Indices);
        Assert.Equal(new Vector3(1, 2, 3), geometry.Positions[0]);
        Assert.Equal(0, geometry.Indices[0]);
    }

    [Fact]
    public void CraftedProjectionAcceptsTheParserShape()
    {
        MeshData mesh = CraftedMesh();

        MeshGeometry geometry = mesh.ToGeometry();
        MeshSurface surface = mesh.ToSurface([0xAAUL]);

        Assert.Equal(4, geometry.Positions.Length);
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3 }, geometry.Indices);
        Assert.Equal(geometry.Positions, surface.Geometry.Positions);
        Assert.Equal(geometry.Indices, surface.Geometry.Indices);
        Assert.Equal(4, surface.Uvs.Length);
        MeshDraw draw = Assert.Single(surface.Draws);
        Assert.Equal(new MeshDraw(0, 6), draw);
        Assert.Equal(new[] { 0xAAUL }, surface.MaterialNames);
    }

    [Fact]
    public void CraftedMultiSetProjectionAcceptsTheParserShape()
    {
        MeshData mesh = CraftedMultiSetMesh();

        MeshSurface surface = mesh.ToSurface([0xAAUL]);

        Assert.Equal(8, surface.Geometry.Positions.Length);
        Assert.Equal(8, surface.Uvs.Length);
        Assert.Equal(
            new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 },
            surface.Geometry.Indices);
        Assert.Equal(
            new[] { new MeshDraw(0, 6), new MeshDraw(6, 6) },
            surface.Draws);
        Assert.Equal(new[] { 0xAAUL }, surface.MaterialNames);
    }

    [Fact]
    public void RejectsMultipleIndexSetsAsUnsupportedGeometry()
    {
        MeshData mesh = CraftedMultiSetMesh();

        NotSupportedException error = Assert.Throws<NotSupportedException>(
            () => mesh.ToGeometry());

        Assert.Contains("2 index sets", error.Message);
        Assert.Contains("ToSurface", error.Message);
    }

    [Fact]
    public void CraftedMultiSetProjectionRejectsSecondStreamPastPayload()
    {
        MeshData mesh = CraftedMultiSetMesh();
        MeshData overrun = mesh with
        {
            Streams = [mesh.Streams[0], mesh.Streams[1] with { VertexCount = 5 }],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => overrun.ToSurface([]));

        Assert.Contains("mesh stream 1 ends at 288", error.Message);
        Assert.Contains("payload is 280 bytes", error.Message);
    }

    [Fact]
    public void CraftedMultiSetProjectionRejectsIndexPastSecondGroup()
    {
        MeshData mesh = CraftedMultiSetMesh();
        byte[] payload = (byte[])mesh.Payload.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(268), 9);
        MeshData poisoned = mesh with { Payload = payload };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => poisoned.ToSurface([]));

        // ReadIndices reports the index within the set, not the projected array.
        Assert.Contains("mesh index 0 is 9", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsIndexSetsWithoutStreams()
    {
        MeshData mesh = CraftedMesh() with { Streams = [] };

        InvalidDataException surfaceError = Assert.Throws<InvalidDataException>(
            () => mesh.ToSurface([]));
        InvalidDataException geometryError = Assert.Throws<InvalidDataException>(
            () => mesh.ToGeometry());

        Assert.Contains("index sets but no vertex streams", surfaceError.Message);
        Assert.Contains("no geometry", geometryError.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsStreamsWithoutIndexSets()
    {
        MeshData mesh = CraftedMesh() with { IndexSets = [] };

        InvalidDataException surfaceError = Assert.Throws<InvalidDataException>(
            () => mesh.ToSurface([]));
        InvalidDataException geometryError = Assert.Throws<InvalidDataException>(
            () => mesh.ToGeometry());

        Assert.Contains("no index set", surfaceError.Message);
        Assert.Contains("no index set", geometryError.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsMoreIndexSetsThanStreams()
    {
        MeshData mesh = CraftedMesh();
        MeshData mismatched = mesh with
        {
            IndexSets = [mesh.IndexSets[0], mesh.IndexSets[0]],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => mismatched.ToSurface([]));

        Assert.Contains("2 index sets but 1 vertex streams", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsMissingStreamVertices()
    {
        MeshData mesh = CraftedMesh();
        MeshData empty = mesh with { Streams = [mesh.Streams[0] with { VertexCount = 0 }] };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => empty.ToGeometry());

        Assert.Contains("mesh stream 0 has 0 vertices", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsUnmeasuredStride()
    {
        MeshData mesh = CraftedMesh();
        MeshData narrow = mesh with { Streams = [mesh.Streams[0] with { Stride = 8 }] };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => narrow.ToGeometry());

        Assert.Contains("stride 8 is out of range", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsStreamPastPayload()
    {
        MeshData mesh = CraftedMesh();
        MeshData overrun = mesh with { Streams = [mesh.Streams[0] with { VertexCount = 5 }] };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => overrun.ToGeometry());

        Assert.Contains("ends at 160", error.Message);
        Assert.Contains("payload is 140 bytes", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsNegativeDataOffset()
    {
        MeshData mesh = CraftedMesh();
        MeshData negative = mesh with
        {
            IndexSets = [mesh.IndexSets[0] with { DataOffset = -1 }],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => negative.ToGeometry());

        Assert.Contains("data offset -1 is negative", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsNonTriangleIndexCount()
    {
        MeshData mesh = CraftedMesh();
        MeshData notTriangles = mesh with
        {
            IndexSets = [mesh.IndexSets[0] with { IndexCount = 5 }],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => notTriangles.ToGeometry());

        Assert.Contains("count 5 is not a triangle list", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsUnmeasuredIndexSize()
    {
        MeshData mesh = CraftedMesh();
        MeshData oddSize = mesh with
        {
            IndexSets = [mesh.IndexSets[0] with { IndexSize = 3 }],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => oddSize.ToGeometry());

        Assert.Contains("size 3 is not measured", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsIncompleteGroupCoverage()
    {
        MeshData mesh = CraftedMesh();
        MeshData uncovered = mesh with
        {
            IndexSets = [mesh.IndexSets[0] with { Groups = [] }],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => uncovered.ToGeometry());

        Assert.Contains("cover 0 of 6 indices", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsGroupIndexOverrun()
    {
        MeshData mesh = CraftedMesh();
        MeshGroup group = mesh.IndexSets[0].Groups[0];
        MeshData overrun = mesh with
        {
            IndexSets = [mesh.IndexSets[0] with { Groups = [group with { FaceCount = 3 }] }],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => overrun.ToGeometry());

        Assert.Contains("overruns the index set", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsGroupVertexOffsetMismatch()
    {
        MeshData mesh = CraftedMesh();
        MeshGroup group = mesh.IndexSets[0].Groups[0];
        MeshData shifted = mesh with
        {
            IndexSets = [mesh.IndexSets[0] with { Groups = [group with { VertexOffset = 1 }] }],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => shifted.ToGeometry());

        Assert.Contains("vertex offset 1 != 0", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsIndexPastGroupVertexCount()
    {
        MeshData mesh = CraftedMesh();
        byte[] payload = (byte[])mesh.Payload.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(128), 9);
        MeshData poisoned = mesh with { Payload = payload };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => poisoned.ToGeometry());

        Assert.Contains("mesh index 0 is 9", error.Message);
    }

    [Fact]
    public void RejectsMissingPayloadAtConstruction()
    {
        MeshData mesh = CraftedMesh();

        Assert.Throws<ArgumentNullException>(() => mesh with { Payload = null! });
    }

    [Fact]
    public void RejectsNullListsAtConstruction()
    {
        MeshData mesh = CraftedMesh();

        Assert.Throws<ArgumentNullException>(() => mesh with { Streams = null! });
        Assert.Throws<ArgumentNullException>(() => mesh with { IndexSets = null! });
    }

    [Fact]
    public void CraftedProjectionRejectsNullElements()
    {
        MeshData mesh = CraftedMesh();

        InvalidDataException streamError = Assert.Throws<InvalidDataException>(
            () => (mesh with { Streams = [null!] }).ToGeometry());
        InvalidDataException setError = Assert.Throws<InvalidDataException>(
            () => (mesh with { IndexSets = [null!] }).ToGeometry());
        InvalidDataException groupError = Assert.Throws<InvalidDataException>(
            () => (mesh with
            {
                IndexSets = [mesh.IndexSets[0] with { Groups = [null!] }],
            }).ToGeometry());

        Assert.Contains("stream 0 is missing", streamError.Message);
        Assert.Contains("index set 0 is missing", setError.Message);
        Assert.Contains("group 0 is missing", groupError.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsIndexSetPastPayload()
    {
        MeshData mesh = CraftedMesh();
        MeshData overrun = mesh with
        {
            IndexSets = [mesh.IndexSets[0] with { DataOffset = 135 }],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => overrun.ToGeometry());

        Assert.Contains("ends at 147", error.Message);
        Assert.Contains("payload is 140 bytes", error.Message);
    }

    [Fact]
    public void CraftedProjectionRejectsGroupVertexCoverageOverflow()
    {
        MeshData mesh = CraftedMesh();
        MeshGroup group = mesh.IndexSets[0].Groups[0];
        MeshData covered = mesh with
        {
            IndexSets = [mesh.IndexSets[0] with { Groups = [group with { VertexCount = 5 }] }],
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => covered.ToGeometry());

        Assert.Contains("cover more than 4 vertices", error.Message);
    }

    [Fact]
    public void ParseAdoptsPayloadWithoutCopy()
    {
        MeshData template = CraftedMesh();
        byte[] payload = new byte[0x18];

        MeshData parsed = MeshData.Parse(template.Head, payload, "TEST");

        Assert.Same(payload, parsed.Payload);
    }

    [Fact]
    public void ConstructorSnapshotsMeshCollectionsAndPayload()
    {
        MeshData template = CraftedMesh();
        List<MeshStream> streams = [.. template.Streams];
        List<MeshIndexSet> sets = [.. template.IndexSets];
        byte[] payload = (byte[])template.Payload.Clone();

        MeshData copy = new(
            Head: template.Head,
            Streams: streams,
            IndexSets: sets,
            Payload: payload);
        MeshStream firstStream = copy.Streams[0];
        MeshIndexSet firstSet = copy.IndexSets[0];
        streams.Clear();
        sets.Clear();
        payload[0] = 0xFF;

        Assert.Same(firstStream, Assert.Single(copy.Streams));
        Assert.Same(firstSet, Assert.Single(copy.IndexSets));
        Assert.Equal(0, copy.Payload[0]);
        Assert.True(Assert.IsAssignableFrom<IList<MeshStream>>(copy.Streams).IsReadOnly);
        Assert.True(Assert.IsAssignableFrom<IList<MeshIndexSet>>(copy.IndexSets).IsReadOnly);
        Assert.True(
            Assert.IsAssignableFrom<IList<MeshGroup>>(copy.IndexSets[0].Groups).IsReadOnly);
    }

    [Fact]
    public void WithExpressionSnapshotsMeshCollectionsAndPayload()
    {
        MeshData mesh = CraftedMesh();
        List<MeshStream> streams = [mesh.Streams[0]];
        byte[] payload = (byte[])mesh.Payload.Clone();
        payload[128] = 0xFF;

        MeshData changed = mesh with { Streams = streams, Payload = payload };
        streams.Clear();
        payload[128] = 0;

        Assert.Single(changed.Streams);
        Assert.Equal(0xFF, changed.Payload[128]);
    }

    [Fact]
    public void ConstructorSnapshotsMeshGeometryArrays()
    {
        Vector3[] positions = [new Vector3(1, 2, 3)];
        int[] indices = [0, 0, 0];

        MeshGeometry geometry = new(
            Positions: positions,
            Indices: indices,
            Min: positions[0],
            Max: positions[0]);
        positions[0] = new Vector3(9, 9, 9);
        indices[0] = 9;

        Assert.Equal(new Vector3(1, 2, 3), geometry.Positions[0]);
        Assert.Equal(0, geometry.Indices[0]);
    }

    [Fact]
    public void ConstructorSnapshotsMeshSurfaceCollections()
    {
        MeshGeometry geometry = new(
            Positions: [new Vector3(1, 2, 3)],
            Indices: [0, 0, 0],
            Min: new Vector3(1, 2, 3),
            Max: new Vector3(1, 2, 3));
        Vector2[] uvs = [new Vector2(0.25f, 0.5f)];
        MeshDraw[] draws = [new MeshDraw(0, 3)];
        ulong[] names = [0xAA];

        MeshSurface surface = new(
            Geometry: geometry,
            Uvs: uvs,
            Draws: draws,
            MaterialNames: names);
        uvs[0] = new Vector2(9, 9);
        draws[0] = new MeshDraw(6, 3);
        names[0] = 0xBB;

        Assert.Equal(new Vector2(0.25f, 0.5f), surface.Uvs[0]);
        Assert.Equal(new MeshDraw(0, 3), Assert.Single(surface.Draws));
        Assert.Equal(0xAAUL, Assert.Single(surface.MaterialNames));
        Assert.True(Assert.IsAssignableFrom<IList<MeshDraw>>(surface.Draws).IsReadOnly);
        Assert.True(
            Assert.IsAssignableFrom<IList<ulong>>(surface.MaterialNames).IsReadOnly);
    }

    private static MeshData CraftedMultiSetMesh()
    {
        byte[] payload = new byte[280];
        for (int set = 0; set < 2; set++)
        {
            int at = 256 + set * 12;
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 4), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 6), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 8), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 10), 3);
        }

        return new MeshData(
            new MeshHead(0x1234, 0, 0, 0, 0, 11, MeshStorage.Raw, 0),
            [
                new MeshStream(4, 32, 0, 0, 0),
                new MeshStream(4, 32, 0, 0, 128),
            ],
            [
                new MeshIndexSet(6, 2, 0, 0, 256, [new MeshGroup(4, 0, 2, 0, 0)]),
                new MeshIndexSet(6, 2, 0, 0, 268, [new MeshGroup(4, 0, 2, 0, 0)]),
            ],
            payload);
    }

    private static MeshData CraftedMesh()
    {
        byte[] payload = new byte[140];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(128), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(130), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(132), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(134), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(136), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(138), 3);
        return new MeshData(
            new MeshHead(0x1234, 0, 0, 0, 0, 11, MeshStorage.Raw, 0),
            [new MeshStream(4, 32, 0, 0, 0)],
            [
                new MeshIndexSet(
                    IndexCount: 6,
                    IndexSize: 2,
                    Flags: 0,
                    Hash: 0,
                    DataOffset: 128,
                    Groups: [new MeshGroup(4, 0, 2, 0, 0)]),
            ],
            payload);
    }
}
