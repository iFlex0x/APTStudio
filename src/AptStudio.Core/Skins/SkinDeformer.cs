// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using AptStudio.Core.Collections;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;

namespace AptStudio.Core.Skins;

public sealed record SkinPaletteBone(int Slot, int SkeletonBone, ulong NameHash);

public sealed record SkinnedPart(SkinPart Part, MeshGeometry Geometry);

/// <summary>
/// A reusable output buffer for one skin's immutable topology. The deformer
/// fills <see cref="Positions"/> in place; callers must not retain an earlier
/// frame's positions after the next deform. <see cref="Indices"/> is shared
/// with the deformer and never modified.
/// </summary>
public sealed class SkinPoseBuffer
{
    private readonly Vector3[] _positions;

    internal SkinPoseBuffer(SkinDeformer owner, int vertexCount, int[] indices)
    {
        Owner = owner;
        _positions = new Vector3[vertexCount];
        Positions = ImmutableCollectionsMarshal.AsImmutableArray(_positions);
        Indices = ImmutableCollectionsMarshal.AsImmutableArray(indices);
    }

    internal SkinDeformer Owner { get; }

    internal Vector3[] PositionArray => _positions;

    public ImmutableArray<Vector3> Positions { get; }

    public ImmutableArray<int> Indices { get; }

    public Vector3 Min { get; internal set; }

    public Vector3 Max { get; internal set; }
}

public sealed class SkinDeformer
{
    private const int MaxSlots = 4096;

    // Mirrors the parser's bind-matrix affine tolerance and is applied only at
    // the bind input and inverse boundaries; computed world/skin matrices are
    // required to be finite, not separately affine.
    private const float AffineTolerance = 1e-3f;

    // Chosen API-domain margin, not a format-derived bound. Decoder and UI
    // rotations stay far inside it. Values inside the margin are accepted
    // unnormalized; a quaternion outside it is rejected rather than normalized.
    private const float RotationLengthSquaredTolerance = 1e-3f;

    // The identity residual is dimensionless in both multiplication orders.
    // Scaling by bind magnitude would admit invalid inverses; see docs/formats.md.
    private const float InverseIdentityTolerance = 1e-3f;

    // 2^-126, the smallest positive normal single-precision value. Row lengths
    // are computed in double so a normal float such as 1e-30 does not underflow
    // to zero; subnormal and above-range lengths are rejected.
    private const double MinimumNormalScale = 1.1754943508222875e-38;

    private readonly SkeletonData _skeleton;
    private readonly PublishedList<SkinnedPart> _parts;
    private readonly SkinWeightBuffer[] _weights;
    private readonly int[] _slotToBone;
    private readonly Matrix4x4[] _bindInverse;
    private readonly PublishedList<SkinPaletteBone> _bones;
    private readonly ulong _skinNameHash;
    private readonly int[] _indices;
    private readonly int[] _partVertexOffsets;
    private readonly int _vertexCount;

    private SkinDeformer(
        SkeletonData skeleton,
        SkinnedPart[] parts,
        SkinWeightBuffer[] weights,
        int[] slotToBone,
        Matrix4x4[] bindInverse,
        SkinPaletteBone[] bones,
        ulong skinNameHash)
    {
        _skeleton = skeleton;
        _parts = PublishedList<SkinnedPart>.Take(parts);
        _weights = weights;
        _slotToBone = slotToBone;
        _bindInverse = bindInverse;
        _bones = PublishedList<SkinPaletteBone>.Take(bones);
        _skinNameHash = skinNameHash;

        long vertexCount = 0;
        long indexCount = 0;
        foreach (SkinnedPart part in _parts)
        {
            vertexCount += part.Geometry.Positions.Length;
            indexCount += part.Geometry.Indices.Length;
        }

        ValidateAggregateCounts(vertexCount, indexCount, skinNameHash);
        _vertexCount = (int)vertexCount;
        _indices = new int[(int)indexCount];
        _partVertexOffsets = new int[_parts.Count];
        int vertexOffset = 0;
        int indexOffset = 0;
        for (int partIndex = 0; partIndex < _parts.Count; partIndex++)
        {
            MeshGeometry geometry = _parts[partIndex].Geometry;
            _partVertexOffsets[partIndex] = vertexOffset;
            ReadOnlySpan<int> sourceIndices = geometry.Indices.AsSpan();
            for (int index = 0; index < sourceIndices.Length; index++)
            {
                _indices[indexOffset + index] = sourceIndices[index] + vertexOffset;
            }

            vertexOffset += geometry.Positions.Length;
            indexOffset += sourceIndices.Length;
        }
    }

