// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;

namespace AptStudio.Core.Animations;

public enum AnimationEncoding
{
    Packed,
    Frames,
}

public sealed record AnimationBone(ulong NameHash, uint BitOffset, uint BitLength);

// WordOffset is the byte after the stored word count and is bit zero of the packed
// buffer; WordCount is the serialized qword count, even when PackedBits ends on a boundary.
public sealed record AnimationPackedLayout(
    int NodeTableOffset,
    int NodeCount,
    int FloatOffset,
    int FloatCount,
    int WordCountOffset,
    int WordCount,
    int WordOffset)
{
    public long LogicalWordBits => (long)WordCount * 64;
}

public readonly record struct AnimationTableDiscovery(
    bool Found,
    bool ScanExhausted,
    int CandidateCount,
    bool Ambiguous,
    int? SelectedOffset,
    int? SelectedCount)
{
    public static AnimationTableDiscovery None => default;

    public bool IsInferred => Found;
}

// FrameTerminators counts frame entries equal to the maximum frame, not a track count.
public sealed record AnimationData(
    AnimationHead Head,
    AnimationEncoding Encoding,
    float Duration,
    uint? KeyCount,
    uint PackedBits,
    ushort Flags,
    int PackedStreamOffset,
    IReadOnlyList<AnimationBone> Bones,
    int FrameEntries,
    int FrameTerminators,
    float LinkDuration)
{
    public const int FooterSize = 14;

    private const int MaxBoneRecordInspections = 262_144;

    public int BaseBones => Bones.Count(bone => bone.BitLength == BaseBlockBits);

    public int AnimatedBones => Bones.Count(bone => bone.BitLength > BaseBlockBits);

    public const uint BaseBlockBits = 142;

    public AnimationTableDiscovery BoneTable { get; init; } = AnimationTableDiscovery.None;

    public AnimationTableDiscovery FrameTable { get; init; } = AnimationTableDiscovery.None;

    public AnimationPackedLayout? PackedLayout { get; init; }

    public bool HasVerifiedPackedLayout => PackedLayout is not null;

    public static AnimationData Parse(
        AnimationHead head,
        byte[] body,
        byte[]? linkBlock,
        string source)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(body);
        if (body.Length < FooterSize)
        {
            throw new InvalidDataException(
                $"{source}: body is {body.Length} bytes, need {FooterSize}.");
        }

        int footer = body.Length - FooterSize;
        uint packedBits = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(footer));
        float duration = BinaryPrimitives.ReadSingleLittleEndian(body.AsSpan(footer + 4));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(footer + 8));
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(footer + 12));
        float? linkDuration = ReadLinkDuration(linkBlock);

        if (!float.IsFinite(duration))
        {
            if (linkDuration is not float fallback)
            {
                throw new InvalidDataException(
                    $"{source}: footer duration is not finite and the link block has no valid duration.");
            }

            duration = fallback;
        }

        AnimationEncoding encoding = packedBits > 0 ? AnimationEncoding.Packed : AnimationEncoding.Frames;
        if (duration < 0 || keyCount == uint.MaxValue)
        {
            encoding = AnimationEncoding.Frames;
            duration = linkDuration ?? 0f;
        }

        int stream = packedBits > 0 ? FindPackedStream(footer, packedBits) : -1;
        AnimationTableDiscovery boneTable = AnimationTableDiscovery.None;
        AnimationPackedLayout? packedLayout = null;
        IReadOnlyList<AnimationBone> bones;
        if (packedBits > 0)
        {
            BoneScan scan = ScanBones(body, footer, packedBits);
            if (scan.Exhausted)
            {
                // Bone exhaustion is fail-closed; no narrower scan may republish a table.
                bones = Array.Empty<AnimationBone>();
                boneTable = ExhaustedDiscovery(scan.ValidCandidates);
            }
            else
            {
                BoneCandidate? joinedCandidate = null;
                AnimationBone[]? joinedBones = null;
                int joins = 0;
                foreach (BoneCandidate candidate in scan.Candidates
                    .OrderByDescending(candidate => candidate.Count)
                    .ThenBy(candidate => candidate.Offset))
                {
                    AnimationBone[] candidateBones =
                        ReadCandidateBones(body, candidate, packedBits);
                    AnimationPackedLayout? layout = TryReadPackedLayout(
                        body, footer, packedBits, candidate, candidateBones);
                    if (layout is null)
                    {
                        continue;
                    }

                    joins++;
                    if (joinedCandidate is null)
                    {
                        joinedCandidate = candidate;
                        joinedBones = candidateBones;
                        packedLayout = layout;
                    }
                }

                if (joinedCandidate is { } joined)
                {
                    bones = joinedBones!;
                    boneTable = new AnimationTableDiscovery(
                        Found: true,
                        ScanExhausted: false,
                        CandidateCount: scan.ValidCandidates,
                        Ambiguous: joins > 1,
                        SelectedOffset: joined.Offset,
                        SelectedCount: joined.Count);
                    if (joins == 1)
                    {
                        stream = packedLayout!.WordOffset;
                    }
                    else
                    {
                        // Multiple exact joins do not identify one layout, so none is published.
                        packedLayout = null;
                    }
                }
                else
                {
                    // No exact join: fall back to the inferred stream origin and legacy table scan.
                    BoneScan fallback = ScanBones(
                        body, stream >= 0 ? stream : footer, packedBits);
                    if (fallback.Exhausted)
                    {
                        bones = Array.Empty<AnimationBone>();
                        boneTable = ExhaustedDiscovery(fallback.ValidCandidates);
                    }
                    else if (fallback.Candidates.Count > 0)
                    {
                        (bones, boneTable) = SelectLargest(
                            body, fallback, packedBits);
                    }
                    else
                    {
                        bones = Array.Empty<AnimationBone>();
                        boneTable = AnimationTableDiscovery.None;
                    }
                }
            }
        }
        else
        {
            bones = Array.Empty<AnimationBone>();
        }

        (int Entries, int Terminators, AnimationTableDiscovery Discovery) frame =
            encoding == AnimationEncoding.Frames
                ? ReadFrameTable(body, duration)
                : (0, 0, AnimationTableDiscovery.None);
        uint? reportedKeys = encoding == AnimationEncoding.Packed ? keyCount : null;

        return new AnimationData(
            head,
            encoding,
            duration,
            reportedKeys,
            packedBits,
            flags,
            stream,
            bones,
            frame.Entries,
            frame.Terminators,
            linkDuration ?? 0f)
        {
            BoneTable = boneTable,
            FrameTable = frame.Discovery,
            PackedLayout = packedLayout,
        };
    }

    private static AnimationPackedLayout? TryReadPackedLayout(
        byte[] body,
        int footer,
        uint packedBits,
        BoneCandidate candidate,
        IReadOnlyList<AnimationBone> bones)
    {
        int table = candidate.Offset;
        int count = candidate.Count;
        if (count <= 0 || bones.Count != count)
        {
            return null;
        }

        int floatAt = table + 4 + count * 12;
        if (floatAt < 0 || floatAt + 4 > footer)
        {
            return null;
        }

        uint floatCount = ReadUInt32(body, floatAt);
        if (floatCount > (uint)((footer - floatAt - 4) / 4))
        {
            return null;
        }

        int wordCountAt = floatAt + 4 + (int)floatCount * 4;
        if (wordCountAt + 4 > footer)
        {
            return null;
        }

        uint wordCount = ReadUInt32(body, wordCountAt);
        long wordBytes = (long)wordCount * 8;
        if (wordBytes != footer - (wordCountAt + 4))
        {
            return null;
        }

        long logicalBits = (long)wordCount * 64;
        if (logicalBits < packedBits || logicalBits - packedBits > 64)
        {
            return null;
        }

        if (bones[0].BitOffset != 0
            || bones[^1].BitOffset >= packedBits)
        {
            return null;
        }

        for (int index = 1; index < bones.Count; index++)
        {
            if (bones[index].BitOffset < bones[index - 1].BitOffset)
            {
                return null;
            }
        }

        return new AnimationPackedLayout(
            table,
            count,
            floatAt,
            (int)floatCount,
            wordCountAt,
            (int)wordCount,
            wordCountAt + 4);
    }

    private static uint ReadUInt32(byte[] body, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset));

    private static float? ReadLinkDuration(byte[]? linkBlock)
    {
        if (linkBlock is null || linkBlock.Length < 16)
        {
            return null;
        }

        float duration = BinaryPrimitives.ReadSingleLittleEndian(linkBlock.AsSpan(12));
        return float.IsFinite(duration) && duration >= 0 ? duration : null;
    }

    private static int FindPackedStream(int footer, uint packedBits)
    {
        long expected = footer - ((packedBits + 7L) / 8);
        return expected >= 0 && expected < footer ? (int)expected : -1;
    }

    private readonly record struct BoneCandidate(int Offset, int Count);

    private sealed record BoneScan(
        List<BoneCandidate> Candidates,
        int ValidCandidates,
        bool Exhausted);

    private static BoneScan ScanBones(byte[] body, int limit, uint packedBits)
    {
        List<BoneCandidate> candidates = new();
        limit = Math.Min(limit, body.Length - FooterSize);
        if (limit < 16)
        {
            return new BoneScan(candidates, 0, Exhausted: false);
        }

        int recordInspections = 0;
        int validCandidates = 0;
        bool exhausted = false;
        for (int at = 0; at + 4 <= limit; at += 2)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at));
            if (count is 0 or > 4096)
            {
                continue;
            }

            long end = at + 4L + count * 12L;
            if (end > limit)
            {
                continue;
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at + 12)) != 0)
            {
                continue;
            }

            bool valid = true;
            uint previous = 0;
            for (int i = 0; i < count; i++)
            {
                if (recordInspections >= MaxBoneRecordInspections)
                {
                    exhausted = true;
                    break;
                }

                recordInspections++;
                int record = at + 4 + i * 12;
                ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(record));
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(record + 8));
                if (hash == 0 || offset < previous || offset >= packedBits)
                {
                    valid = false;
                    break;
                }

                previous = offset;
            }

            if (exhausted)
            {
                break;
            }

            if (!valid)
            {
                continue;
            }

            validCandidates++;
            candidates.Add(new BoneCandidate(at, (int)count));
        }

        return new BoneScan(candidates, validCandidates, exhausted);
    }

    private static (AnimationBone[] Bones, AnimationTableDiscovery Discovery) SelectLargest(
        byte[] body,
        BoneScan scan,
        uint packedBits)
    {
        BoneCandidate best = default;
        int bestCount = 0;
        int ties = 0;
        foreach (BoneCandidate candidate in scan.Candidates)
        {
            if (candidate.Count > bestCount)
            {
                best = candidate;
                bestCount = candidate.Count;
                ties = 1;
            }
            else if (candidate.Count == bestCount)
            {
                ties++;
            }
        }

        AnimationBone[] bones = ReadCandidateBones(body, best, packedBits);
        return (
            bones,
            new AnimationTableDiscovery(
                Found: true,
                ScanExhausted: false,
                CandidateCount: scan.ValidCandidates,
                Ambiguous: ties > 1,
                SelectedOffset: best.Offset,
                SelectedCount: best.Count));
    }

    private static AnimationBone[] ReadCandidateBones(
        byte[] body,
        BoneCandidate candidate,
        uint packedBits)
    {
        AnimationBone[] bones = new AnimationBone[candidate.Count];
        for (int i = 0; i < candidate.Count; i++)
        {
            int record = candidate.Offset + 4 + i * 12;
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(record));
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(record + 8));
            uint next = i + 1 < candidate.Count
                ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(record + 20))
                : packedBits;
            bones[i] = new AnimationBone(hash, offset, next - offset);
        }

        return bones;
    }

    private static AnimationTableDiscovery ExhaustedDiscovery(int candidates) =>
        new(
            Found: false,
            ScanExhausted: true,
            CandidateCount: candidates,
            Ambiguous: false,
            SelectedOffset: null,
            SelectedCount: null);

    private static (int Entries, int Terminators, AnimationTableDiscovery Discovery)
        ReadFrameTable(byte[] body, float duration)
    {
        int limit = Math.Min(body.Length - FooterSize, 4096);
        int tries = 0;
        int matches = 0;
        int selectedOffset = -1;
        int selectedEntries = 0;
        int selectedMaxEntries = 0;
        bool exhausted = false;
        int at = 0;
        while (at + 4 <= limit)
        {
            if (tries >= 16)
            {
                exhausted = true;
                break;
            }

            uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at));
            if (count is 0 or > 200_000 || at + 4L + count * 2L > body.Length - FooterSize)
            {
                at += 4;
                continue;
            }

            tries++;
            ushort max = 0;
            for (int i = 0; i < count; i++)
            {
                ushort value = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at + 4 + i * 2));
                if (value > max)
                {
                    max = value;
                }
            }

            float expected = duration * 60f;
            if (max == 0 || Math.Abs(max - expected) > 2f)
            {
                at += 4;
                continue;
            }

            int maxEntries = 0;
            for (int i = 0; i < count; i++)
            {
                if (BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at + 4 + i * 2)) == max)
                {
                    maxEntries++;
                }
            }

            if (matches == 0)
            {
                selectedOffset = at;
                selectedEntries = (int)count;
                selectedMaxEntries = maxEntries;
            }

            matches++;
            at += 4;
        }

        if (selectedOffset < 0 && !exhausted)
        {
            return (0, 0, AnimationTableDiscovery.None);
        }

        return (
            selectedEntries,
            selectedMaxEntries,
            new AnimationTableDiscovery(
                Found: selectedOffset >= 0,
                ScanExhausted: exhausted,
                CandidateCount: matches,
                Ambiguous: matches > 1,
                SelectedOffset: selectedOffset >= 0 ? selectedOffset : null,
                SelectedCount: selectedOffset >= 0 ? selectedEntries : null));
    }
}
