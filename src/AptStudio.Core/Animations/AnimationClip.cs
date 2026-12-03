// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using AptStudio.Core.Skeletons;

namespace AptStudio.Core.Animations;

public sealed record AnimationClipBone(
    ulong NameHash,
    int ValueBits,
    IReadOnlyList<Quaternion> Rotations);

public sealed record AnimationClip(
    float Duration,
    uint KeyCount,
    int GroupCount,
    int FrameCount,
    IReadOnlyList<AnimationClipBone> Bones,
    int UnreadableBones);

/// <summary>
/// Machine-readable outcome of a packed clip read. These classify decode-policy
/// and metadata failures, not a corruption verdict.
/// </summary>
public enum AnimationClipReadKind
{
    Decoded,
    UnrecognizedEncoding,
    MalformedData,
    NoReadableRotationBlock,
    RotationOutsideUnitSphere,
    DecodedBudgetExceeded,
}

/// <summary>
/// Result of a classified clip read. <see cref="Clip"/> is non-null only when
/// <see cref="Kind"/> is <see cref="AnimationClipReadKind.Decoded"/>;
/// <see cref="Message"/> is empty for a decoded clip and the diagnostic text
/// otherwise.
/// </summary>
public sealed record AnimationClipReadResult(
    AnimationClipReadKind Kind,
    AnimationClip? Clip,
    string Message)
{
    public bool IsDecoded => Kind == AnimationClipReadKind.Decoded;
}

public static class AnimationClipReader
{
    private const int BaseBits = 48;
    private const int TrailerBits = 94;
    private const int MaxValueBits = 24;

    // Chosen margin above 16-bit grid rounding; not a derived format bound.
    private const double SquaredLengthTolerance = 2e-4;

    /// <summary>
    /// Animation-local policy limit for decoded quaternion payload. This is a
    /// resource policy, not a measured accepted-corpus maximum: no measured
    /// packed body decodes with the current reader, and the 32 MiB body cap
    /// alone still admits about 541 MiB of reachable quaternion output. 16 MiB
    /// is half the 32 MiB body cap, about 10.8x the maximum per-track frame
    /// count (96,876), and 32x the largest pre-existing decoded test track at
    /// the base snapshot (32,771). The cap is policy, not a measured maximum.
    /// </summary>
    public const long MaxDecodedRotationBytes = 16L * 1024 * 1024;

    /// <summary>Decoded size of one <see cref="Quaternion"/>: four floats.</summary>
    public const int QuaternionBytes = 4 * sizeof(float);

    /// <summary>Decoded rotation count implied by the byte policy limit.</summary>
    public const long MaxDecodedRotations = MaxDecodedRotationBytes / QuaternionBytes;

    /// <summary>
    /// Reads a packed clip and classifies expected format failures instead of
    /// throwing. Argument and unexpected programmer errors still propagate.
    /// </summary>
    public static AnimationClipReadResult TryRead(AnimationData data, byte[] body) =>
        TryRead(data, body, CancellationToken.None);

