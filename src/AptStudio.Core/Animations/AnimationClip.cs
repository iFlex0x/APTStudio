// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;
using AptStudio.Core.Collections;
using AptStudio.Core.Skeletons;

namespace AptStudio.Core.Animations;

public sealed record AnimationClipBone(
    ulong NameHash,
    int ValueBits,
    IReadOnlyList<Quaternion> Rotations)
{
    public IReadOnlyList<Quaternion> Rotations { get; } = PublishedList<Quaternion>.Copy(Rotations);
}

public sealed record AnimationClip(
    float Duration,
    uint KeyCount,
    int GroupCount,
    int FrameCount,
    IReadOnlyList<AnimationClipBone> Bones,
    int UnreadableBones)
{
    public IReadOnlyList<AnimationClipBone> Bones { get; } =
        PublishedList<AnimationClipBone>.Copy(Bones);

    /// <summary>
    /// Number of declared keys that are not present in the value stream. The
    /// reader emits <see cref="FrameCount"/> samples for the first keys. The
    /// final keys are a nominal group tail: their correspondence to decoded
    /// frames is not established, so playback holds the last decoded frame.
    /// </summary>
    public int MissingTailFrames => HasVerifiedTiming || IsVerified
        ? 0
        : Math.Max(0, (int)Math.Min(KeyCount, (uint)int.MaxValue) - FrameCount);

    /// <summary>Measured packed key rate: 30 or 60 keys per second.</summary>
    public int KeyRate { get; init; } = 30;

    /// <summary>
    /// True when the clip came from the exact counted packed subrecord and its
    /// node descriptors consumed exactly the stored bit range. Decoded sampled
    /// transforms are verified against the shipped sampler. Pose application,
    /// rig occurrence and renderer fidelity remain separate open questions.
    /// </summary>
    public bool IsVerified { get; init; }

    /// <summary>
    /// True when the exact counted layout was decoded but one or more nodes
    /// could not be read. Sampled transforms that are present are exact; the
    /// clip is not a complete bone set.
    /// </summary>
    public bool IsPartial { get; init; }

    /// <summary>
    /// True for a counted-layout clip, complete or partial. The 30/60 Hz key
    /// grid and final-key clamp are established even when some nodes are
    /// unreadable.
    /// </summary>
    public bool HasVerifiedTiming { get; init; }

    /// <summary>
    /// True for the legacy inferred packed rotation preview. Its file origin,
    /// key correspondence and/or input conversion are not established. The
    /// output is diagnostic only; it is not supported playback.
    /// </summary>
    public bool IsExperimental { get; init; }
}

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

    /// <summary>
    /// Legacy classification retained for source compatibility. The reader now
    /// reconstructs over-unit components with the engine's sqrt(abs(...)) rule
    /// instead of rejecting them, so this kind is no longer produced.
    /// </summary>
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

    public bool IsExperimental => Clip?.IsExperimental == true;

    public bool IsVerified => Clip?.IsVerified == true;

    public bool IsPartial => Clip?.IsPartial == true;
}

public static class AnimationClipReader
{
    private const int BaseBits = 48;
    private const int TrailerBits = 94;
    private const int MaxValueBits = 24;

    /// <summary>
    /// Animation-local policy limit for decoded quaternion payload. This is a
    /// resource policy, not a measured accepted-corpus maximum: the largest
    /// measured packed body decodes 366,491 rotations (about 5.6 MiB), and the
    /// 32 MiB body cap alone still admits substantially more reachable output.
    /// 16 MiB is half the 32 MiB body cap and about 2.9x the measured maximum.
    /// The cap is policy, not a measured corpus maximum.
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
    /// allocation, once per bone and every 4,096 frames within a track.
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

        if (data.PackedLayout is { } layout)
        {
            return ReadVerifiedCore(data, body, layout, cancellationToken);
        }

