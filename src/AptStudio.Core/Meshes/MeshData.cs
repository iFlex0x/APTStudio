// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using AptStudio.Core.Collections;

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
        _groups = owned
            ? PublishedList<MeshGroup>.Take(groups)
            : PublishedList<MeshGroup>.Copy(groups);
    }

    public int IndexCount { get; init; }

    public int IndexSize { get; init; }

    public ushort Flags { get; init; }

    public ulong Hash { get; init; }

    public int DataOffset { get; init; }

    public IReadOnlyList<MeshGroup> Groups
    {
        get => _groups;
        init => _groups = PublishedList<MeshGroup>.Copy(value);
    }

    internal static MeshIndexSet FromOwned(
        int indexCount,
        int indexSize,
        ushort flags,
        ulong hash,
        int dataOffset,
        IReadOnlyList<MeshGroup> groups) =>
        new(indexCount, indexSize, flags, hash, dataOffset, groups, owned: true);
}

public sealed class MeshGeometry
{
    public MeshGeometry(
        Vector3[] Positions,
        int[] Indices,
        Vector3 Min,
        Vector3 Max,
        Vector3[]? Normals = null)
        : this(Snapshot(Positions), Snapshot(Indices), Min, Max,
            Normals is null ? [] : Snapshot(Normals))
    {
        Validate(this.Positions.AsSpan(), this.Indices.AsSpan());
        ValidateNormals(this.Positions.Length, this.Normals.AsSpan());
    }

    private MeshGeometry(
        ImmutableArray<Vector3> positions,
        ImmutableArray<int> indices,
        Vector3 min,
        Vector3 max,
        ImmutableArray<Vector3> normals)
    {
        Positions = positions;
        Indices = indices;
        Min = min;
        Max = max;
        Normals = normals;
    }

    public ImmutableArray<Vector3> Positions { get; }

    public ImmutableArray<int> Indices { get; }

    /// <summary>
    /// Optional per-vertex stored normals. The measured stride-32/36 first
    /// streams carry a signed byte triple at +16..18; other layouts and
    /// synthetic geometry leave this empty and the preview falls back to face
    /// normals. Length is either zero or equal to <see cref="Positions"/>.
    /// </summary>
    public ImmutableArray<Vector3> Normals { get; }

    public Vector3 Min { get; }

    public Vector3 Max { get; }

    internal static MeshGeometry FromOwned(
        Vector3[] positions,
        int[] indices,
        Vector3 min,
        Vector3 max,
        ImmutableArray<Vector3> normals = default) =>
        new(
            ImmutableCollectionsMarshal.AsImmutableArray(positions),
            ImmutableCollectionsMarshal.AsImmutableArray(indices),
            min,
            max,
            normals.IsDefault ? [] : normals);

