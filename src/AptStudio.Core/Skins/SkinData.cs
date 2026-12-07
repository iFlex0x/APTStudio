// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using AptStudio.Core.Meshes;

namespace AptStudio.Core.Skins;

public sealed record SkinPart(
    int Index,
    ulong MeshHash,
    int VertexCount,
    int Stride,
    ulong StreamHash,
    ulong MaterialHash,
    int PacketCount,
    bool PacketsParsed,
    int DataOffset)
{
    internal int PacketOffset { get; init; }

    internal ImmutableArray<ulong> PacketSignatures { get; init; } = [];

    internal ImmutableArray<int> SplitWeightCounts { get; init; } = [];
}

public sealed record SkinBone(ulong NameHash, int Index);

public sealed record SkinWeightBuffer(
    int VertexCount,
    int Stride,
    ushort[] Indices,
    ushort[] Weights);

public sealed class SkinData
{
    private const int MaxMeshes = 1000;
    private const int MaxParts = 1000;
    private const int MaxPackets = 64;
    private const int MaxBones = 4000;
    private const int MaxBoneSlot = 4096;
    private const int MaxVertexCount = 500_000;
    private const int MaxPacketTableBytes = 1 << 20;
    private const uint VertexFlags = 0x00200102;

    private readonly byte[] _body;

    private SkinData(
        SkinHead head,
        ulong[] meshLinks,
        SkinPart[] parts,
        SkinBone[] bones,
        byte[] body)
    {
        Head = head;
        MeshLinks = ImmutableCollectionsMarshal.AsImmutableArray(meshLinks);
        Parts = ImmutableCollectionsMarshal.AsImmutableArray(parts);
        Bones = ImmutableCollectionsMarshal.AsImmutableArray(bones);
        _body = body;
    }

    public SkinHead Head { get; }

    public ImmutableArray<ulong> MeshLinks { get; }

    public ImmutableArray<SkinPart> Parts { get; }

    public ImmutableArray<SkinBone> Bones { get; }

    public int SkinnedParts => Parts.Count(part => part.VertexCount > 0);

    public static SkinData Parse(
        SkinHead head,
        byte[] body,
        string source,
        Func<ulong, int?> vertexCount) =>
        Parse(head, body, source, vertexCount, default);

    public static SkinData Parse(
        SkinHead head,
        byte[] body,
        string source,
        Func<ulong, int?> vertexCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        cancellationToken.ThrowIfCancellationRequested();
        return ParseOwned(head, (byte[])body.Clone(), source, vertexCount, cancellationToken);
    }

    internal static SkinData ParseOwned(
        SkinHead head,
        byte[] body,
        string source,
        Func<ulong, int?> vertexCount,
        CancellationToken cancellationToken,
        Func<ulong, MeshSkinShape?>? meshShape = null)
    {
        ArgumentNullException.ThrowIfNull(vertexCount);

        if (body.Length < 12)
        {
            throw new InvalidDataException($"{source}: skin body is {body.Length} bytes.");
        }

        int meshCount = BinaryPrimitives.ReadInt32LittleEndian(body);
        if (meshCount is < 1 or > MaxMeshes)
        {
            throw new InvalidDataException($"{source}: mesh count {meshCount} is out of range.");
        }

        long linksEnd = 4L + (long)meshCount * 8;
        if (linksEnd + 4 > body.Length)
        {
            throw new InvalidDataException(
                $"{source}: {meshCount} mesh links do not fit in {body.Length} bytes.");
        }

        ulong[] links = new ulong[meshCount];
        for (int i = 0; i < meshCount; i++)
        {
            links[i] = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(4 + i * 8));
        }