    /// <summary>
    /// Same contract as <see cref="TryRead(AnimationData, byte[])"/>; observes
    /// <paramref name="cancellationToken"/> cooperatively by checking before
    /// allocation, once per bone and every 4,096 frames within a track. The
    /// in-track checkpoint is a liveness aid; it is not separately test-isolated.
    /// Cancellation is never classified as a format failure. Body extraction and
    /// metadata discovery happen before this method and remain non-cooperative.
    /// </summary>
    public static AnimationClipReadResult TryRead(
        AnimationData data, byte[] body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            AnimationClip clip = ReadCore(data, body, cancellationToken);
            return new AnimationClipReadResult(
                AnimationClipReadKind.Decoded,
                clip,
                string.Empty);
        }
        catch (ClassifiedReadException ex)
        {
            return new AnimationClipReadResult(ex.Kind, null, ex.Message);
        }
        catch (InvalidDataException ex)
        {
            // ReadBits reports the remaining expected malformed extent.
            return new AnimationClipReadResult(
                AnimationClipReadKind.MalformedData,
                null,
                ex.Message);
        }
    }

    /// <summary>
    /// Throws <see cref="InvalidDataException"/> with the classified message for
    /// every non-decoded result, preserving the original throwing contract.
    /// </summary>
    public static AnimationClip Read(AnimationData data, byte[] body) =>
        Read(data, body, CancellationToken.None);

    /// <summary>
    /// Same contract as <see cref="Read(AnimationData, byte[])"/>; observes
    /// <paramref name="cancellationToken"/> cooperatively.
    /// </summary>
    public static AnimationClip Read(
        AnimationData data, byte[] body, CancellationToken cancellationToken)
    {
        AnimationClipReadResult result = TryRead(data, body, cancellationToken);
        if (result is { IsDecoded: true, Clip: { } clip })
        {
            return clip;
        }

        throw new InvalidDataException(result.Message);
    }

    private static AnimationClip ReadCore(
        AnimationData data, byte[] body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (data.Encoding != AnimationEncoding.Packed)
        {
            throw new ClassifiedReadException(
                AnimationClipReadKind.UnrecognizedEncoding,
                $"animation 0x{data.Head.NameHash:X16}: no packed rotation stream.");
        }

        if (data.PackedStreamOffset < 0)
        {
            throw new ClassifiedReadException(
                AnimationClipReadKind.MalformedData,
                $"animation 0x{data.Head.NameHash:X16}: packed stream of " +
                $"{data.PackedBits} bits does not fit the body.");
        }

        long keys = data.KeyCount ?? 0;
        if (keys <= 0 || keys > 100_000)
        {
            throw new ClassifiedReadException(
                AnimationClipReadKind.MalformedData,
                $"animation 0x{data.Head.NameHash:X16}: key count {keys} is out of range.");
        }

        int groups = (int)((keys + 31) / 32);
        int frameCount = (int)(keys - groups + 1);
        if (frameCount <= 0)
        {
            throw new ClassifiedReadException(
                AnimationClipReadKind.MalformedData,
                $"animation 0x{data.Head.NameHash:X16}: {keys} keys in {groups} groups.");
        }

        long streamBit = data.PackedStreamOffset * 8L;
        long streamEnd = streamBit + data.PackedBits;
        long slots = 3L * (keys - groups);

        // Preflight the aggregate decoded payload before any per-track list is
        // allocated. The classifier is shared with the decode pass so the two
        // passes cannot drift; only this pass may reject on the budget. The cap
        // is checked inside the loop so a crafted caller-supplied list stops at
        // the first bone that crosses it instead of being fully enumerated.
        long projectedRotations = 0;
        foreach (AnimationBone bone in data.Bones)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BoneClassification classification = ClassifyBone(
                bone, streamBit, streamEnd, groups, slots, frameCount);
            if (!classification.Readable)
            {
                continue;
            }

            projectedRotations = checked(projectedRotations + classification.Rotations);
            if (projectedRotations > MaxDecodedRotations)
            {
                throw BudgetExceeded(data, projectedRotations);
            }
        }

        List<AnimationClipBone> bones = new();
        int unreadable = 0;
        long decodedRotations = 0;
        foreach (AnimationBone bone in data.Bones)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BoneClassification classification = ClassifyBone(
                bone, streamBit, streamEnd, groups, slots, frameCount);
            if (!classification.Readable)
            {
                unreadable++;
                continue;
            }

            // Defensive re-check: data.Bones is publicly assignable and a
            // caller-supplied list can change between the preflight and decode.
            if (classification.Rotations > MaxDecodedRotations - decodedRotations)
            {
                throw BudgetExceeded(data, decodedRotations + classification.Rotations);
            }

            decodedRotations += classification.Rotations;
            if (classification.IsBase)
            {
                bones.Add(new AnimationClipBone(
                    bone.NameHash,
                    0,
                    [ReadQuat(body, streamBit + bone.BitOffset, bone.NameHash)]));
                continue;
            }

            long at = streamBit + bone.BitOffset;
            // The per-frame sphere check bounds every accepted component to
            // roughly [-3, 65538], so a 24-bit delta cannot wrap these
            // accumulators before the next frame is rejected. The 64-bit type
            // is structural hardening, not a fix for an observed overflow;
            // group base/reset semantics remain unverified.
            long x = ReadBits(body, at, 16);
            long y = ReadBits(body, at + 16, 16);
            long z = ReadBits(body, at + 32, 16);
            List<Quaternion> rotations = new(frameCount) { BuildClipQuat(x, y, z, bone.NameHash) };
            long valueAt = at + BaseBits;
            int magnitudeMask = (1 << (classification.Bits - 1)) - 1;
            int signBit = 1 << (classification.Bits - 1);
            for (long frame = 0; frame < keys - groups; frame++)
            {
                if ((frame & 4095) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                for (int component = 0; component < 3; component++)
                {
                    int field = (int)ReadBits(body, valueAt, classification.Bits);
                    valueAt += classification.Bits;
                    int delta = (field & signBit) != 0
                        ? -(field & magnitudeMask)
                        : field & magnitudeMask;
                    switch (component)
                    {
                        case 0:
                            x += delta;
                            break;
                        case 1:
                            y += delta;
                            break;
                        default:
                            z += delta;
                            break;
                    }
                }

                rotations.Add(BuildClipQuat(x, y, z, bone.NameHash));
            }

            bones.Add(new AnimationClipBone(bone.NameHash, classification.Bits, rotations));
        }

        if (bones.Count == 0)
        {
            throw new ClassifiedReadException(
                AnimationClipReadKind.NoReadableRotationBlock,
                $"animation 0x{data.Head.NameHash:X16}: no readable rotation blocks.");
        }

        return new AnimationClip(
            data.Duration,
            data.KeyCount!.Value,
            groups,
            frameCount,
            bones,
            unreadable);
    }

    private static BoneClassification ClassifyBone(
        AnimationBone bone,
        long streamBit,
        long streamEnd,
        int groups,
        long slots,
        int frameCount)
    {
        long end = streamBit + bone.BitOffset + bone.BitLength;
        if (end > streamEnd || bone.BitLength < BaseBits)
        {
            return default;
        }

        if (bone.BitLength == AnimationData.BaseBlockBits)
        {
            return new BoneClassification(true, true, 0, 1);
        }

        long valueBits = bone.BitLength - 48L * groups - TrailerBits;
        if (valueBits < 0 || slots <= 0 || valueBits % slots != 0)
        {
            return default;
        }

        int bits = (int)(valueBits / slots);
        if (bits < 2 || bits > MaxValueBits)
        {
            return default;
        }

        return new BoneClassification(true, false, bits, frameCount);
    }

    private static ClassifiedReadException BudgetExceeded(AnimationData data, long rotations) =>
        new(
            AnimationClipReadKind.DecodedBudgetExceeded,
            $"animation 0x{data.Head.NameHash:X16}: decoded rotation budget exceeded: projected "
            + $"{rotations} rotations / {checked(rotations * QuaternionBytes)} bytes exceeds "
            + $"{MaxDecodedRotations} rotations / {MaxDecodedRotationBytes} bytes.");

    private readonly struct BoneClassification
    {
        public BoneClassification(bool readable, bool isBase, int bits, int rotations)
        {
            Readable = readable;
            IsBase = isBase;
            Bits = bits;
            Rotations = rotations;
        }

        public bool Readable { get; }

        public bool IsBase { get; }

        public int Bits { get; }

        public int Rotations { get; }
    }

    private static Quaternion ReadQuat(byte[] body, long bit, ulong nameHash)
    {
        int x = (int)ReadBits(body, bit, 16);
        int y = (int)ReadBits(body, bit + 16, 16);
        int z = (int)ReadBits(body, bit + 32, 16);
        return BuildClipQuat(x, y, z, nameHash);
    }

    private static Quaternion BuildClipQuat(long x, long y, long z, ulong nameHash)
    {
        try
        {
            return BuildQuat(x, y, z, nameHash);
        }
        catch (InvalidDataException ex)
        {
            throw new ClassifiedReadException(
                AnimationClipReadKind.RotationOutsideUnitSphere,
                ex.Message);
        }
    }

    private sealed class ClassifiedReadException : Exception
    {
        public ClassifiedReadException(AnimationClipReadKind kind, string message)
            : base(message)
        {
            Kind = kind;
        }

        public AnimationClipReadKind Kind { get; }
    }

    internal static Quaternion BuildQuat(long x, long y, long z, ulong nameHash)
    {
        double cx = x * 2.0 / 65535.0 - 1.0;
        double cy = y * 2.0 / 65535.0 - 1.0;
        double cz = z * 2.0 / 65535.0 - 1.0;
        double squared = cx * cx + cy * cy + cz * cz;
        if (!IsSquaredLengthWithinTolerance(squared))
        {
            throw new InvalidDataException(
                $"animation bone 0x{nameHash:X16}: quantized quaternion ({x}, {y}, {z}) is outside the unit sphere.");
        }

        double w = Math.Sqrt(Math.Max(0.0, 1.0 - squared));
        double length = Math.Sqrt(squared + w * w);
        return new Quaternion(
            (float)(cx / length),
            (float)(cy / length),
            (float)(cz / length),
            (float)(w / length));
    }

    internal static bool IsSquaredLengthWithinTolerance(double squared) =>
        squared <= 1.0 + SquaredLengthTolerance;

    private static uint ReadBits(byte[] body, long bit, int count)
    {
        ulong value = 0;
        int shift = 0;
        long at = bit >> 3;
        int offset = (int)(bit & 7);
        while (shift < count)
        {
            if (at < 0 || at >= body.Length)
            {
                throw new InvalidDataException("animation bit read is out of range.");
            }

            int take = Math.Min(8 - offset, count - shift);
            int mask = (1 << take) - 1;
            value |= (ulong)((body[at] >> offset) & mask) << shift;
            shift += take;
            at++;
            offset = 0;
        }

        return (uint)value;
    }
}