    private static ImmutableArray<T> Snapshot<T>(T[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return ImmutableArray.Create<T>(items);
    }

    private static void Validate(ReadOnlySpan<Vector3> positions, ReadOnlySpan<int> indices)
    {
        if (indices.Length % 3 != 0)
        {
            throw new ArgumentException(
                $"index count {indices.Length} is not a triangle list.", nameof(indices));
        }

        for (int offset = 0; offset < indices.Length; offset++)
        {
            int index = indices[offset];
            if ((uint)index >= (uint)positions.Length)
            {
                throw new ArgumentException(
                    $"index {index} at {offset} is outside {positions.Length} positions.",
                    nameof(indices));
            }
        }
    }

    private static void ValidateNormals(int positionCount, ReadOnlySpan<Vector3> normals)
    {
        if (normals.IsEmpty)
        {
            return;
        }

        if (normals.Length != positionCount)
        {
            throw new ArgumentException(
                $"normal count {normals.Length} != position count {positionCount}.", nameof(Normals));
        }

        for (int index = 0; index < normals.Length; index++)
        {
            Vector3 normal = normals[index];
            if (!float.IsFinite(normal.X) || !float.IsFinite(normal.Y) || !float.IsFinite(normal.Z))
            {
                throw new ArgumentException(
                    $"normal {index} is not finite ({normal.X}, {normal.Y}, {normal.Z}).",
                    nameof(Normals));
            }
        }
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
    private readonly byte[] _payload;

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
            ? PublishedList<MeshStream>.Take(streams)
            : PublishedList<MeshStream>.Copy(streams);
        _indexSets = owned
            ? PublishedList<MeshIndexSet>.Take(indexSets)
            : PublishedList<MeshIndexSet>.Copy(indexSets);
        _payload = owned ? payload : SnapshotPayload(payload);
    }

    public MeshHead Head { get; init; }

    public IReadOnlyList<MeshStream> Streams
    {
        get => _streams;
        init => _streams = PublishedList<MeshStream>.Copy(value);
    }

    public IReadOnlyList<MeshIndexSet> IndexSets
    {
        get => _indexSets;
        init => _indexSets = PublishedList<MeshIndexSet>.Copy(value);
    }

    public ReadOnlySpan<byte> Payload => _payload;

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

    public static MeshData Parse(MeshHead head, byte[] payload, string source) =>
        ParseOwned(head, SnapshotPayload(payload), source);

    internal static MeshData ParseOwned(MeshHead head, byte[] payload, string source)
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

    public MeshGeometry ToGeometry() => ToGeometry(default);

    public MeshGeometry ToGeometry(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
        ReadPositions(stream, positions, cancellationToken);
        Vector3[] normals = stream.Stride is 32 or 36
            ? new Vector3[stream.VertexCount]
            : [];
        if (normals.Length > 0)
        {
            ReadNormals(stream, normals, cancellationToken);
        }

        int[] indices = new int[IndexSets[0].IndexCount];
        ReadIndices(IndexSets[0], 0, indices, cancellationToken);
        (Vector3 min, Vector3 max) = Bounds(positions, cancellationToken);
        return MeshGeometry.FromOwned(
            positions, indices, min, max,
            normals.Length > 0 ? ImmutableCollectionsMarshal.AsImmutableArray(normals) : []);
    }

    public MeshSurface ToSurface(IReadOnlyList<ulong> materialNames) =>
        ToSurface(materialNames, default);

    public MeshSurface ToSurface(
        IReadOnlyList<ulong> materialNames,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(materialNames);
        cancellationToken.ThrowIfCancellationRequested();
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
            cancellationToken.ThrowIfCancellationRequested();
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

        bool anyNormalStream = false;
        bool anyColorStream = false;
        for (int setIndex = 0; setIndex < IndexSets.Count; setIndex++)
        {
            anyNormalStream |= Streams[setIndex].Stride is 32 or 36;
            anyColorStream |= Streams[setIndex].Stride == 32;
        }

        Vector3[] positions = new Vector3[(int)vertexCount];
        Vector2[] uvs = new Vector2[(int)vertexCount];
        Vector3[] normals = anyNormalStream ? new Vector3[(int)vertexCount] : [];
        Vector4[] colors = anyColorStream ? new Vector4[(int)vertexCount] : [];
        bool allNormals = anyNormalStream;
        int[] indices = new int[(int)indexCount];
        List<MeshDraw> draws = new();
        List<int> drawSets = new();
        int vertexBase = 0;
        int indexBase = 0;
        // Streams beyond IndexSets.Count have no same-index index set and are
        // not part of the indexed surface.
        for (int setIndex = 0; setIndex < IndexSets.Count; setIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MeshStream stream = Streams[setIndex];
            ReadPositions(
                stream,
                positions.AsSpan(vertexBase, stream.VertexCount),
                cancellationToken);
            ReadUvs(
                stream,
                uvs.AsSpan(vertexBase, stream.VertexCount),
                cancellationToken);
            if (stream.Stride is 32 or 36)
            {
                ReadNormals(
                    stream,
                    normals.AsSpan(vertexBase, stream.VertexCount),
                    cancellationToken);
            }
            else
            {
                allNormals = false;
            }

            if (colors.Length > 0)
            {
                if (stream.Stride == 32)
                {
                    ReadColors(
                        stream,
                        colors.AsSpan(vertexBase, stream.VertexCount),
                        cancellationToken);
                }
                else
                {
                    colors.AsSpan(vertexBase, stream.VertexCount).Fill(Vector4.One);
                }
            }
            MeshIndexSet set = IndexSets[setIndex];
            ReadIndices(
                set,
                vertexBase,
                indices.AsSpan(indexBase, set.IndexCount),
                cancellationToken);
            foreach (MeshGroup group in set.Groups)
            {
                draws.Add(new MeshDraw(indexBase + group.IndexOffset, group.FaceCount * 3)
                {
                    IndexSet = setIndex,
                });
                drawSets.Add(setIndex);
            }

            vertexBase += stream.VertexCount;
            indexBase += set.IndexCount;
        }

        (Vector3 min, Vector3 max) = Bounds(positions, cancellationToken);
        return MeshSurface.FromOwned(
            MeshGeometry.FromOwned(
                positions, indices, min, max,
                allNormals ? ImmutableCollectionsMarshal.AsImmutableArray(normals) : []),
            uvs,
            draws,
            PublishedList<ulong>.Copy(materialNames),
            IndexSets.Count > 1 && HasMeasuredSplitBindings(drawSets)
                ? Streams.Take(IndexSets.Count).Select(stream => stream.VertexCount).ToImmutableArray()
                : [],
            colors.Length > 0 ? colors : null);
    }

    public MeshSkinShape ToSkinShape()
    {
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

            return MeshSkinShape.Empty;
        }

        if (IndexSets.Count == 0)
        {
            return new MeshSkinShape(Streams[0].VertexCount, 0, [], []);
        }

        if (IndexSets.Count > Streams.Count)
        {
            throw new InvalidDataException(
                $"mesh has {IndexSets.Count} index sets but {Streams.Count} vertex streams.");
        }

        long vertexCount = 0;
        List<int> drawSets = new();
        for (int setIndex = 0; setIndex < IndexSets.Count; setIndex++)
        {
            MeshStream stream = StreamForSet(Streams, setIndex, "skin shape");
            ValidateStream(stream, setIndex);
            MeshIndexSet set = IndexSets[setIndex];
            ValidateIndexSet(set, stream, setIndex);
            vertexCount += stream.VertexCount;
            foreach (MeshGroup _ in set.Groups)
            {
                drawSets.Add(setIndex);
            }
        }

        if (vertexCount > int.MaxValue)
        {
            throw new InvalidDataException(
                $"mesh skin shape needs {vertexCount} vertices.");
        }

        if (IndexSets.Count > 1 && !HasMeasuredSplitBindings(drawSets))
        {
            throw new NotSupportedException(
                "split draw buffer selectors do not match the indexed streams.");
        }

        ImmutableArray<int> splitCounts = IndexSets.Count > 1
            ? Streams.Take(IndexSets.Count).Select(stream => stream.VertexCount).ToImmutableArray()
            : [];
        return new MeshSkinShape(
            (int)vertexCount,
            drawSets.Count,
            splitCounts,
            drawSets.ToImmutableArray());
    }

