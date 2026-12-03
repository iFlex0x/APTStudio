// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;

namespace AptStudio.Core.Meshes;

public sealed record MeshStream(int VertexCount, int Stride, ushort Flags, ulong Hash, int DataOffset);

public sealed record MeshGroup(
    int VertexCount,
    int IndexOffset,
    int FaceCount,
    int VertexOffset,
    uint Flags);

public sealed record MeshIndexSet
{
    private IReadOnlyList<MeshGroup> _groups;

    public MeshIndexSet(
        int IndexCount,
        int IndexSize,
        ushort Flags,
        ulong Hash,
        int DataOffset,
        IReadOnlyList<MeshGroup> Groups)
        : this(IndexCount, IndexSize, Flags, Hash, DataOffset, Groups, owned: false)
    {
    }

    private MeshIndexSet(
        int indexCount,
        int indexSize,
        ushort flags,
        ulong hash,
        int dataOffset,
        IReadOnlyList<MeshGroup> groups,
        bool owned)
    {
        IndexCount = indexCount;
        IndexSize = indexSize;
        Flags = flags;
        Hash = hash;
        DataOffset = dataOffset;
        _groups = owned ? OwnedList(groups) : SnapshotList(groups);
    }

    public int IndexCount { get; init; }

    public int IndexSize { get; init; }

    public ushort Flags { get; init; }

    public ulong Hash { get; init; }

    public int DataOffset { get; init; }

    public IReadOnlyList<MeshGroup> Groups
    {
        get => _groups;
        init => _groups = SnapshotList(value);
    }

    public void Deconstruct(
        out int IndexCount,
        out int IndexSize,
        out ushort Flags,
        out ulong Hash,
        out int DataOffset,
        out IReadOnlyList<MeshGroup> Groups)
    {
        IndexCount = this.IndexCount;
        IndexSize = this.IndexSize;
        Flags = this.Flags;
        Hash = this.Hash;
        DataOffset = this.DataOffset;
        Groups = this.Groups;
    }

    internal static MeshIndexSet FromOwned(
        int indexCount,
        int indexSize,
        ushort flags,
        ulong hash,
        int dataOffset,
        IReadOnlyList<MeshGroup> groups) =>
        new(indexCount, indexSize, flags, hash, dataOffset, groups, owned: true);

    internal static IReadOnlyList<T> OwnedList<T>(IReadOnlyList<T> items) =>
        items switch
        {
            List<T> list => list.AsReadOnly(),
            T[] array => Array.AsReadOnly(array),
            _ => SnapshotList(items),
        };

    internal static IReadOnlyList<T> SnapshotList<T>(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        T[] copy = new T[items.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            copy[index] = items[index];
        }

        return Array.AsReadOnly(copy);
    }
}

public sealed record MeshGeometry
{
    private Vector3[] _positions;
    private int[] _indices;

    public MeshGeometry(
        Vector3[] Positions,
        int[] Indices,
        Vector3 Min,
        Vector3 Max)
        : this(Positions, Indices, Min, Max, owned: false)
    {
    }

    private MeshGeometry(
        Vector3[] positions,
        int[] indices,
        Vector3 min,
        Vector3 max,
        bool owned)
    {
        _positions = owned ? positions : Snapshot(positions);
        _indices = owned ? indices : Snapshot(indices);
        Min = min;
        Max = max;
    }

    public Vector3[] Positions
    {
        get => _positions;
        init => _positions = Snapshot(value);
    }

    public int[] Indices
    {
        get => _indices;
        init => _indices = Snapshot(value);
    }

    public Vector3 Min { get; init; }

    public Vector3 Max { get; init; }

    public void Deconstruct(
        out Vector3[] Positions,
        out int[] Indices,
        out Vector3 Min,
        out Vector3 Max)
    {
        Positions = this.Positions;
        Indices = this.Indices;
        Min = this.Min;
        Max = this.Max;
    }

    internal static MeshGeometry FromOwned(
        Vector3[] positions,
        int[] indices,
        Vector3 min,
        Vector3 max) =>
        new(positions, indices, min, max, owned: true);

