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
/// Counted packed subrecord: node table, float pool and stored u64 word array.
/// <see cref="WordOffset"/> is the byte immediately after the stored word count
/// and is bit zero of the shared packed buffer. <see cref="WordCount"/> is the
/// serialized qword count; it is authoritative even when the logical
/// <see cref="AnimationData.PackedBits"/> ends on a qword boundary.
/// </summary>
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
/// True when more than one counted layout joins (the largest join is retained
/// as table evidence but no verified <see cref="AnimationData.PackedLayout"/> is
/// published), or when no layout joins and more than one fully valid bone
/// candidate ties on the largest record count (the earliest is kept), or when
/// more than one frame candidate matched the inferred duration rule (the first
/// is kept).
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

/// <summary>
/// Parsed animation metadata. Frame-table discovery is inferred, not a proven
/// format table; <paramref name="FrameTerminators"/> counts entries equal to
/// the maximum frame and is not a verified track or key count.
/// </summary>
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

    /// <summary>
    /// Exact counted packed subrecord when the node table, float pool and word
    /// array join end-to-end and exactly one candidate joins. Null means the
    /// body uses the legacy inferred layout, has no packed payload, or has
    /// multiple ambiguous joins. Ambiguity remains visible on
    /// <see cref="BoneTable"/>.
    /// </summary>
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
            // The semantic array extents are node table, float pool, stored word
            // array, footer; a candidate is accepted only when all four join with
            // no bytes unaccounted for. A larger structurally valid table can be
            // a prefix decoy, so every candidate found within the record budget is
            // tested, largest first. The sum of candidate record counts is bounded
            // by the same MaxBoneRecordInspections budget used by the scan.
            BoneScan scan = ScanBones(body, footer, packedBits);
            if (scan.Exhausted)
            {
                // Bone exhaustion is fail-closed. A narrower legacy scan must not
                // republish a table and erase the evidence that discovery stopped.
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
                        // Multiple exact joins cannot corroborate one counted
                        // layout. Keep the selected table and the ambiguity
                        // evidence, but publish no packed layout so verified
                        // clip authority cannot be claimed from it.
                        packedLayout = null;
                    }
                }
                else
                {
                    // Legacy bodies with a different prefix or unmeasured arrays
                    // keep the previously shipped inferred stream origin. They are
                    // not reported as verified and the clip reader marks them
                    // experimental. The narrower scan preserves the old fallback
                    // boundary, including its fail-closed exhaustion result.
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

        // A partially scanned window must not publish a table selected without
        // seeing later candidates. The caller stops on this result; it never
        // runs the legacy fallback after exhaustion.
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

            // Counting entries equal to the maximum frame is a byte observation.
            // It does not establish the number of tracks or keys.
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