    private bool HasMeasuredSplitBindings(IReadOnlyList<int> drawSets)
    {
        MeshIndexSet last = IndexSets[^1];
        long at = last.DataOffset + (long)last.IndexCount * last.IndexSize
            + 8 + (long)drawSets.Count * GroupRecordSize;
        if (at + drawSets.Count * 12L > Payload.Length)
        {
            return false;
        }

        // The stored vertex and index selectors must corroborate the pairing
        // derived from the group ranges before we bind split skin weights.
        foreach (int setIndex in drawSets)
        {
            ReadOnlySpan<byte> selectors = Payload[(int)at..];
            if (BinaryPrimitives.ReadInt32LittleEndian(selectors) != setIndex
                || BinaryPrimitives.ReadInt32LittleEndian(selectors[4..]) != setIndex)
            {
                return false;
            }

            at += 12;
        }

        return true;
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

    private void ReadPositions(
        MeshStream stream,
        Span<Vector3> target,
        CancellationToken cancellationToken)
    {
        for (int index = 0; index < target.Length; index++)
        {
            if ((index & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int at = stream.DataOffset + index * stream.Stride;
            float x = BinaryPrimitives.ReadSingleLittleEndian(Payload[at..]);
            float y = BinaryPrimitives.ReadSingleLittleEndian(Payload[(at + 4)..]);
            float z = BinaryPrimitives.ReadSingleLittleEndian(Payload[(at + 8)..]);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            {
                throw new InvalidDataException(
                    $"Vertex {index} is not finite ({x}, {y}, {z}).");
            }

            target[index] = new Vector3(x, y, z);
        }
    }

    private void ReadNormals(
        MeshStream stream,
        Span<Vector3> target,
        CancellationToken cancellationToken)
    {
        // Only the measured stride-32/36 first-stage layouts carry the signed
        // byte triple at +16..18. Stride 20 and compact stride 12 fall back to
        // face normals instead of guessing another field.
        for (int index = 0; index < target.Length; index++)
        {
            if ((index & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int at = stream.DataOffset + index * stream.Stride + 16;
            target[index] = new Vector3(
                (sbyte)Payload[at] / 127f,
                (sbyte)Payload[at + 1] / 127f,
                (sbyte)Payload[at + 2] / 127f);
        }
    }

    private void ReadUvs(
        MeshStream stream,
        Span<Vector2> target,
        CancellationToken cancellationToken)
    {
        if (stream.Stride is not (32 or 36))
        {
            target.Fill(new Vector2(float.NaN, float.NaN));
            return;
        }

        for (int index = 0; index < target.Length; index++)
        {
            if ((index & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int at = stream.DataOffset + index * stream.Stride + 20;
            float u = (float)BitConverter.UInt16BitsToHalf(
                BinaryPrimitives.ReadUInt16LittleEndian(Payload[at..]));
            float v = (float)BitConverter.UInt16BitsToHalf(
                BinaryPrimitives.ReadUInt16LittleEndian(Payload[(at + 2)..]));
            // The installed corpus uses +/-Infinity as a no-UV sentinel in
            // stride-36 streams, but contains no NaN UVs. NaN would alias the
            // compact layout's missing-attribute sentinel, so reject it.
            if (float.IsNaN(u) || float.IsNaN(v))
            {
                throw new InvalidDataException(
                    $"Vertex {index} UV contains NaN ({u}, {v}).");
            }

            target[index] = new Vector2(u, v);
        }
    }

    private void ReadColors(
        MeshStream stream,
        Span<Vector4> target,
        CancellationToken cancellationToken)
    {
        // Stride 32 carries the measured R8G8B8A8_UNORM color at +28..31.
        // Stride 36 uses those bytes for a second UV pair, so it has no color.
        for (int index = 0; index < target.Length; index++)
        {
            if ((index & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int at = stream.DataOffset + index * stream.Stride + 28;
            target[index] = new Vector4(
                Payload[at] / 255f,
                Payload[at + 1] / 255f,
                Payload[at + 2] / 255f,
                Payload[at + 3] / 255f);
        }
    }

    private void ReadIndices(
        MeshIndexSet set,
        int vertexOffset,
        Span<int> target,
        CancellationToken cancellationToken)
    {
        int cursor = 0;
        foreach (MeshGroup group in set.Groups)
        {
            int end = group.IndexOffset + group.FaceCount * 3;
            for (; cursor < end; cursor++)
            {
                if ((cursor & 4095) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                uint value = ReadIndex(
                    _payload, set.DataOffset + cursor * set.IndexSize, set.IndexSize);
                if (value > int.MaxValue || (int)value >= group.VertexCount)
                {
                    throw new InvalidDataException(
                        $"mesh index {cursor} is {value}, group vertex count is {group.VertexCount}.");
                }

                target[cursor] = (int)value + group.VertexOffset + vertexOffset;
            }
        }
    }

    private static (Vector3 Min, Vector3 Max) Bounds(
        ReadOnlySpan<Vector3> positions,
        CancellationToken cancellationToken)
    {
        if (positions.IsEmpty)
        {
            return (Vector3.Zero, Vector3.Zero);
        }

        Vector3 min = new(float.PositiveInfinity);
        Vector3 max = new(float.NegativeInfinity);
        for (int index = 0; index < positions.Length; index++)
        {
            if ((index & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            Vector3 position = positions[index];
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
                long indexTotal = 0;
                long vertexTotal = 0;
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

                    long groupIndices = (long)faceCount * 3;
                    if (groupIndices > int.MaxValue
                        || indexTotal + groupIndices > indexCount
                        || vertexTotal + groupVertices > vertexCount)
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
                    indexTotal += groupIndices;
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