    public IReadOnlyList<SkinPaletteBone> Bones => _bones;

    public IReadOnlyList<SkinnedPart> Parts => _parts;

    public SkeletonData Skeleton => _skeleton;

    public int VertexCount => _vertexCount;

    /// <summary>Combined index buffer with one vertex offset per part.</summary>
    public ReadOnlySpan<int> Indices => _indices;

    public ReadOnlySpan<int> PartVertexOffsets => _partVertexOffsets;

    /// <summary>Palette slot to skeleton bone index; -1 marks an unbound slot.</summary>
    public ReadOnlySpan<int> SlotToBone => _slotToBone;

    public ReadOnlySpan<Matrix4x4> BindInverses => _bindInverse;

    /// <summary>
    /// Bind local derived from the stored row-vector bind-world transforms:
    /// root is BindWorld, otherwise BindWorld * inverse(parent BindWorld).
    /// </summary>
    public Matrix4x4 BindLocal(int skeletonBone)
    {
        if ((uint)skeletonBone >= (uint)_skeleton.Bones.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(skeletonBone));
        }

        SkeletonBone bone = _skeleton.Bones[skeletonBone];
        return bone.ParentIndex < 0
            ? bone.BindWorld
            : bone.BindWorld * _bindInverse[bone.ParentIndex];
    }

    public SkinWeightBuffer Weights(int partIndex)
    {
        if ((uint)partIndex >= (uint)_weights.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(partIndex));
        }

        return _weights[partIndex];
    }

    public static SkinDeformer Create(
        SkinData skin,
        SkeletonData skeleton,
        Func<ulong, MeshGeometry?> geometry)
    {
        ArgumentNullException.ThrowIfNull(skin);
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(geometry);
        if (skin.Bones.Length == 0)
        {
            throw new InvalidDataException(
                $"skin 0x{skin.Head.NameHash:X16} has no bone table.");
        }

        int slots = 0;
        foreach (SkinBone bone in skin.Bones)
        {
            if (bone.Index < 0 || bone.Index >= MaxSlots)
            {
                throw new InvalidDataException(
                    $"skin 0x{skin.Head.NameHash:X16} bone slot {bone.Index} is out of range.");
            }

            slots = Math.Max(slots, bone.Index + 1);
        }

        Dictionary<ulong, int> skeletonBones = new();
        for (int index = 0; index < skeleton.Bones.Count; index++)
        {
            skeletonBones.TryAdd(skeleton.Bones[index].NameHash, index);
        }

        int[] slotToBone = new int[slots];
        Array.Fill(slotToBone, -1);
        List<SkinPaletteBone> bones = new();
        foreach (SkinBone bone in skin.Bones)
        {
            if (!skeletonBones.TryGetValue(bone.NameHash, out int target))
            {
                continue;
            }

            slotToBone[bone.Index] = target;
            bones.Add(new SkinPaletteBone(bone.Index, target, bone.NameHash));
        }

        if (bones.Count == 0)
        {
            throw new InvalidDataException(
                $"skin 0x{skin.Head.NameHash:X16} bones do not match skeleton 0x{skeleton.Head.NameHash:X16}.");
        }

        bones.Sort((left, right) => left.SkeletonBone.CompareTo(right.SkeletonBone));
        List<SkinnedPart> parts = new();
        List<SkinWeightBuffer> weights = new();
        foreach (SkinPart part in skin.Parts)
        {
            if (part.VertexCount == 0)
            {
                continue;
            }

            MeshGeometry? mesh = geometry(part.MeshHash);
            if (mesh is null || mesh.Positions.Length == 0)
            {
                continue;
            }

            if (mesh.Positions.Length != part.VertexCount)
            {
                throw new InvalidDataException(
                    $"skin 0x{skin.Head.NameHash:X16} part {part.Index}: mesh 0x{part.MeshHash:X16} has {mesh.Positions.Length} vertices, expected {part.VertexCount}.");
            }

            parts.Add(new SkinnedPart(part, mesh));
            weights.Add(skin.ReadWeights(part));
        }

        if (parts.Count == 0)
        {
            throw new InvalidDataException(
                $"skin 0x{skin.Head.NameHash:X16} has no decodable geometry.");
        }

        Matrix4x4[] bindInverse = new Matrix4x4[skeleton.Bones.Count];
        for (int index = 0; index < bindInverse.Length; index++)
        {
            Matrix4x4 bind = skeleton.Bones[index].BindWorld;
            ValidateBindMatrix(bind, skeleton.Head.NameHash, index);
            if (!Matrix4x4.Invert(bind, out Matrix4x4 inverse))
            {
                throw new InvalidDataException(
                    $"skeleton 0x{skeleton.Head.NameHash:X16} bone {index} bind matrix is not invertible.");
            }

            if (!IsFinite(inverse))
            {
                throw new InvalidDataException(
                    $"skeleton 0x{skeleton.Head.NameHash:X16} bone {index} bind matrix inverse contains a non-finite value.");
            }

            Matrix4x4 forward = bind * inverse;
            Matrix4x4 reverse = inverse * bind;
            if (IsAllZero(inverse)
                || !IsFinite(forward)
                || !IsFinite(reverse)
                || MaxIdentityResidual(forward) > InverseIdentityTolerance
                || MaxIdentityResidual(reverse) > InverseIdentityTolerance)
            {
                throw new InvalidDataException(
                    $"skeleton 0x{skeleton.Head.NameHash:X16} bone {index} bind matrix inverse is not a proper inverse.");
            }

            bindInverse[index] = inverse;
        }

        return new SkinDeformer(
            skeleton,
            parts.ToArray(),
            weights.ToArray(),
            slotToBone,
            bindInverse,
            bones.ToArray(),
            skin.Head.NameHash);
    }

    public MeshGeometry Deform(IReadOnlyDictionary<int, Quaternion>? rotations) =>
        DeformCore(rotations, null, false, null)!;

    public MeshGeometry DeformAbsolute(IReadOnlyList<Quaternion>? rotations)
    {
        Dictionary<int, Quaternion>? map = null;
        if (rotations is not null)
        {
            map = new Dictionary<int, Quaternion>();
            for (int index = 0; index < rotations.Count; index++)
            {
                map[index] = rotations[index];
            }
        }

        return DeformCore(map, null, true, null)!;
    }

    /// <summary>
    /// Applies an absolute pose with explicit track presence: a null element
    /// keeps the bind local rotation, while a non-null identity replaces it.
    /// </summary>
    public MeshGeometry DeformAbsoluteTracks(IReadOnlyList<Quaternion?>? rotations) =>
        DeformAbsoluteTracksCore(rotations, null)!;

    /// <summary>
    /// Creates an output buffer that can be filled repeatedly without
    /// allocating new positions or rebuilding the immutable index topology.
    /// </summary>
    public SkinPoseBuffer CreatePoseBuffer() => new(this, _vertexCount, _indices);

    /// <summary>
    /// Applies an absolute track pose into an existing buffer. The buffer's
    /// positions change on every call; earlier frames are not preserved.
    /// </summary>
    public void DeformAbsoluteTracksInto(
        SkinPoseBuffer buffer,
        IReadOnlyList<Quaternion?>? rotations)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!ReferenceEquals(buffer.Owner, this))
        {
            throw new ArgumentException(
                "The pose buffer belongs to a different skin deformer.",
                nameof(buffer));
        }

        _ = DeformAbsoluteTracksCore(rotations, buffer);
    }

    private MeshGeometry? DeformAbsoluteTracksCore(
        IReadOnlyList<Quaternion?>? rotations,
        SkinPoseBuffer? buffer)
    {
        if (rotations is null or Quaternion?[])
        {
            return DeformCore(null, (Quaternion?[]?)rotations, true, buffer);
        }

        Dictionary<int, Quaternion>? map = new();
        for (int index = 0; index < rotations.Count; index++)
        {
            if (rotations[index] is Quaternion rotation)
            {
                map[index] = rotation;
            }
        }

        return DeformCore(map, null, true, buffer);
    }

    private MeshGeometry? DeformCore(
        IReadOnlyDictionary<int, Quaternion>? rotations,
        Quaternion?[]? tracks,
        bool absolute,
        SkinPoseBuffer? buffer)
    {
        int boneCount = _skeleton.Bones.Count;
        Matrix4x4[] pose = ArrayPool<Matrix4x4>.Shared.Rent(boneCount);
        byte[] state = ArrayPool<byte>.Shared.Rent(boneCount);
        Matrix4x4[] skinMatrices = ArrayPool<Matrix4x4>.Shared.Rent(boneCount);
        try
        {
            Array.Clear(state, 0, boneCount);
            BuildPose(pose, state, rotations, tracks, absolute);
            for (int index = 0; index < boneCount; index++)
            {
                skinMatrices[index] = _bindInverse[index] * pose[index];
                EnsureFinite(
                    skinMatrices[index],
                    _skeleton.Head.NameHash,
                    index,
                    "skin matrix");
            }

            if (buffer is not null)
            {
                (Vector3 min, Vector3 max) = DeformPositions(
                    skinMatrices, buffer.PositionArray);
                buffer.Min = min;
                buffer.Max = max;
                return null;
            }

            Vector3[] positions = new Vector3[_vertexCount];
            (Vector3 boundsMin, Vector3 boundsMax) = DeformPositions(skinMatrices, positions);
            return MeshGeometry.FromOwned(positions, _indices, boundsMin, boundsMax);
        }
        finally
        {
            ArrayPool<Matrix4x4>.Shared.Return(pose);
            ArrayPool<byte>.Shared.Return(state);
            ArrayPool<Matrix4x4>.Shared.Return(skinMatrices);
        }
    }

    private (Vector3 Min, Vector3 Max) DeformPositions(
        Matrix4x4[] skinMatrices,
        Vector3[] positions)
    {
        Vector3 min = new(float.PositiveInfinity);
        Vector3 max = new(float.NegativeInfinity);
        for (int partIndex = 0; partIndex < _parts.Count; partIndex++)
        {
            SkinnedPart part = _parts[partIndex];
            SkinWeightBuffer weights = _weights[partIndex];
            int influences = weights.Stride switch
            {
                12 => 1,
                16 => 4,
                32 => 8,
                _ => throw new InvalidDataException(
                    $"part {part.Part.Index}: weight stride {weights.Stride} is not measured."),
            };

            int vertexOffset = _partVertexOffsets[partIndex];
            for (int vertex = 0; vertex < part.Geometry.Positions.Length; vertex++)
            {
                Vector3 source = part.Geometry.Positions[vertex];
                Vector3 skinned = Vector3.Zero;
                float total = 0;
                for (int influence = 0; influence < influences; influence++)
                {
                    int at = vertex * influences + influence;
                    int slot = weights.Indices[at];
                    ushort rawWeight = influences == 1 ? (ushort)65535 : weights.Weights[at];
                    float weight = influences == 1 ? 1f : rawWeight / 65535f;
                    if (weight <= 0)
                    {
                        continue;
                    }

                    if (slot >= _slotToBone.Length)
                    {
                        throw new InvalidDataException(
                            $"skin 0x{_skinNameHash:X16} part {part.Part.Index} vertex {vertex} influence {influence} has weight {rawWeight} on slot {slot}, outside the {_slotToBone.Length}-slot palette.");
                    }

                    int bone = _slotToBone[slot];
                    if (bone < 0)
                    {
                        throw new InvalidDataException(
                            $"skin 0x{_skinNameHash:X16} part {part.Part.Index} vertex {vertex} influence {influence} has weight {rawWeight} on slot {slot}, which is not bound to skeleton 0x{_skeleton.Head.NameHash:X16}.");
                    }

                    skinned += Vector3.Transform(source, skinMatrices[bone]) * weight;
                    total += weight;
                }

                Vector3 result = total > 0 ? skinned / total : source;
                if (!float.IsFinite(result.X)
                    || !float.IsFinite(result.Y)
                    || !float.IsFinite(result.Z))
                {
                    throw new InvalidDataException(
                        $"skin 0x{_skinNameHash:X16} part {part.Part.Index} vertex {vertex} skinned position is not finite.");
                }

                positions[vertexOffset + vertex] = result;
                min = Vector3.Min(min, result);
                max = Vector3.Max(max, result);
            }
        }

        if (_vertexCount == 0)
        {
            min = Vector3.Zero;
            max = Vector3.Zero;
        }

        return (min, max);
    }

    // The projection arrays are int-indexed. Accumulating in long prevents a
    // multi-part sum from wrapping; the int bound is a platform/API limit, not a
    // measured memory budget.
    internal static void ValidateAggregateCounts(
        long vertexCount,
        long indexCount,
        ulong skinNameHash)
    {
        if (vertexCount < 0
            || indexCount < 0
            || vertexCount > int.MaxValue
            || indexCount > int.MaxValue)
        {
            throw new InvalidDataException(
                $"skin 0x{skinNameHash:X16} aggregate geometry needs {vertexCount} vertices and {indexCount} indices; int-indexed arrays are limited to {int.MaxValue} each.");
        }
    }

    private void BuildPose(
        Matrix4x4[] pose,
        byte[] state,
        IReadOnlyDictionary<int, Quaternion>? rotations,
        Quaternion?[]? tracks,
        bool absolute)
    {
        List<int> path = new();
        for (int start = 0; start < _skeleton.Bones.Count; start++)
        {
            if (state[start] == 2)
            {
                continue;
            }

            path.Clear();
            int current = start;
            while (state[current] != 2)
            {
                if (state[current] == 1)
                {
                    throw new InvalidDataException(
                        $"skeleton 0x{_skeleton.Head.NameHash:X16} has a parent cycle at bone {current}.");
                }

                state[current] = 1;
                path.Add(current);
                int parent = _skeleton.Bones[current].ParentIndex;
                int boneCount = _skeleton.Bones.Count;
                if (parent < -1 || parent >= boneCount)
                {
                    throw new InvalidDataException(
                        $"skeleton 0x{_skeleton.Head.NameHash:X16} bone {current} parent {parent} is out of range; skeleton bone count {boneCount}.");
                }

                if (parent < 0)
                {
                    break;
                }

                current = parent;
            }

            for (int index = path.Count - 1; index >= 0; index--)
            {
                int bone = path[index];
                pose[bone] = ResolveWorld(bone, pose, rotations, tracks, absolute);
                state[bone] = 2;
            }
        }
    }

    private Matrix4x4 ResolveWorld(
        int index,
        Matrix4x4[] pose,
        IReadOnlyDictionary<int, Quaternion>? rotations,
        Quaternion?[]? tracks,
        bool absolute)
    {
        SkeletonBone bone = _skeleton.Bones[index];
        int parent = bone.ParentIndex;
        Matrix4x4 local = parent < 0
            ? bone.BindWorld
            : bone.BindWorld * _bindInverse[parent];
        Quaternion rotation = Quaternion.Identity;
        bool present = false;
        if (tracks is not null)
        {
            if (index < tracks.Length
                && tracks[index] is Quaternion trackRotation)
            {
                rotation = trackRotation;
                present = true;
            }
        }
        else
        {
            present = rotations is not null
                && rotations.TryGetValue(index, out rotation);
        }

        if (present)
        {
            ValidateRotation(rotation, _skeleton.Head.NameHash, index);
        }

        EnsureFinite(local, _skeleton.Head.NameHash, index, "bind local matrix");

        // An explicit identity is a real local rotation in absolute mode;
        // only an absent track keeps the bind local rotation.
        bool hasRotation = present && (absolute || rotation != Quaternion.Identity);
        if (absolute && hasRotation)
        {
            local = ComposeAbsoluteLocal(
                local, rotation, _skeleton.Head.NameHash, index);
        }

        Matrix4x4 world = local;
        if (parent >= 0)
        {
            world = local * pose[parent];
            EnsureFinite(world, _skeleton.Head.NameHash, index, "world matrix");
        }

        if (!absolute && hasRotation)
        {
            world = Matrix4x4.CreateFromQuaternion(rotation) * world;
            EnsureFinite(world, _skeleton.Head.NameHash, index, "world matrix");
        }

        return world;
    }

    // Bind locals are row-vector transforms: v' = v * S * R + T. The first
    // three rows are scale * rotation, so their lengths recover S and the
    // normalized rows are R. Rebuild S * R for the absolute rotation, keeping
    // T. Shear and reflected bases cannot be represented this way.
    internal static Matrix4x4 ComposeAbsoluteLocal(
        Matrix4x4 local,
        Quaternion rotation,
        ulong skeletonNameHash,
        int index)
    {
        EnsureFinite(local, skeletonNameHash, index, "bind local matrix");
        Vector3 rowX = new(local.M11, local.M12, local.M13);
        Vector3 rowY = new(local.M21, local.M22, local.M23);
        Vector3 rowZ = new(local.M31, local.M32, local.M33);
        float scaleX = ValidateScaleLength(
            RowLength(rowX), skeletonNameHash, index);
        float scaleY = ValidateScaleLength(
            RowLength(rowY), skeletonNameHash, index);
        float scaleZ = ValidateScaleLength(
            RowLength(rowZ), skeletonNameHash, index);

        Vector3 unitX = rowX / scaleX;
        Vector3 unitY = rowY / scaleY;
        Vector3 unitZ = rowZ / scaleZ;
        const float orthogonalityTolerance = 1e-3f;
        if (Math.Abs(Vector3.Dot(unitX, unitY)) > orthogonalityTolerance
            || Math.Abs(Vector3.Dot(unitX, unitZ)) > orthogonalityTolerance
            || Math.Abs(Vector3.Dot(unitY, unitZ)) > orthogonalityTolerance)
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} bind local has shear; absolute pose is unsupported.");
        }

        if (Vector3.Dot(unitX, Vector3.Cross(unitY, unitZ)) <= 0f)
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} bind local is not a proper scale and rotation.");
        }

        Matrix4x4 replaced = Matrix4x4.CreateScale(scaleX, scaleY, scaleZ)
            * Matrix4x4.CreateFromQuaternion(rotation);
        replaced.M41 = local.M41;
        replaced.M42 = local.M42;
        replaced.M43 = local.M43;
        EnsureFinite(replaced, skeletonNameHash, index, "bind local matrix");
        return replaced;
    }

    private static double RowLength(Vector3 row) =>
        Math.Sqrt(
            (double)row.X * row.X
            + (double)row.Y * row.Y
            + (double)row.Z * row.Z);

    private static float ValidateScaleLength(
        double length,
        ulong skeletonNameHash,
        int index)
    {
        if (!double.IsFinite(length))
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} bind local scale length is not finite.");
        }

        if (length <= 0.0)
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} bind local scale is degenerate.");
        }

        if (length < MinimumNormalScale || length > float.MaxValue)
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} bind local scale length {length} is outside the normal single-precision range.");
        }

        return (float)length;
    }

    private static bool IsFinite(Matrix4x4 matrix) =>
        float.IsFinite(matrix.M11) && float.IsFinite(matrix.M12)
        && float.IsFinite(matrix.M13) && float.IsFinite(matrix.M14)
        && float.IsFinite(matrix.M21) && float.IsFinite(matrix.M22)
        && float.IsFinite(matrix.M23) && float.IsFinite(matrix.M24)
        && float.IsFinite(matrix.M31) && float.IsFinite(matrix.M32)
        && float.IsFinite(matrix.M33) && float.IsFinite(matrix.M34)
        && float.IsFinite(matrix.M41) && float.IsFinite(matrix.M42)
        && float.IsFinite(matrix.M43) && float.IsFinite(matrix.M44);

    private static bool IsAllZero(Matrix4x4 matrix) =>
        matrix.M11 == 0f && matrix.M12 == 0f && matrix.M13 == 0f && matrix.M14 == 0f
        && matrix.M21 == 0f && matrix.M22 == 0f && matrix.M23 == 0f && matrix.M24 == 0f
        && matrix.M31 == 0f && matrix.M32 == 0f && matrix.M33 == 0f && matrix.M34 == 0f
        && matrix.M41 == 0f && matrix.M42 == 0f && matrix.M43 == 0f && matrix.M44 == 0f;

    private static bool IsAffine(Matrix4x4 matrix) =>
        MathF.Abs(matrix.M14) <= AffineTolerance
        && MathF.Abs(matrix.M24) <= AffineTolerance
        && MathF.Abs(matrix.M34) <= AffineTolerance
        && MathF.Abs(matrix.M44 - 1f) <= AffineTolerance;

    private static float MaxIdentityResidual(Matrix4x4 matrix)
    {
        float max = 0f;
        max = MathF.Max(max, MathF.Abs(matrix.M11 - 1f));
        max = MathF.Max(max, MathF.Abs(matrix.M12));
        max = MathF.Max(max, MathF.Abs(matrix.M13));
        max = MathF.Max(max, MathF.Abs(matrix.M14));
        max = MathF.Max(max, MathF.Abs(matrix.M21));
        max = MathF.Max(max, MathF.Abs(matrix.M22 - 1f));
        max = MathF.Max(max, MathF.Abs(matrix.M23));
        max = MathF.Max(max, MathF.Abs(matrix.M24));
        max = MathF.Max(max, MathF.Abs(matrix.M31));
        max = MathF.Max(max, MathF.Abs(matrix.M32));
        max = MathF.Max(max, MathF.Abs(matrix.M33 - 1f));
        max = MathF.Max(max, MathF.Abs(matrix.M34));
        max = MathF.Max(max, MathF.Abs(matrix.M41));
        max = MathF.Max(max, MathF.Abs(matrix.M42));
        max = MathF.Max(max, MathF.Abs(matrix.M43));
        max = MathF.Max(max, MathF.Abs(matrix.M44 - 1f));
        return max;
    }

    private static void ValidateBindMatrix(
        Matrix4x4 matrix,
        ulong skeletonNameHash,
        int index)
    {
        if (!IsFinite(matrix))
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} bind matrix contains a non-finite value.");
        }

        if (!IsAffine(matrix))
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} bind matrix is not affine.");
        }
    }

    private static void ValidateRotation(
        Quaternion rotation,
        ulong skeletonNameHash,
        int index)
    {
        if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y)
            || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W))
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} rotation is not finite.");
        }

        float lengthSquared = rotation.LengthSquared();
        if (!(MathF.Abs(lengthSquared - 1f) <= RotationLengthSquaredTolerance))
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} rotation length squared {lengthSquared} is outside 1 +/- {RotationLengthSquaredTolerance}.");
        }
    }

    private static void EnsureFinite(
        Matrix4x4 matrix,
        ulong skeletonNameHash,
        int index,
        string stage)
    {
        if (!IsFinite(matrix))
        {
            throw new InvalidDataException(
                $"skeleton 0x{skeletonNameHash:X16} bone {index} {stage} is not finite.");
        }
    }
}