public sealed class AnimationClipBinding
{
    // Mirrors SkinDeformer's API-domain rotation margin so a clip accepted here
    // cannot be rejected later by the deformation boundary. Decoded tracks stay
    // inside 1e-6. Keep the two constants in sync.
    private const float RotationLengthSquaredTolerance = 1e-3f;

    private readonly AnimationClip _clip;
    private readonly int[] _tracks;

    private AnimationClipBinding(AnimationClip clip, int[] tracks)
    {
        _clip = clip;
        _tracks = tracks;
    }

    public int FrameCount => _clip.FrameCount;

    public int MappedBones => _tracks.Count(track => track >= 0);

    /// <summary>
    /// Binds a clip to a skeleton and validates the clip's sampling invariants at
    /// this public boundary. A positional record can be constructed or rewritten
    /// with <c>with</c>; rejecting here turns a late index or clamp failure into a
    /// diagnostic that names the invalid invariant. Reader output always passes.
    /// </summary>
    public static AnimationClipBinding Create(AnimationClip clip, SkeletonData skeleton)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(skeleton);
        ValidateClip(clip);
        ValidateSkeleton(skeleton);
        Dictionary<ulong, int> tracks = new();
        for (int index = 0; index < clip.Bones.Count; index++)
        {
            tracks.TryAdd(clip.Bones[index].NameHash, index);
        }