        int partCount = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan((int)linksEnd));
        if (partCount is < 1 or > MaxParts || partCount > meshCount)
        {
            throw new InvalidDataException(
                $"{source}: part count {partCount} is out of range for {meshCount} meshes.");
        }

        int cursor = (int)linksEnd + 4;
        SkinPart[] parts = new SkinPart[partCount];
        for (int p = 0; p < partCount; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong link = links[p];
            MeshSkinShape? shape = meshShape?.Invoke(link);
            ImmutableArray<int> splitCounts = shape?.SplitVertexCounts ?? [];
            int? expected = shape is null
                ? vertexCount(link)
                : splitCounts.IsEmpty ? shape.VertexCount : splitCounts[0];
            if (expected == 0)
            {
                parts[p] = new SkinPart(p, link, 0, 0, 0, 0, 0, false, 0);
                continue;
            }

            int block = FindVertexBlock(
                body, cursor, expected, out int count, out int stride, out ulong stream,
                cancellationToken);
            if (block < 0)
            {
                throw new InvalidDataException(
                    $"{source}: no vertex block with {expected} vertices for mesh 0x{link:X16}.");
            }

            int dataOffset = block + 20;
            int end = dataOffset + count * stride;
            if (!splitCounts.IsEmpty)
            {
                end = ReadSplitWeightExtent(
                    body, block, end, splitCounts, stride, stream, $"{source} part {p} mesh 0x{link:X16}");
                count = shape!.VertexCount;
            }

            bool packets = TryReadPackets(
                body, block, cursor, out int packetCount, out ulong material, out int packetOffset,
                out ulong[] signatures,
                splitCounts.IsEmpty ? null : shape!.DrawIndexSets,
                splitCounts.IsEmpty ? 1 : splitCounts.Length,
                shape?.DrawCount ?? 0);
            parts[p] = new SkinPart(
                p, link, count, stride, stream, material, packetCount, packets, dataOffset)
            {
                PacketOffset = packets ? packetOffset : 0,
                PacketSignatures = packets
                    ? ImmutableCollectionsMarshal.AsImmutableArray(signatures)
                    : [],
                SplitWeightCounts = splitCounts,
            };
            cursor = end;
        }

        return new SkinData(head, links, parts, ReadBones(body, cursor), body);
    }

    public SkinWeightBuffer ReadWeights(SkinPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (part.VertexCount < 0)
        {
            throw new InvalidDataException(
                $"part {part.Index}: vertex count {part.VertexCount} is negative.");
        }

        if (part.VertexCount == 0)
        {
            return new SkinWeightBuffer(0, 0, Array.Empty<ushort>(), Array.Empty<ushort>());
        }

        // A parsed part with vertices always has a positive data offset; a zero or
        // negative offset is a crafted record, not an empty part.
        if (part.DataOffset <= 0)
        {
            throw new InvalidDataException(
                $"part {part.Index}: {part.VertexCount} vertices have no data offset.");
        }

        if (part.Stride is not (12 or 16 or 32))
        {
            throw new InvalidDataException($"part {part.Index}: stride {part.Stride} is not measured.");
        }

        long end = part.DataOffset + (long)part.VertexCount * part.Stride
            + 20L * Math.Max(0, part.SplitWeightCounts.Length - 1);
        if (end > _body.Length)
        {
            throw new InvalidDataException(
                $"part {part.Index}: vertex data ends at {end}, body is {_body.Length} bytes.");
        }

        if (!part.SplitWeightCounts.IsEmpty && part.SplitWeightCounts.Sum() != part.VertexCount)
        {
            throw new InvalidDataException($"part {part.Index}: split weight counts do not match the geometry.");
        }

        bool rigid = part.Stride == 12;
        int influences = rigid ? 1 : part.Stride / 4;
        ushort[] indices = new ushort[part.VertexCount * influences];
        ushort[] weights = rigid ? [] : new ushort[indices.Length];
        int at = part.DataOffset;
        int vertex = 0;
        if (part.SplitWeightCounts.IsEmpty)
        {
            ReadBlock(part.VertexCount);
        }
        else
        {
            foreach (int count in part.SplitWeightCounts)
            {
                ReadBlock(count);
                at += 20; // Next indexed stream starts with another weight header.
            }
        }

        return new SkinWeightBuffer(part.VertexCount, part.Stride, indices, weights);

        void ReadBlock(int count)
        {
            for (int endVertex = vertex + count; vertex < endVertex; vertex++, at += part.Stride)
            {
                ReadOnlySpan<byte> data = _body.AsSpan(at, part.Stride);
                if (rigid)
                {
                    uint rawIndex = BinaryPrimitives.ReadUInt32LittleEndian(data);
                    if (rawIndex > ushort.MaxValue)
                    {
                        throw new InvalidDataException(
                            $"part {part.Index}: vertex {vertex} bone index {rawIndex} does not fit UInt16.");
                    }

                    indices[vertex] = (ushort)rawIndex;
                    continue;
                }

                for (int j = 0; j < influences; j++)
                {
                    indices[vertex * influences + j] = BinaryPrimitives.ReadUInt16LittleEndian(data[(j * 2)..]);
                    weights[vertex * influences + j] = BinaryPrimitives.ReadUInt16LittleEndian(
                        data[(part.Stride / 2 + j * 2)..]);
                }
            }
        }
    }

    private static int ReadSplitWeightExtent(
        byte[] body, int block, int end, ImmutableArray<int> counts, int stride, ulong stream, string source)
    {
        if (BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(block - 4)) != counts.Length)
        {
            throw new InvalidDataException($"{source}: weight block count does not match the {counts.Length} index sets.");
        }

        for (int set = 1; set < counts.Length; set++)
        {
            long next = end + 20L + (long)counts[set] * stride;
            if (counts[set] is < 1 or > MaxVertexCount || next > body.Length
                || BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(end)) != counts[set]
                || BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(end + 4)) != stride
                || BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(end + 8)) != VertexFlags
                || BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(end + 12)) != stream)
            {
                throw new InvalidDataException(
                    $"{source}: weight block {set} does not match the indexed stream or the primary weight header.");
            }

            end = (int)next;
        }

        return end;
    }

    public IReadOnlyList<ulong> ReadMaterialSignatures(SkinPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (!part.PacketSignatures.IsEmpty)
        {
            return part.PacketSignatures;
        }

        if (!part.PacketsParsed
            || part.PacketOffset <= 0
            || part.PacketCount is <= 0 or > MaxPackets)
        {
            return Array.Empty<ulong>();
        }

        long end = part.PacketOffset + part.PacketCount * 16L;
        if (end > _body.Length)
        {
            return Array.Empty<ulong>();
        }

        // PacketOffset is the parser-validated start of the simple packet span
        ulong[] signatures = new ulong[part.PacketCount];
        for (int index = 0; index < signatures.Length; index++)
        {
            signatures[index] = BinaryPrimitives.ReadUInt64LittleEndian(
                _body.AsSpan(part.PacketOffset + index * 16));
        }

        return signatures;
    }

    private static int FindVertexBlock(
        byte[] body,
        int from,
        int? expected,
        out int count,
        out int stride,
        out ulong stream,
        CancellationToken cancellationToken)
    {
        for (int flags = from + 8; flags + 12 <= body.Length; flags++)
        {
            if (((flags - from) & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (body[flags] != 0x02 || body[flags + 1] != 0x01
                || body[flags + 2] != 0x20 || body[flags + 3] != 0x00)
            {
                continue;
            }

            int head = flags - 8;
            count = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(head));
            stride = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(head + 4));
            if (count is < 1 or > MaxVertexCount || stride is not (12 or 16 or 32))
            {
                continue;
            }

            long end = head + 20L + (long)count * stride;
            if (end > body.Length)
            {
                continue;
            }

            if (expected is > 0 && count != expected)
            {
                continue;
            }

            if (expected is null
                && !TryReadPackets(body, head, from, out _, out _, out _, out _, null, 1, 0))
            {
                continue;
            }

            stream = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(flags + 4));
            return head;
        }

        count = 0;
        stride = 0;
        stream = 0;
        return -1;
    }

    private static bool TryReadPackets(
        byte[] body, int block, int from, out int packets, out ulong material, out int packetOffset,
        out ulong[] signatures, IReadOnlyList<int>? splitDrawSets = null, int weightBlockCount = 1,
        int drawCount = 0)
    {
        packets = 0;
        material = 0;
        packetOffset = 0;
        signatures = [];
        if (BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(block - 4)) != weightBlockCount)
        {
            return false;
        }

        // Simple records are 16 bytes and can be anchored from the weight header.
        for (int n = 1; n <= MaxPackets; n++)
        {
            int start = block - 8 - n * 16;
            // a count before the part cursor belongs to earlier body data
            if (start < from)
            {
                break;
            }

            if ((splitDrawSets is not null && splitDrawSets.Count != n)
                || BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(start)) != n)
            {
                continue;
            }

            int at = start + 4;
            bool ok = true;
            for (int k = 0; k < n && ok; k++)
            {
                if (at + 16 > body.Length)
                {
                    ok = false;
                    break;
                }

                // simple packets carry no morph records; selectors must match a split draw
                if (BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at + 12)) != 0
                    || (splitDrawSets is not null
                        && BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at + 8)) != splitDrawSets[k]))
                {
                    ok = false;
                    break;
                }

                at += 16;
            }

            if (ok && at == block - 4)
            {
                packets = n;
                signatures = new ulong[n];
                for (int k = 0; k < n; k++)
                {
                    signatures[k] = BinaryPrimitives.ReadUInt64LittleEndian(
                        body.AsSpan(start + 4 + k * 16));
                }

                material = signatures[0];
                packetOffset = start + 4;
                return true;
            }
        }

        // Multi-draw parts may carry named morph records, so their packet size is
        // variable. The exact walk to the weight header is the measured anchor.
        return drawCount >= 2
            && TryReadMorphPackets(
                body, block, from, drawCount, splitDrawSets, out packets, out material,
                out packetOffset, out signatures);
    }

    private static bool TryReadMorphPackets(
        byte[] body, int block, int from, int drawCount, IReadOnlyList<int>? splitDrawSets,
        out int packets, out ulong material, out int packetOffset, out ulong[] signatures)
    {
        packets = 0;
        material = 0;
        packetOffset = 0;
        signatures = [];
        long end = block - 4L;
        long latest = end - 4 - drawCount * 16L;
        if (drawCount is < 2 or > MaxPackets
            || latest < from
            || end - from > MaxPacketTableBytes)
        {
            return false;
        }

        for (int start = from; start <= latest; start++)
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(start)) != drawCount)
            {
                continue;
            }

            if (!TryWalkMorphPackets(
                    body, start + 4, (int)end, drawCount, splitDrawSets, out ulong[] found))
            {
                continue;
            }

            packets = drawCount;
            signatures = found;
            material = found[0];
            packetOffset = start + 4;
            return true;
        }

        return false;
    }

    private static bool TryWalkMorphPackets(
        byte[] body, int at, int end, int count, IReadOnlyList<int>? splitDrawSets,
        out ulong[] signatures)
    {
        signatures = new ulong[count];
        for (int packet = 0; packet < count; packet++)
        {
            if (at + 16 > end)
            {
                return false;
            }

            if (splitDrawSets is not null
                && BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at + 8)) != splitDrawSets[packet])
            {
                return false;
            }

            signatures[packet] = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(at));
            int morphs = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at + 12));
            if (morphs < 0)
            {
                return false;
            }

            at += 16;
            for (int morph = 0; morph < morphs; morph++)
            {
                if (at + 28 > end)
                {
                    return false;
                }

                int nameLength = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at + 16));
                if (nameLength <= 0 || nameLength > end - at - 28)
                {
                    return false;
                }

                // the name includes its NUL terminator and is followed by a u64
                if (body[at + 19 + nameLength] != 0)
                {
                    return false;
                }

                at += 28 + nameLength;
            }
        }

        return at == end;
    }

    private static SkinBone[] ReadBones(byte[] body, int from)
    {
        // the table ends at the body end; a bone slot can look like a smaller count
        for (int count = MaxBones; count >= 1; count--)
        {
            int start = body.Length - 4 - count * 12;
            if (start < from)
            {
                continue;
            }

            if (BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(start)) != count)
            {
                continue;
            }

            SkinBone[] bones = new SkinBone[count];
            HashSet<int> slots = new(count);
            bool valid = true;
            for (int i = 0; i < count; i++)
            {
                int at = start + 4 + i * 12;
                ulong name = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(at));
                int slot = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at + 8));
                if (name == 0 || slot < 0 || slot >= MaxBoneSlot || !slots.Add(slot))
                {
                    valid = false;
                    break;
                }

                bones[i] = new SkinBone(name, slot);
            }

            if (valid)
            {
                return bones;
            }
        }

        return Array.Empty<SkinBone>();
    }
}