    private static T[] Snapshot<T>(T[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return (T[])items.Clone();
    }
}

public sealed record MeshData
{
    private const int MaxStreams = 8;
    private const int MaxIndexSets = 8;
    private const int MaxGroups = 64;
    private const int GroupRecordSize = 40;
    private const int MinVertexStride = 12;
    private const int MaxVertexStride = 256;

    private IReadOnlyList<MeshStream> _streams;
    private IReadOnlyList<MeshIndexSet> _indexSets;
    private byte[] _payload;

    public MeshData(
        MeshHead Head,
        IReadOnlyList<MeshStream> Streams,
        IReadOnlyList<MeshIndexSet> IndexSets,
        byte[] Payload)
        : this(Head, Streams, IndexSets, Payload, owned: false)
    {
    }

    private MeshData(
        MeshHead head,
        IReadOnlyList<MeshStream> streams,
        IReadOnlyList<MeshIndexSet> indexSets,
        byte[] payload,
        bool owned)
    {
        Head = head;
        _streams = owned
            ? MeshIndexSet.OwnedList(streams)
            : MeshIndexSet.SnapshotList(streams);
        _indexSets = owned
            ? MeshIndexSet.OwnedList(indexSets)
            : MeshIndexSet.SnapshotList(indexSets);
        _payload = owned ? payload : SnapshotPayload(payload);
    }

    public MeshHead Head { get; init; }

    public IReadOnlyList<MeshStream> Streams
    {
        get => _streams;
        init => _streams = MeshIndexSet.SnapshotList(value);
    }

    public IReadOnlyList<MeshIndexSet> IndexSets
    {
        get => _indexSets;
        init => _indexSets = MeshIndexSet.SnapshotList(value);
    }

    public byte[] Payload
    {
        get => _payload;
        init => _payload = SnapshotPayload(value);
    }

    public void Deconstruct(
        out MeshHead Head,
        out IReadOnlyList<MeshStream> Streams,
        out IReadOnlyList<MeshIndexSet> IndexSets,
        out byte[] Payload)
    {
        Head = this.Head;
        Streams = this.Streams;
        IndexSets = this.IndexSets;
        Payload = this.Payload;
    }

    internal static MeshData FromOwned(
        MeshHead head,
        IReadOnlyList<MeshStream> streams,
        IReadOnlyList<MeshIndexSet> indexSets,
        byte[] payload) =>
        new(head, streams, indexSets, payload, owned: true);

    private static byte[] SnapshotPayload(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return (byte[])payload.Clone();
    }

    /// <summary>
    /// Parses a mesh body. The returned record takes ownership of
    /// <paramref name="payload"/>; the caller must not retain or mutate it.
    /// </summary>
    public static MeshData Parse(MeshHead head, byte[] payload, string source)
    {
        if (payload.Length < 0x18)
        {
            throw new InvalidDataException(
                $"{source}: mesh payload is {payload.Length} bytes, need 24.");
        }

        if (!payload.AsSpan().ContainsAnyExcept((byte)0))
        {
            return FromOwned(head, [], [], payload);
        }

        // The streamed layout is identified by its measured first-stream
        // header, not by catching a downstream validation failure. A payload
        // that carries that header stays in the streamed path; its errors are
        // not reinterpreted as the compact variant.
        if (!HasStreamedSignature(payload))
        {
            MeshData? compact = TryParseCompact(head, payload, source);
            if (compact is not null)
            {
                return compact;
            }
        }

        return ParseStreamed(head, payload, source);
    }

    private static bool HasStreamedSignature(byte[] payload)
    {
        const int firstDescriptor = 0x18;
        if (payload.Length < firstDescriptor + 20)
        {
            return false;
        }

        if (!TryReadCount(payload, 0x14, out int streamCount)
            || streamCount is < 1 or > MaxStreams)
        {
            return false;
        }

        if (!TryReadCount(payload, firstDescriptor, out int vertexCount)
            || vertexCount == 0
            || !TryReadCount(payload, firstDescriptor + 4, out int stride)
            || stride is not (32 or 36))
        {
            return false;
        }

        long bytes = (long)vertexCount * stride;
        return bytes <= payload.Length - (firstDescriptor + 20);
    }