        return ReadLegacyCore(data, body, cancellationToken);
    }

    private static AnimationClip ReadVerifiedCore(
        AnimationData data,
        byte[] body,
        AnimationPackedLayout layout,
        CancellationToken cancellationToken)
    {
        long keys = data.KeyCount ?? 0;
        if (keys <= 0 || keys > 100_000)
        {
            throw new ClassifiedReadException(
                AnimationClipReadKind.MalformedData,
                $"animation 0x{data.Head.NameHash:X16}: key count {keys} is out of range.");
        }

        int keyCount = (int)keys;
        int groups = (keyCount + 31) / 32;
        long wordBits = layout.LogicalWordBits;
        long projected = 0;
        int unreadable = 0;
        int unsupportedOneBit = 0;
        List<VerifiedNode> readable = new();
        for (int index = 0; index < data.Bones.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AnimationBone bone = data.Bones[index];
            long end = index + 1 < data.Bones.Count
                ? data.Bones[index + 1].BitOffset
                : data.PackedBits;
            if (bone.BitOffset > end || end > data.PackedBits || end > wordBits)
            {
                unreadable++;
                continue;
            }

            try
            {
                long at = bone.BitOffset;
                _ = ReadDescriptor(body, layout, ref at, keyCount, groups);
                Descriptor rotation = ReadDescriptor(
                    body, layout, ref at, keyCount, groups);
                _ = ReadDescriptor(body, layout, ref at, keyCount, groups);
                if (at != end)
                {
                    unreadable++;
                    continue;
                }

                if (rotation.Width == 1)
                {
                    unsupportedOneBit++;
                    unreadable++;
                    continue;
                }

                long count = rotation.Kind switch
                {
                    DescriptorKind.StaticRotation => 1,
                    DescriptorKind.DynamicRotation => keyCount,
                    _ => throw new InvalidDataException(
                        $"animation bone 0x{bone.NameHash:X16}: unsupported rotation descriptor."),
                };
                projected = checked(projected + count);
                if (projected > MaxDecodedRotations)
                {
                    throw new ClassifiedReadException(
                        AnimationClipReadKind.DecodedBudgetExceeded,
                        $"animation 0x{data.Head.NameHash:X16}: decoded rotation budget exceeded: "
                        + $"{projected} rotations exceeds {MaxDecodedRotations}.");
                }

                readable.Add(new VerifiedNode(bone, rotation));
            }
            catch (InvalidDataException)
            {
                unreadable++;
            }
        }

        if (readable.Count == 0)
        {
            throw new ClassifiedReadException(
                AnimationClipReadKind.NoReadableRotationBlock,
                $"animation 0x{data.Head.NameHash:X16}: no readable rotation blocks."
                + (unsupportedOneBit == 0 ? "" : " One-bit rotation descriptors are unsupported."));
        }

        List<AnimationClipBone> bones = new(readable.Count);
        foreach (VerifiedNode node in readable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<Quaternion> rotations = DecodeRotation(
                body, layout, node.Rotation, keyCount, groups,
                node.Bone.NameHash, cancellationToken);
            bones.Add(new AnimationClipBone(
                node.Bone.NameHash, node.Rotation.Width, rotations));
        }

        return new AnimationClip(
            data.Duration,
            data.KeyCount!.Value,
            groups,
            keyCount,
            PublishedList<AnimationClipBone>.Take(bones),
            unreadable)
        {
            KeyRate = (data.Flags & 0x100) != 0 ? 60 : 30,
            IsVerified = unreadable == 0,
            IsPartial = unreadable > 0,
            HasVerifiedTiming = true,
            IsExperimental = false,
        };
    }

    private readonly record struct VerifiedNode(
        AnimationBone Bone,
        Descriptor Rotation);

    // Exact frame sampler path is 0x141857400 for frame tables; packed sampling
    // uses 0x14184E5B0 -> 0x141851B00. This decoder follows the same descriptor
    // grammar and grouped base/delta layout rather than treating a node's first
    // 48 bits as a quaternion.
    private static Descriptor ReadDescriptor(
        byte[] body,
        AnimationPackedLayout layout,
        ref long at,
        int keys,
        int groups)
    {
        int mode = (int)ReadWordBits(body, layout, at, 5);
        int width = (int)ReadWordBits(body, layout, at + 5, 5);
        at += 10;
        DescriptorKind kind;
        long payload = at;
        if (width == 0)
        {
            if (mode <= 1)
            {
                uint index = ReadWordBits(body, layout, ref at, 32);
                if (!IsFloatTriple(index, layout.FloatCount))
                {
                    throw new InvalidDataException(
                        $"packed vector index {index} is outside the {layout.FloatCount}-float pool.");
                }

                kind = DescriptorKind.StaticVector;
            }
            else
            {
                uint origin = ReadWordBits(body, layout, ref at, 32);
                uint extent = ReadWordBits(body, layout, ref at, 32);
                if (!IsFloatTriple(origin, layout.FloatCount)
                    || !IsFloatTriple(extent, layout.FloatCount))
                {
                    throw new InvalidDataException(
                        $"packed vector range {origin}/{extent} is outside the {layout.FloatCount}-float pool.");
                }

                at += 3L * keys * mode;
                kind = DescriptorKind.DynamicVector;
            }
        }
        else if (mode <= 1)
        {
            at += 3L * width;
            kind = DescriptorKind.StaticRotation;
        }
        else
        {
            at += 3L * (groups * (long)width + (keys - groups) * (long)mode);
            kind = DescriptorKind.DynamicRotation;
        }

        if (at > layout.LogicalWordBits)
        {
            throw new InvalidDataException(
                "packed descriptor exceeds the stored word array.");
        }

        return new Descriptor(mode, width, payload, kind);
    }

    private static IReadOnlyList<Quaternion> DecodeRotation(
        byte[] body,
        AnimationPackedLayout layout,
        Descriptor descriptor,
        int keys,
        int groups,
        ulong nameHash,
        CancellationToken cancellationToken)
    {
        if (descriptor.Width <= 0)
        {
            throw new InvalidDataException(
                $"animation bone 0x{nameHash:X16}: rotation descriptor has no width.");
        }

        if (descriptor.Kind == DescriptorKind.StaticRotation)
        {
            long at = descriptor.Payload;
            int x = (int)ReadWordBits(body, layout, ref at, descriptor.Width);
            int y = (int)ReadWordBits(body, layout, ref at, descriptor.Width);
            int z = (int)ReadWordBits(body, layout, ref at, descriptor.Width);
            return [BuildClipQuat(x, y, z, descriptor.Width, nameHash)];
        }

        if (descriptor.Kind != DescriptorKind.DynamicRotation)
        {
            throw new InvalidDataException(
                $"animation bone 0x{nameHash:X16}: unsupported rotation descriptor.");
        }

        List<Quaternion> rotations = new(keys);
        for (int group = 0; group < groups; group++)
        {
            // Each group starts at a 32-key boundary; check before its base sample.
            if ((group & 127) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            long at = descriptor.Payload
                + group * 3L * (descriptor.Width + 31L * descriptor.Mode);
            long x = ReadWordBits(body, layout, ref at, descriptor.Width);
            long y = ReadWordBits(body, layout, ref at, descriptor.Width);
            long z = ReadWordBits(body, layout, ref at, descriptor.Width);
            rotations.Add(BuildClipQuat(x, y, z, descriptor.Width, nameHash));
            for (int step = 1; step < 32; step++)
            {
                int key = group * 32 + step;
                if (key >= keys)
                {
                    break;
                }

                long dx = ReadSignedField(
                    body, layout, ref at, descriptor.Mode);
                long dy = ReadSignedField(
                    body, layout, ref at, descriptor.Mode);
                long dz = ReadSignedField(
                    body, layout, ref at, descriptor.Mode);
                x += dx;
                y += dy;
                z += dz;
                rotations.Add(BuildClipQuat(x, y, z, descriptor.Width, nameHash));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (rotations.Count != keys)
        {
            throw new InvalidDataException(
                $"animation bone 0x{nameHash:X16}: decoded {rotations.Count} keys, expected {keys}.");
        }

        return rotations;
    }

    private static long ReadSignedField(
        byte[] body,
        AnimationPackedLayout layout,
        ref long at,
        int width)
    {
        long field = ReadWordBits(body, layout, ref at, width);
        long sign = 1L << (width - 1);
        long magnitude = field & (sign - 1);
        return (field & sign) != 0 ? -magnitude : magnitude;
    }

    private static uint ReadWordBits(
        byte[] body,
        AnimationPackedLayout layout,
        ref long at,
        int count)
    {
        uint value = ReadWordBits(body, layout, at, count);
        at += count;
        return value;
    }

    private static uint ReadWordBits(
        byte[] body,
        AnimationPackedLayout layout,
        long bit,
        int count)
    {
        if (bit < 0 || count <= 0 || count > 32 || bit + count > layout.LogicalWordBits)
        {
            throw new InvalidDataException(
                $"packed bit read [{bit}, {bit + count}) is outside the stored word array.");
        }

        long word = bit >> 5;
        int shift = (int)(bit & 31);
        int wordAt = layout.WordOffset + (int)word * 4;
        ulong value = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(wordAt));
        long next = word + 1;
        if (next < layout.WordCount * 2L)
        {
            value |= (ulong)BinaryPrimitives.ReadUInt32LittleEndian(
                body.AsSpan(wordAt + 4)) << 32;
        }

        return (uint)((value >> shift) & ((1UL << count) - 1));
    }

    private static bool IsFloatTriple(uint index, int count) =>
        count >= 3 && index <= (uint)count - 3;

    private enum DescriptorKind
    {
        StaticVector,
        DynamicVector,
        StaticRotation,
        DynamicRotation,
    }

    private readonly record struct Descriptor(
        int Mode,
        int Width,
        long Payload,
        DescriptorKind Kind);

    private static AnimationClip ReadLegacyCore(
        AnimationData data, byte[] body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
            // Legacy deltas accumulate in 64 bits; their group reset rules are unverified.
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

            bones.Add(new AnimationClipBone(
                bone.NameHash, classification.Bits, PublishedList<Quaternion>.Take(rotations)));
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
            PublishedList<AnimationClipBone>.Take(bones),
            unreadable)
        {
            // Diagnostic preview only. The builder arithmetic is measured, but
            // the file input transformation, key correspondence and runtime
            // normalization are unverified.
            IsExperimental = true,
        };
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

    private static Quaternion BuildClipQuat(long x, long y, long z, ulong nameHash) =>
        BuildClipQuat(x, y, z, 16, nameHash);

    private static Quaternion BuildClipQuat(
        long x, long y, long z, int width, ulong nameHash)
    {
        try
        {
            return BuildQuat(x, y, z, width, nameHash);
        }
        catch (InvalidDataException ex)
        {
            throw new ClassifiedReadException(
                AnimationClipReadKind.MalformedData,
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

    // The runtime builder (0x141DB5160 in the measured build) uses unsigned
    // offset-binary input and sqrt(abs(1 - x*x - y*y - z*z)). The abs matters
    // for over-unit triples. Runtime output is unnormalized; SkinDeformer
    // requires a unit quaternion. Legacy file-to-runtime mapping remains inferred.
    internal static Quaternion BuildQuat(long x, long y, long z, ulong nameHash) =>
        BuildQuat(x, y, z, 16, nameHash);

    internal static Quaternion BuildQuat(
        long x, long y, long z, int width, ulong nameHash)
    {
        if (width is < 2 or > 31)
        {
            throw new InvalidDataException(
                $"animation bone 0x{nameHash:X16}: quantized component width {width} is out of range.");
        }

        double denominator = (1L << width) - 1;
        double cx = x * 2.0 / denominator - 1.0;
        double cy = y * 2.0 / denominator - 1.0;
        double cz = z * 2.0 / denominator - 1.0;
        double squared = cx * cx + cy * cy + cz * cz;
        if (!double.IsFinite(squared))
        {
            throw new InvalidDataException(
                $"animation bone 0x{nameHash:X16}: quantized components ({x}, {y}, {z}) are not finite.");
        }

        double w = Math.Sqrt(Math.Abs(1.0 - squared));
        double length = Math.Sqrt(squared + w * w);
        if (!double.IsFinite(length) || length <= 0.0)
        {
            throw new InvalidDataException(
                $"animation bone 0x{nameHash:X16}: quantized components ({x}, {y}, {z}) do not form a rotation.");
        }

        return new Quaternion(
            (float)(cx / length),
            (float)(cy / length),
            (float)(cz / length),
            (float)(w / length));
    }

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

    /// <summary>Declared footer key count.</summary>
    public int KeyCount => (int)Math.Min(_clip.KeyCount, (uint)int.MaxValue);

    /// <summary>Declared keys at the end that the value stream does not carry; held nominally.</summary>
    public int MissingTailFrames => _clip.MissingTailFrames;

    /// <summary>Measured 30/60 Hz key rate for counted-layout clips.</summary>
    public int KeyRate => _clip.KeyRate;

    public bool IsExperimental => _clip.IsExperimental;

    public bool IsVerified => _clip.IsVerified;

    public bool IsPartial => _clip.IsPartial;

    public bool HasVerifiedTiming => _clip.HasVerifiedTiming;

    public int BoneCount => _tracks.Length;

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

        for (int index = 0; index < clip.Bones.Count; index++)
        {
            AnimationClipBone? bone = clip.Bones[index];
            if (bone is null)
            {
                throw new InvalidDataException($"animation clip bone {index} is missing.");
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
        Quaternion?[] rotations = new Quaternion?[_tracks.Length];
        SampleTracksInto(rotations, frame);
        return rotations;
    }

    /// <summary>
    /// Samples into a caller-owned per-skeleton buffer so pose playback does not
    /// allocate a new track array for every frame.
    /// </summary>
    public void SampleTracksInto(Quaternion?[] target, int frame)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Length < _tracks.Length)
        {
            throw new ArgumentException(
                $"track buffer is {target.Length} entries, need {_tracks.Length}.",
                nameof(target));
        }

        int at = Math.Clamp(frame, 0, _clip.FrameCount - 1);
        Array.Clear(target, 0, _tracks.Length);
        for (int index = 0; index < _tracks.Length; index++)
        {
            if (_tracks[index] < 0)
            {
                continue;
            }

            IReadOnlyList<Quaternion> track = _clip.Bones[_tracks[index]].Rotations;
            target[index] = track[Math.Min(at, track.Count - 1)];
        }
    }
}