        int[] mapped = new int[skeleton.Bones.Count];
        Array.Fill(mapped, -1);
        for (int index = 0; index < mapped.Length; index++)
        {
            if (tracks.TryGetValue(skeleton.Bones[index].NameHash, out int track))
            {
                mapped[index] = track;
            }
        }

        return new AnimationClipBinding(clip, mapped);
    }

    private static void ValidateSkeleton(SkeletonData skeleton)
    {
        // SkeletonData is also publicly constructible; a missing list or record
        // would otherwise surface as a null dereference during mapping.
        if (skeleton.Bones is null)
        {
            throw new InvalidDataException("skeleton has no bone list.");
        }

        for (int index = 0; index < skeleton.Bones.Count; index++)
        {
            if (skeleton.Bones[index] is null)
            {
                throw new InvalidDataException($"skeleton bone {index} is missing.");
            }
        }
    }

    private static void ValidateClip(AnimationClip clip)
    {
        if (clip.FrameCount <= 0)
        {
            throw new InvalidDataException(
                $"animation clip frame count {clip.FrameCount} is not positive.");
        }

        // The positional record permits null despite the non-nullable annotation.
        if (clip.Bones is null)
        {
            throw new InvalidDataException("animation clip has no bone list.");
        }

        for (int index = 0; index < clip.Bones.Count; index++)
        {
            AnimationClipBone? bone = clip.Bones[index];
            if (bone is null)
            {
                throw new InvalidDataException($"animation clip bone {index} is missing.");
            }

            if (bone.Rotations is null)
            {
                throw new InvalidDataException(
                    $"animation clip bone 0x{bone.NameHash:X16} has no rotation list.");
            }

            // A static block keeps one key for the whole clip and sampling clamps
            // later keys to the last one, so a short track is valid; an empty
            // track is not.
            if (bone.Rotations.Count == 0)
            {
                throw new InvalidDataException(
                    $"animation clip bone 0x{bone.NameHash:X16} has no rotation keys.");
            }

            for (int key = 0; key < bone.Rotations.Count; key++)
            {
                ValidateRotation(bone.Rotations[key], bone.NameHash, key);
            }
        }
    }

    private static void ValidateRotation(Quaternion rotation, ulong boneHash, int key)
    {
        if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y)
            || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W))
        {
            throw new InvalidDataException(
                $"animation clip bone 0x{boneHash:X16} rotation {key} is not finite.");
        }

        float lengthSquared = rotation.LengthSquared();
        if (!(MathF.Abs(lengthSquared - 1f) <= RotationLengthSquaredTolerance))
        {
            throw new InvalidDataException(
                $"animation clip bone 0x{boneHash:X16} rotation {key} length squared "
                + $"{lengthSquared} is outside 1 +/- {RotationLengthSquaredTolerance}.");
        }
    }

    /// <summary>
    /// Samples a full explicit pose, using identity for bones without a track.
    /// Use <see cref="SampleTracks"/> when track presence matters.
    /// </summary>
    public Quaternion[] Sample(int frame)
    {
        Quaternion?[] tracks = SampleTracks(frame);
        Quaternion[] rotations = new Quaternion[tracks.Length];
        for (int index = 0; index < rotations.Length; index++)
        {
            rotations[index] = tracks[index] ?? Quaternion.Identity;
        }

        return rotations;
    }

    /// <summary>
    /// Samples one rotation per skeleton bone, preserving track presence:
    /// null for an unmapped bone and the sampled quaternion (including an
    /// explicit identity) for a mapped track.
    /// </summary>
    public Quaternion?[] SampleTracks(int frame)
    {
        int at = Math.Clamp(frame, 0, _clip.FrameCount - 1);
        Quaternion?[] rotations = new Quaternion?[_tracks.Length];
        for (int index = 0; index < rotations.Length; index++)
        {
            if (_tracks[index] < 0)
            {
                continue;
            }

            IReadOnlyList<Quaternion> track = _clip.Bones[_tracks[index]].Rotations;
            rotations[index] = track[Math.Min(at, track.Count - 1)];
        }

        return rotations;
    }
}
