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

/// <summary>
/// Machine-readable evidence for a scanned bone or frame table. The structural
/// checks are derived from the body bytes, but no discovery is byte-verified
/// format truth: the table location, selection rule and format role are
/// heuristics. <see cref="IsInferred"/> is true for every selected table.
/// </summary>
/// <param name="Found">
/// True when a candidate was selected. False when none passed the checks, or
/// when bone discovery stopped before the window was fully examined.
/// </param>
/// <param name="ScanExhausted">
/// True when a work or candidate cap stopped discovery before the whole window
/// was examined. Bone exhaustion is fail-closed and publishes no table. A frame
/// table can be found and still be marked exhausted; that first match is
/// provisional because later candidates were not inspected.
/// </param>
/// <param name="CandidateCount">
/// Number of fully validated candidates considered. For bones it is every
/// candidate that passed all byte-level record checks; for frames it is every
/// candidate that matched the inferred duration rule.
/// </param>
/// <param name="Ambiguous">
/// True when more than one fully valid bone candidate tied on the winning record
/// count (the earliest is kept), or when more than one frame candidate matched
/// the inferred duration rule (the first is kept).
/// </param>
/// <param name="SelectedOffset">
/// Byte offset of the selected candidate, or null when nothing was selected.
/// </param>
/// <param name="SelectedCount">
/// Record count of the selected bone candidate, or entry count of the selected
/// frame candidate; null when nothing was selected.
/// </param>
public readonly record struct AnimationTableDiscovery(
    bool Found,
    bool ScanExhausted,
    int CandidateCount,
    bool Ambiguous,
    int? SelectedOffset,
    int? SelectedCount)
{
    /// <summary>No table was discovered and the scan was not exhausted.</summary>
    public static AnimationTableDiscovery None => default;

    /// <summary>
    /// True when a table was selected. The structural checks are byte-derived,
    /// but the location and selection rule remain inferred, so a selected table
    /// is never byte-verified format truth.
    /// </summary>
    public bool IsInferred => Found;
}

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

    // 64 full 4096-record tables. The parser's own candidate cap is 4096
    // records, so this bounds the record pass far above a legitimate table
    // while removing the unbounded inner-work amplification.
    private const int MaxBoneRecordInspections = 262_144;

    public int BaseBones => Bones.Count(bone => bone.BitLength == BaseBlockBits);

    public int AnimatedBones => Bones.Count(bone => bone.BitLength > BaseBlockBits);

    public const uint BaseBlockBits = 142;

    /// <summary>
    /// Discovery evidence for the packed bone table.
    /// <see cref="AnimationTableDiscovery.None"/> means no table was selected
    /// and the scan was not exhausted: discovery was either not attempted for
    /// this encoding, or it was attempted and found no candidate without
    /// exhausting the record budget. An attempted scan that exhausts is not
    /// <see cref="AnimationTableDiscovery.None"/>; it reports
    /// <see cref="AnimationTableDiscovery.ScanExhausted"/> true with
    /// <see cref="AnimationTableDiscovery.Found"/> false and a null selection,
    /// because bone exhaustion is fail-closed. This additive init property
    /// keeps the positional constructor and <c>with</c> expressions working,
    /// and caller-constructed data defaults to
    /// <see cref="AnimationTableDiscovery.None"/>. It participates in record
    /// equality and <c>ToString</c>; no current consumer compares or prints
    /// whole <see cref="AnimationData"/> instances.
    /// </summary>
    public AnimationTableDiscovery BoneTable { get; init; } = AnimationTableDiscovery.None;

    /// <summary>
    /// Discovery evidence for the frame table.
    /// <see cref="AnimationTableDiscovery.None"/> means no table was selected
    /// and the scan was not exhausted: discovery was either not attempted for
    /// this encoding, or it was attempted and found no matching candidate
    /// without exhausting the candidate cap. An attempted scan that exhausts is
    /// not <see cref="AnimationTableDiscovery.None"/>; it reports
    /// <see cref="AnimationTableDiscovery.ScanExhausted"/> true, and may retain
    /// a provisional first match. This additive init property participates in
    /// record equality and <c>ToString</c>; no current consumer compares or
    /// prints whole <see cref="AnimationData"/> instances.
    /// </summary>
    public AnimationTableDiscovery FrameTable { get; init; } = AnimationTableDiscovery.None;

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

        int stream = packedBits > 0 ? FindPackedStream(body, footer, packedBits) : -1;
        AnimationTableDiscovery boneTable = AnimationTableDiscovery.None;
        IReadOnlyList<AnimationBone> bones;
        if (packedBits > 0)
        {
            (bones, boneTable) = ReadBones(body, stream > 0 ? stream : footer, packedBits);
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
        };
    }

    private static float? ReadLinkDuration(byte[]? linkBlock)
    {
        if (linkBlock is null || linkBlock.Length < 16)
        {
            return null;
        }

        float duration = BinaryPrimitives.ReadSingleLittleEndian(linkBlock.AsSpan(12));
        return float.IsFinite(duration) && duration >= 0 ? duration : null;
    }

    private static int FindPackedStream(byte[] body, int footer, uint packedBits)
    {
        long expected = footer - ((packedBits + 7L) / 8);
        return expected >= 0 && expected < footer ? (int)expected : -1;
    }

    private static (IReadOnlyList<AnimationBone> Bones, AnimationTableDiscovery Discovery)
        ReadBones(byte[] body, int limit, uint packedBits)
    {
        limit = Math.Min(limit, body.Length - FooterSize);
        if (limit < 16)
        {
            return (Array.Empty<AnimationBone>(), AnimationTableDiscovery.None);
        }

        int recordInspections = 0;
        int validCandidates = 0;
        int bestAt = -1;
        int bestCount = 0;
        int bestTies = 0;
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
            if (count > bestCount)
            {
                bestAt = at;
                bestCount = (int)count;
                bestTies = 1;
            }
            else if (count == bestCount)
            {
                bestTies++;
            }
        }

        if (exhausted)
        {
            // A partially scanned window must not publish a table selected
            // without seeing later candidates. Fail closed and report it.
            return (
                Array.Empty<AnimationBone>(),
                new AnimationTableDiscovery(
                    Found: false,
                    ScanExhausted: true,
                    CandidateCount: validCandidates,
                    Ambiguous: false,
                    SelectedOffset: null,
                    SelectedCount: null));
        }

        if (bestAt < 0)
        {
            return (Array.Empty<AnimationBone>(), AnimationTableDiscovery.None);
        }

        AnimationBone[] bones = new AnimationBone[bestCount];
        for (int i = 0; i < bestCount; i++)
        {
            int record = bestAt + 4 + i * 12;
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(record));
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(record + 8));
            uint next = i + 1 < bestCount
                ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(record + 20))
                : packedBits;
            bones[i] = new AnimationBone(hash, offset, next - offset);
        }

        return (
            bones,
            new AnimationTableDiscovery(
                Found: true,
                ScanExhausted: false,
                CandidateCount: validCandidates,
                Ambiguous: bestTies > 1,
                SelectedOffset: bestAt,
                SelectedCount: bestCount));
    }

    private static (int Entries, int Terminators, AnimationTableDiscovery Discovery)
        ReadFrameTable(byte[] body, float duration)
    {
        int limit = Math.Min(body.Length - FooterSize, 4096);
        int tries = 0;
        int matches = 0;
        int selectedOffset = -1;
        int selectedEntries = 0;
        int selectedTerminators = 0;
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

            int terminators = 0;
            for (int i = 0; i < count; i++)
            {
                if (BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at + 4 + i * 2)) == max)
                {
                    terminators++;
                }
            }

            if (matches == 0)
            {
                selectedOffset = at;
                selectedEntries = (int)count;
                selectedTerminators = terminators;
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
            selectedTerminators,
            new AnimationTableDiscovery(
                Found: selectedOffset >= 0,
                ScanExhausted: exhausted,
                CandidateCount: matches,
                Ambiguous: matches > 1,
                SelectedOffset: selectedOffset >= 0 ? selectedOffset : null,
                SelectedCount: selectedOffset >= 0 ? selectedEntries : null));
    }
}