    private static MeshData ParseStreamed(MeshHead head, byte[] payload, string source)
    {
        int streamCount = ReadCount(payload, 0x14, "stream count", source);
        if (streamCount is < 1 or > MaxStreams)
        {
            throw new InvalidDataException($"{source}: stream count {streamCount} is out of range.");
        }

        List<MeshStream> streams = new(streamCount);
        int at = 0x18;
        for (int index = 0; index < streamCount; index++)
        {
            if (at + 20 > payload.Length)
            {
                throw new InvalidDataException($"{source}: stream {index} descriptor is truncated.");
            }

            int vertexCount = ReadCount(payload, at, $"stream {index} vertex count", source);
            int stride = ReadCount(payload, at + 4, $"stream {index} stride", source);
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(at + 8));
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(payload.AsSpan(at + 12));
            at += 20;
            if (vertexCount == 0)
            {
                throw new InvalidDataException($"{source}: stream {index} has no vertices.");
            }

            if (stride is < MinVertexStride or > MaxVertexStride)
            {
                throw new InvalidDataException($"{source}: stream {index} stride {stride} is out of range.");
            }

            long bytes = (long)vertexCount * stride;
            if (bytes > payload.Length - at)
            {
                throw new InvalidDataException(
                    $"{source}: stream {index} needs {bytes} bytes, payload has {payload.Length - at}.");
            }

            streams.Add(new MeshStream(vertexCount, stride, flags, hash, at));
            at += (int)bytes;
        }

        if (streams[0].Stride is not (32 or 36))
        {
            throw new InvalidDataException(
                $"{source}: position stride {streams[0].Stride} is not 32 or 36.");
        }

        if (at + 4 > payload.Length)
        {
            throw new InvalidDataException($"{source}: index set count is truncated.");
        }

        int setCount = ReadCount(payload, at, "index set count", source);
        at += 4;
        if (setCount is < 1 or > MaxIndexSets)
        {
            throw new InvalidDataException($"{source}: index set count {setCount} is out of range.");
        }

        List<IndexDescriptor> descriptors = new(setCount);
        for (int index = 0; index < setCount; index++)
        {
            if (at + 16 > payload.Length)
            {
                throw new InvalidDataException($"{source}: index set {index} descriptor is truncated.");
            }

            int indexCount = ReadCount(payload, at, $"index set {index} count", source);
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(at + 4));
            ushort indexFormat = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(at + 6));
            int indexSize = indexFormat switch
            {
                0 => 2,
                8 => 4,
                _ => throw new InvalidDataException(
                    $"{source}: index set {index} format {indexFormat} is not measured."),
            };
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(payload.AsSpan(at + 8));
            at += 16;
            if (indexCount == 0 || indexCount % 3 != 0)
            {
                throw new InvalidDataException(
                    $"{source}: index set {index} count {indexCount} is not a triangle list.");
            }

            long bytes = (long)indexCount * indexSize;
            if (bytes > payload.Length - at)
            {
                throw new InvalidDataException(
                    $"{source}: index set {index} needs {bytes} bytes, payload has {payload.Length - at}.");
            }

            descriptors.Add(new IndexDescriptor(indexCount, indexSize, flags, hash, at));
            at += (int)bytes;
        }

        List<MeshGroup>[] groups = ParseGroups(payload, at, streams, descriptors, source);
        List<MeshIndexSet> sets = new(setCount);
        for (int index = 0; index < setCount; index++)
        {
            IndexDescriptor descriptor = descriptors[index];
            sets.Add(MeshIndexSet.FromOwned(
                descriptor.Count,
                descriptor.IndexSize,
                descriptor.Flags,
                descriptor.Hash,
                descriptor.DataOffset,
                groups[index]));
        }

        for (int setIndex = 0; setIndex < sets.Count; setIndex++)
        {
            MeshStream stream = StreamForSet(streams, setIndex, source);
            MeshIndexSet set = sets[setIndex];
            foreach (MeshGroup group in set.Groups)
            {
                int end = group.IndexOffset + group.FaceCount * 3;
                for (int index = group.IndexOffset; index < end; index++)
                {
                    uint rawValue = ReadIndex(
                        payload, set.DataOffset + index * set.IndexSize, set.IndexSize);
                    if (rawValue > int.MaxValue)
                    {
                        throw new InvalidDataException(
                            $"{source}: index {index} is {rawValue}, too large.");
                    }

                    int value = (int)rawValue;
                    if (value >= group.VertexCount)
                    {
                        throw new InvalidDataException(
                            $"{source}: index {index} is {value}, group vertex count is {group.VertexCount}.");
                    }

                    if (value + group.VertexOffset >= stream.VertexCount)
                    {
                        throw new InvalidDataException(
                            $"{source}: index {index} is {value} + {group.VertexOffset}, stream has {stream.VertexCount}.");
                    }
                }
            }
        }

        return FromOwned(head, streams, sets, payload);
    }

    public MeshGeometry ToGeometry()
    {
        if (Streams is null || IndexSets is null)
        {
            throw new InvalidDataException("mesh stream or index set list is missing.");
        }

        if (Streams.Count == 0)
        {
            throw new InvalidDataException("mesh has no geometry.");
        }

        if (IndexSets.Count == 0)
        {
            throw new InvalidDataException("mesh has no index set for its geometry.");
        }

        // An index set is associated with the stream of the same index. One
        // indexed submesh is supported even when extra attribute/LOD streams
        // exist; those streams are not referenced by the index set. Multiple
        // index sets are a different projection contract, so report the
        // unsupported projection instead of returning only the first set.
        if (IndexSets.Count > 1)
        {
            throw new NotSupportedException(
                $"mesh has {IndexSets.Count} index sets; ToGeometry projects one indexed submesh. "
                + "Use ToSurface for a multi-submesh preview; a caller that needs one set must "
                + "select and verify it, including skin parts whose vertex count must match.");
        }

        ValidateStream(Streams[0], 0);
        ValidateIndexSet(IndexSets[0], Streams[0], 0);
        MeshStream stream = Streams[0];
        Vector3[] positions = new Vector3[stream.VertexCount];
        ReadPositions(stream, positions);
        int[] indices = new int[IndexSets[0].IndexCount];
        ReadIndices(IndexSets[0], 0, indices);
        (Vector3 min, Vector3 max) = Bounds(positions);
        return MeshGeometry.FromOwned(positions, indices, min, max);
    }

    public MeshSurface ToSurface(IReadOnlyList<ulong> materialNames)
    {
        ArgumentNullException.ThrowIfNull(materialNames);
        if (Streams is null || IndexSets is null)
        {
            throw new InvalidDataException("mesh stream or index set list is missing.");
        }

        if (Streams.Count == 0)
        {
            if (IndexSets.Count != 0)
            {
                throw new InvalidDataException("mesh has index sets but no vertex streams.");
            }

            return new MeshSurface(
                new MeshGeometry([], [], Vector3.Zero, Vector3.Zero),
                [],
                [],
                materialNames);
        }

        if (IndexSets.Count == 0)
        {
            throw new InvalidDataException("mesh has vertex streams but no index set.");
        }

        if (IndexSets.Count > Streams.Count)
        {
            throw new InvalidDataException(
                $"mesh has {IndexSets.Count} index sets but {Streams.Count} vertex streams.");
        }

        // Crafted records bypass parsing; validate the shape a parser would have
        // guaranteed before allocating or reading from record-supplied offsets.
        long vertexCount = 0;
        long indexCount = 0;
        for (int setIndex = 0; setIndex < IndexSets.Count; setIndex++)
        {
            ValidateStream(Streams[setIndex], setIndex);
            ValidateIndexSet(IndexSets[setIndex], Streams[setIndex], setIndex);
            vertexCount += Streams[setIndex].VertexCount;
            indexCount += IndexSets[setIndex].IndexCount;
        }

        if (vertexCount > int.MaxValue || indexCount > int.MaxValue)
        {
            throw new InvalidDataException(
                $"mesh projection needs {vertexCount} vertices and {indexCount} indices.");
        }

        Vector3[] positions = new Vector3[(int)vertexCount];
        Vector2[] uvs = new Vector2[(int)vertexCount];
        int[] indices = new int[(int)indexCount];
        List<MeshDraw> draws = new();
        int vertexBase = 0;
        int indexBase = 0;
        // Streams beyond IndexSets.Count have no same-index index set and are
        // not part of the indexed surface.
        for (int setIndex = 0; setIndex < IndexSets.Count; setIndex++)
        {
            MeshStream stream = Streams[setIndex];
            ReadPositions(stream, positions.AsSpan(vertexBase, stream.VertexCount));
            ReadUvs(stream, uvs.AsSpan(vertexBase, stream.VertexCount));
            MeshIndexSet set = IndexSets[setIndex];
            ReadIndices(set, vertexBase, indices.AsSpan(indexBase, set.IndexCount));
            foreach (MeshGroup group in set.Groups)
            {
                draws.Add(new MeshDraw(indexBase + group.IndexOffset, group.FaceCount * 3));
            }

            vertexBase += stream.VertexCount;
            indexBase += set.IndexCount;
        }

        (Vector3 min, Vector3 max) = Bounds(positions);
        return MeshSurface.FromOwned(
            MeshGeometry.FromOwned(positions, indices, min, max),
            uvs,
            draws,
            MeshIndexSet.SnapshotList(materialNames));
    }

    private void ValidateStream(MeshStream stream, int index)
    {
        if (stream is null)
        {
            throw new InvalidDataException($"mesh stream {index} is missing.");
        }

        if (stream.VertexCount <= 0)
        {
            throw new InvalidDataException($"mesh stream {index} has {stream.VertexCount} vertices.");
        }

        if (stream.Stride is < MinVertexStride or > MaxVertexStride)
        {
            throw new InvalidDataException($"mesh stream {index} stride {stream.Stride} is out of range.");
        }

        if (stream.DataOffset < 0)
        {
            throw new InvalidDataException(
                $"mesh stream {index} data offset {stream.DataOffset} is negative.");
        }

        if (Payload is null)
        {
            throw new InvalidDataException("mesh payload is missing.");
        }

        long end = stream.DataOffset + (long)stream.VertexCount * stream.Stride;
        if (end > Payload.Length)
        {
            throw new InvalidDataException(
                $"mesh stream {index} ends at {end}, payload is {Payload.Length} bytes.");
        }
    }

    private void ValidateIndexSet(MeshIndexSet set, MeshStream stream, int index)
    {
        if (set is null)
        {
            throw new InvalidDataException($"mesh index set {index} is missing.");
        }

        if (set.IndexCount <= 0 || set.IndexCount % 3 != 0)
        {
            throw new InvalidDataException(
                $"mesh index set {index} count {set.IndexCount} is not a triangle list.");
        }

        if (set.IndexSize is not (2 or 4))
        {
            throw new InvalidDataException(
                $"mesh index set {index} size {set.IndexSize} is not measured.");
        }

        if (set.DataOffset < 0)
        {
            throw new InvalidDataException(
                $"mesh index set {index} data offset {set.DataOffset} is negative.");
        }

        if (Payload is null)
        {
            throw new InvalidDataException("mesh payload is missing.");
        }

        long end = set.DataOffset + (long)set.IndexCount * set.IndexSize;
        if (end > Payload.Length)
        {
            throw new InvalidDataException(
                $"mesh index set {index} ends at {end}, payload is {Payload.Length} bytes.");
        }

        if (set.Groups is null)
        {
            throw new InvalidDataException($"mesh index set {index} has no group list.");
        }

        long indexTotal = 0;
        long vertexTotal = 0;
        for (int groupIndex = 0; groupIndex < set.Groups.Count; groupIndex++)
        {
            MeshGroup? group = set.Groups[groupIndex];
            if (group is null)
            {
                throw new InvalidDataException(
                    $"mesh index set {index} group {groupIndex} is missing.");
            }

            if (group.VertexCount <= 0 || group.FaceCount <= 0)
            {
                throw new InvalidDataException(
                    $"mesh index set {index} group {groupIndex} has {group.VertexCount} "
                    + $"vertices and {group.FaceCount} faces.");
            }

            if (group.IndexOffset != indexTotal)
            {
                throw new InvalidDataException(
                    $"mesh index set {index} group {groupIndex} index offset "
                    + $"{group.IndexOffset} != {indexTotal}.");
            }

            if (group.VertexOffset != vertexTotal)
            {
                throw new InvalidDataException(
                    $"mesh index set {index} group {groupIndex} vertex offset "
                    + $"{group.VertexOffset} != {vertexTotal}.");
            }

            long groupIndices = (long)group.FaceCount * 3;
            if (groupIndices > set.IndexCount - indexTotal)
            {
                throw new InvalidDataException(
                    $"mesh index set {index} group {groupIndex} overruns the index set.");
            }

            indexTotal += groupIndices;
            vertexTotal += group.VertexCount;
            if (vertexTotal > stream.VertexCount)
            {
                throw new InvalidDataException(
                    $"mesh index set {index} groups cover more than {stream.VertexCount} vertices.");
            }
        }

        if (indexTotal != set.IndexCount)
        {
            throw new InvalidDataException(
                $"mesh index set {index} groups cover {indexTotal} of {set.IndexCount} indices.");
        }

        if (vertexTotal != stream.VertexCount)
        {
            throw new InvalidDataException(
                $"mesh index set {index} groups cover {vertexTotal} of {stream.VertexCount} vertices.");
        }
    }

    private void ReadPositions(MeshStream stream, Span<Vector3> target)
    {
        for (int index = 0; index < target.Length; index++)
        {
            int at = stream.DataOffset + index * stream.Stride;
            float x = BinaryPrimitives.ReadSingleLittleEndian(Payload.AsSpan(at));
            float y = BinaryPrimitives.ReadSingleLittleEndian(Payload.AsSpan(at + 4));
            float z = BinaryPrimitives.ReadSingleLittleEndian(Payload.AsSpan(at + 8));
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            {
                throw new InvalidDataException(
                    $"Vertex {index} is not finite ({x}, {y}, {z}).");
            }

            target[index] = new Vector3(x, y, z);
        }
    }

    private void ReadUvs(MeshStream stream, Span<Vector2> target)
    {
        if (stream.Stride is not (32 or 36))
        {
            target.Fill(new Vector2(float.NaN, float.NaN));
            return;
        }

        for (int index = 0; index < target.Length; index++)
        {
            int at = stream.DataOffset + index * stream.Stride + 20;
            float u = (float)BitConverter.UInt16BitsToHalf(
                BinaryPrimitives.ReadUInt16LittleEndian(Payload.AsSpan(at)));
            float v = (float)BitConverter.UInt16BitsToHalf(
                BinaryPrimitives.ReadUInt16LittleEndian(Payload.AsSpan(at + 2)));
            target[index] = new Vector2(u, v);
        }
    }

    private void ReadIndices(MeshIndexSet set, int vertexOffset, Span<int> target)
    {
        int cursor = 0;
        foreach (MeshGroup group in set.Groups)
        {
            int end = group.IndexOffset + group.FaceCount * 3;
            for (; cursor < end; cursor++)
            {
                uint value = ReadIndex(
                    Payload, set.DataOffset + cursor * set.IndexSize, set.IndexSize);
                if (value > int.MaxValue || (int)value >= group.VertexCount)
                {
                    throw new InvalidDataException(
                        $"mesh index {cursor} is {value}, group vertex count is {group.VertexCount}.");
                }

                target[cursor] = (int)value + group.VertexOffset + vertexOffset;
            }
        }
    }

    private static (Vector3 Min, Vector3 Max) Bounds(ReadOnlySpan<Vector3> positions)
    {
        if (positions.IsEmpty)
        {
            return (Vector3.Zero, Vector3.Zero);
        }

        Vector3 min = new(float.PositiveInfinity);
        Vector3 max = new(float.NegativeInfinity);
        foreach (Vector3 position in positions)
        {
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }

        return (min, max);
    }

    private static MeshData? TryParseCompact(MeshHead head, byte[] payload, string source)
    {
        if (payload.Length < 12
            || !TryReadCount(payload, 0, out int vertexCount)
            || vertexCount < 3
            || 4L + (long)vertexCount * MinVertexStride > payload.Length)
        {
            return null;
        }

        for (int groupCount = 1; groupCount <= MaxGroups; groupCount++)
        {
            int trailerAt = payload.Length - (32 + groupCount * GroupRecordSize);
            if (trailerAt < 8)
            {
                break;
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(trailerAt)) != 0
                || BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(trailerAt + 4)) != groupCount)
            {
                continue;
            }

            for (int setAt = trailerAt - 26; setAt >= 4; setAt -= 2)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(setAt)) != 1
                    || !TryReadCount(payload, setAt + 4, out int indexCount))
                {
                    continue;
                }

                ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(setAt + 8));
                ushort indexFormat = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(setAt + 10));
                int indexSize = indexFormat switch
                {
                    0 => 2,
                    8 => 4,
                    _ => 0,
                };
                if (indexSize == 0 || indexCount == 0 || indexCount % 3 != 0)
                {
                    continue;
                }

                if ((long)setAt + 20 + (long)indexCount * indexSize != trailerAt)
                {
                    continue;
                }

                List<MeshGroup> groups = new();
                int indexTotal = 0;
                int vertexTotal = 0;
                int recordAt = trailerAt + 8;
                bool valid = true;
                for (int group = 0; group < groupCount; group++)
                {
                    if (!TryReadCount(payload, recordAt + 8, out int groupVertices)
                        || !TryReadCount(payload, recordAt + 12, out int indexOffset)
                        || !TryReadCount(payload, recordAt + 16, out int faceCount)
                        || !TryReadCount(payload, recordAt + 20, out int vertexOffset)
                        || groupVertices == 0 || faceCount == 0
                        || indexOffset != indexTotal || vertexOffset != vertexTotal)
                    {
                        valid = false;
                        break;
                    }

                    groups.Add(new MeshGroup(
                        groupVertices,
                        indexOffset,
                        faceCount,
                        vertexOffset,
                        BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(recordAt))));
                    indexTotal += faceCount * 3;
                    vertexTotal += groupVertices;
                    recordAt += GroupRecordSize;
                }

                if (!valid || indexTotal != indexCount || vertexTotal != vertexCount)
                {
                    continue;
                }

                int dataOffset = setAt + 20;
                foreach (MeshGroup group in groups)
                {
                    int end = group.IndexOffset + group.FaceCount * 3;
                    for (int index = group.IndexOffset; index < end; index++)
                    {
                        uint value = ReadIndex(
                            payload, dataOffset + index * indexSize, indexSize);
                        if (value >= group.VertexCount || value + group.VertexOffset >= vertexCount)
                        {
                            throw new InvalidDataException(
                                $"{source}: compact index {index} is {value}.");
                        }
                    }
                }

                ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(payload.AsSpan(setAt + 12));
                MeshStream stream = new(vertexCount, MinVertexStride, 0, 0, 4);
                MeshIndexSet set = MeshIndexSet.FromOwned(
                    indexCount, indexSize, flags, hash, dataOffset, groups);
                return FromOwned(head, [stream], [set], payload);
            }
        }

        return null;
    }

    private static bool TryReadCount(byte[] payload, int at, out int value)
    {
        value = 0;
        if (at < 0 || at + 4 > payload.Length)
        {
            return false;
        }

        uint raw = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(at));
        if (raw > int.MaxValue)
        {
            return false;
        }

        value = (int)raw;
        return true;
    }

    private static List<MeshGroup>[] ParseGroups(
        byte[] payload,
        int at,
        IReadOnlyList<MeshStream> streams,
        IReadOnlyList<IndexDescriptor> sets,
        string source)
    {
        if (at + 8 > payload.Length)
        {
            throw new InvalidDataException($"{source}: group table is truncated.");
        }

        uint header = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(at));
        if (header != 0)
        {
            throw new InvalidDataException($"{source}: group header is {header}, expected 0.");
        }

        int groupCount = ReadCount(payload, at + 4, "group count", source);
        if (groupCount is < 1 or > MaxGroups)
        {
            throw new InvalidDataException($"{source}: group count {groupCount} is out of range.");
        }

        if ((long)at + 8 + (long)groupCount * GroupRecordSize > payload.Length)
        {
            throw new InvalidDataException(
                $"{source}: group table has {groupCount} records, payload is short.");
        }

        List<MeshGroup>[] result = new List<MeshGroup>[sets.Count];
        int recordAt = at + 8;
        int record = 0;
        for (int setIndex = 0; setIndex < sets.Count; setIndex++)
        {
            MeshStream stream = StreamForSet(streams, setIndex, source);
            List<MeshGroup> groups = new();
            int indexTotal = 0;
            int vertexTotal = 0;
            while (indexTotal < sets[setIndex].Count)
            {
                if (record >= groupCount)
                {
                    throw new InvalidDataException(
                        $"{source}: group table ends before index set {setIndex} is covered.");
                }

                uint flags = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(recordAt));
                int vertexCount = ReadCount(payload, recordAt + 8, "group vertex count", source);
                int indexOffset = ReadCount(payload, recordAt + 12, "group index offset", source);
                int faceCount = ReadCount(payload, recordAt + 16, "group face count", source);
                int vertexOffset = ReadCount(payload, recordAt + 20, "group vertex offset", source);
                long groupIndices = (long)faceCount * 3;
                if (vertexCount == 0 || faceCount == 0)
                {
                    throw new InvalidDataException(
                        $"{source}: group {record} has {vertexCount} vertices and {faceCount} faces.");
                }

                if (groupIndices > int.MaxValue || indexOffset != indexTotal)
                {
                    throw new InvalidDataException(
                        $"{source}: group {record} index offset {indexOffset} != {indexTotal}.");
                }

                if (vertexOffset != vertexTotal)
                {
                    throw new InvalidDataException(
                        $"{source}: group {record} vertex offset {vertexOffset} != {vertexTotal}.");
                }

                if (indexTotal + groupIndices > sets[setIndex].Count)
                {
                    throw new InvalidDataException(
                        $"{source}: group {record} overruns index set {setIndex}.");
                }

                groups.Add(new MeshGroup(vertexCount, indexOffset, faceCount, vertexOffset, flags));
                indexTotal += (int)groupIndices;
                vertexTotal += vertexCount;
                record++;
                recordAt += GroupRecordSize;
            }

            if (vertexTotal != stream.VertexCount)
            {
                throw new InvalidDataException(
                    $"{source}: index set {setIndex} groups cover {vertexTotal} vertices, stream has {stream.VertexCount}.");
            }

            result[setIndex] = groups;
        }

        if (record != groupCount)
        {
            throw new InvalidDataException(
                $"{source}: {groupCount - record} group records are left over.");
        }

        return result;
    }

    private static MeshStream StreamForSet(
        IReadOnlyList<MeshStream> streams, int setIndex, string source)
    {
        if (setIndex >= streams.Count)
        {
            throw new InvalidDataException(
                $"{source}: index set {setIndex} has no matching vertex stream.");
        }

        return streams[setIndex];
    }

    private static uint ReadIndex(byte[] payload, int at, int size) =>
        size == 2
            ? BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(at))
            : BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(at));

    private static int ReadCount(byte[] payload, int at, string field, string source)
    {
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(at));
        if (value > int.MaxValue)
        {
            throw new InvalidDataException($"{source}: {field} {value} is too large.");
        }

        return (int)value;
    }

    private sealed record IndexDescriptor(
        int Count, int IndexSize, ushort Flags, ulong Hash, int DataOffset);
}
