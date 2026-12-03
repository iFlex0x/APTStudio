// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Animations;

namespace AptStudio.Core.Tests.Animations;

public sealed class AnimationDataDiscoveryTests
{
    private const ulong HashA = 0xAAAA_BBBB_1234_5678;
    private const ulong HashB = 0xCCCC_DDDD_2345_6789;
    private const ulong HashC = 0xEEEE_FFFF_3456_789A;

    [Fact]
    public void ParsedPackedDataExposesSingleInferredBoneTable()
    {
        AnimationData data = Parse(AnimationTestData.PackedBody());

        Assert.True(data.BoneTable.Found);
        Assert.True(data.BoneTable.IsInferred);
        Assert.False(data.BoneTable.Ambiguous);
        Assert.False(data.BoneTable.ScanExhausted);
        Assert.Equal(1, data.BoneTable.CandidateCount);
        Assert.Equal(0, data.BoneTable.SelectedOffset);
        Assert.Equal(2, data.BoneTable.SelectedCount);
        Assert.Equal(AnimationTableDiscovery.None, data.FrameTable);
    }

    [Fact]
    public void PackedBoneTableSelectsTheLargestStructurallyValidCandidate()
    {
        byte[] body = PackedBody(length: 200, packedBits: 848);
        WriteTable(body, 0, [(HashA, 0u), (HashB, 16u)]);
        WriteTable(body, 40, [(HashA, 0u), (HashB, 16u), (HashC, 32u)]);

        AnimationData data = Parse(body);

        Assert.Equal(3, data.Bones.Count);
        Assert.Equal(HashC, data.Bones[2].NameHash);
        Assert.Equal(16u, data.Bones[0].BitLength);
        Assert.Equal(16u, data.Bones[1].BitLength);
        Assert.Equal(816u, data.Bones[2].BitLength);
        Assert.True(data.BoneTable.Found);
        Assert.Equal(40, data.BoneTable.SelectedOffset);
        Assert.Equal(3, data.BoneTable.SelectedCount);
        // Both tables are fully valid; the larger count wins unambiguously.
        Assert.Equal(2, data.BoneTable.CandidateCount);
        Assert.False(data.BoneTable.Ambiguous);
    }

    [Fact]
    public void PackedBoneTableReportsTieAtTheLargestCountAndKeepsTheFirstCandidate()
    {
        byte[] body = PackedBody(length: 200, packedBits: 848);
        WriteTable(body, 0, [(HashA, 0u), (HashB, 16u)]);
        WriteTable(body, 40, [(HashB, 0u), (HashC, 16u)]);

        AnimationData data = Parse(body);

        Assert.Equal(2, data.Bones.Count);
        Assert.Equal(HashA, data.Bones[0].NameHash);
        Assert.Equal(HashB, data.Bones[1].NameHash);
        Assert.True(data.BoneTable.Found);
        Assert.Equal(0, data.BoneTable.SelectedOffset);
        Assert.Equal(2, data.BoneTable.SelectedCount);
        Assert.Equal(2, data.BoneTable.CandidateCount);
        Assert.True(data.BoneTable.Ambiguous);
        Assert.True(data.BoneTable.IsInferred);
    }

    [Fact]
    public void PackedBoneTableIgnoresLargerCandidateWithInvalidRecord()
    {
        byte[] body = PackedBody(length: 280, packedBits: 848);
        WriteTable(
            body,
            0,
            [(HashA, 0u), (HashB, 16u), (HashC, 32u), (HashA, 848u)]);
        WriteTable(body, 80, [(HashB, 0u), (HashC, 16u)]);

        AnimationData data = Parse(body);

        Assert.Equal(2, data.Bones.Count);
        Assert.Equal(HashB, data.Bones[0].NameHash);
        Assert.True(data.BoneTable.Found);
        Assert.Equal(80, data.BoneTable.SelectedOffset);
        Assert.Equal(2, data.BoneTable.SelectedCount);
        Assert.Equal(1, data.BoneTable.CandidateCount);
    }

    [Fact]
    public void PackedBoneTableRejectsCandidateWithNonZeroFirstOffset()
    {
        byte[] body = PackedBody(length: 200, packedBits: 848);
        WriteTable(body, 0, [(HashA, 1u), (HashB, 16u), (HashC, 32u)]);
        WriteTable(body, 40, [(HashA, 0u), (HashB, 16u)]);

        AnimationData data = Parse(body);

        Assert.True(data.BoneTable.Found);
        Assert.Equal(40, data.BoneTable.SelectedOffset);
        Assert.Equal(2, data.BoneTable.SelectedCount);
        Assert.Equal(1, data.BoneTable.CandidateCount);
    }

    [Fact]
    public void PackedBoneTableRejectsDecreasingOffsets()
    {
        byte[] body = PackedBody(length: 200, packedBits: 848);
        WriteTable(body, 0, [(HashA, 0u), (HashB, 5u), (HashC, 3u)]);
        WriteTable(body, 40, [(HashA, 0u), (HashB, 16u)]);

        AnimationData data = Parse(body);

        Assert.True(data.BoneTable.Found);
        Assert.Equal(40, data.BoneTable.SelectedOffset);
        Assert.Equal(1, data.BoneTable.CandidateCount);
    }

    [Fact]
    public void PackedBoneTableRejectsZeroNameHash()
    {
        byte[] body = PackedBody(length: 200, packedBits: 848);
        WriteTable(body, 0, [(0ul, 0u), (HashB, 16u), (HashC, 32u)]);
        WriteTable(body, 40, [(HashA, 0u), (HashB, 16u)]);

        AnimationData data = Parse(body);

        Assert.True(data.BoneTable.Found);
        Assert.Equal(40, data.BoneTable.SelectedOffset);
        Assert.Equal(1, data.BoneTable.CandidateCount);
    }

    [Fact]
    public void PackedBoneTableRejectsOffsetAtPackedBitLimit()
    {
        byte[] body = PackedBody(length: 200, packedBits: 848);
        WriteTable(body, 0, [(HashA, 0u), (HashB, 848u)]);
        WriteTable(body, 40, [(HashA, 0u), (HashB, 16u)]);

        AnimationData data = Parse(body);

        Assert.True(data.BoneTable.Found);
        Assert.Equal(40, data.BoneTable.SelectedOffset);
        Assert.Equal(1, data.BoneTable.CandidateCount);
    }

    [Fact]
    public void PackedBoneTableRejectsCandidateWhoseExtentExceedsTheStreamLimit()
    {
        byte[] body = PackedBody(length: 44, packedBits: 112);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0), 3);

        AnimationData data = Parse(body);

        Assert.Empty(data.Bones);
        Assert.Equal(AnimationTableDiscovery.None, data.BoneTable);
        Assert.False(data.BoneTable.Found);
        Assert.False(data.BoneTable.ScanExhausted);
        Assert.Null(data.BoneTable.SelectedOffset);
        Assert.Null(data.BoneTable.SelectedCount);
    }

    [Fact]
    public void PackedBoneTableReportsScanBudgetExhaustionAndPublishesNoBones()
    {
        const int invalidTableBytes = 4 + 4096 * 12;
        const int invalidTables = 65;
        const int leadBytes = 4 + 2 * 12;
        int tableArea = leadBytes + (invalidTables * invalidTableBytes);
        uint packedBits = (uint)(tableArea * 8);
        byte[] body = PackedBody(length: tableArea + AnimationData.FooterSize, packedBits);

        // A fully valid 2-record table is found first; the remaining 65
        // 4096-record tables are structurally valid until their last record and
        // must exhaust the 262,144-record inspection budget. Fail-closed means
        // the valid lead candidate is not published.
        WriteTable(body, 0, [(HashA, 0u), (HashB, 16u)]);
        for (int table = 0; table < invalidTables; table++)
        {
            int tableAt = leadBytes + (table * invalidTableBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(tableAt), 4096);
            for (int record = 0; record < 4096; record++)
            {
                int recordAt = tableAt + 4 + (record * 12);
                BinaryPrimitives.WriteUInt64LittleEndian(
                    body.AsSpan(recordAt),
                    0xAAAA_BBBB_1000_0000UL + (ulong)((table * 4096) + record));
                BinaryPrimitives.WriteUInt32LittleEndian(
                    body.AsSpan(recordAt + 8), record == 4095 ? packedBits : 0u);
            }
        }

        AnimationData data = Parse(body);

        Assert.Empty(data.Bones);
        Assert.False(data.BoneTable.Found);
        Assert.True(data.BoneTable.ScanExhausted);
        Assert.False(data.BoneTable.Ambiguous);
        Assert.Null(data.BoneTable.SelectedOffset);
        Assert.Null(data.BoneTable.SelectedCount);
        Assert.Equal(1, data.BoneTable.CandidateCount);
    }

    [Fact]
    public void PackedBoneTableAcceptsSixtyFourFullTablesAtTheScanBudget()
    {
        const int tableBytes = 4 + 4096 * 12;
        const int tables = 64;
        int tableArea = tables * tableBytes;
        uint packedBits = (uint)(tableArea * 8);
        byte[] body = PackedBody(length: tableArea + AnimationData.FooterSize, packedBits);
        for (int table = 0; table < tables; table++)
        {
            int tableAt = table * tableBytes;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(tableAt), 4096);
            for (int record = 0; record < 4096; record++)
            {
                int recordAt = tableAt + 4 + (record * 12);
                BinaryPrimitives.WriteUInt64LittleEndian(
                    body.AsSpan(recordAt),
                    0xAAAA_BBBB_1000_0000UL + (ulong)((table * 4096) + record));
            }
        }

        AnimationData data = Parse(body);

        Assert.True(data.BoneTable.Found);
        Assert.False(data.BoneTable.ScanExhausted);
        Assert.Equal(0, data.BoneTable.SelectedOffset);
        Assert.Equal(4096, data.BoneTable.SelectedCount);
        Assert.Equal(4096, data.Bones.Count);
        Assert.Equal(tables, data.BoneTable.CandidateCount);
        Assert.True(data.BoneTable.Ambiguous);
    }

    [Fact]
    public void PackedBoneTableStopsAtExactlyTheScanBudget()
    {
        const int tableBytes = 4 + 4096 * 12;
        const int tables = 64;
        const int extraBytes = 4 + 12;
        int tableArea = (tables * tableBytes) + extraBytes;
        uint packedBits = (uint)(tableArea * 8);
        byte[] body = PackedBody(length: tableArea + AnimationData.FooterSize, packedBits);
        for (int table = 0; table < tables; table++)
        {
            int tableAt = table * tableBytes;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(tableAt), 4096);
            for (int record = 0; record < 4096; record++)
            {
                int recordAt = tableAt + 4 + (record * 12);
                BinaryPrimitives.WriteUInt64LittleEndian(
                    body.AsSpan(recordAt),
                    0xAAAA_BBBB_1000_0000UL + (ulong)((table * 4096) + record));
            }
        }

        // The 64 full tables consume exactly 262,144 record inspections. The
        // extra valid 1-record table must exhaust the budget on its first
        // record and fail closed instead of accepting it.
        WriteTable(body, tables * tableBytes, [(HashA, 0u)]);
        AnimationData data = Parse(body);

        Assert.Empty(data.Bones);
        Assert.False(data.BoneTable.Found);
        Assert.True(data.BoneTable.ScanExhausted);
        Assert.Equal(tables, data.BoneTable.CandidateCount);
        Assert.False(data.BoneTable.Ambiguous);
        Assert.Null(data.BoneTable.SelectedOffset);
        Assert.Null(data.BoneTable.SelectedCount);
    }

    [Fact]
    public void PackedBoneTableAcceptsA4096RecordTableWithinTheScanBudget()
    {
        byte[] body = PackedBody(length: 49_178, packedBits: 64);
        (ulong Hash, uint Offset)[] records = new (ulong Hash, uint Offset)[4096];
        for (int record = 0; record < records.Length; record++)
        {
            records[record] = (0xAAAA_BBBB_0000_1000UL + (ulong)record, 0u);
        }

        WriteTable(body, 0, records);
        AnimationData data = Parse(body);

        Assert.True(data.BoneTable.Found);
        Assert.Equal(0, data.BoneTable.SelectedOffset);
        Assert.Equal(4096, data.BoneTable.SelectedCount);
        Assert.Equal(1, data.BoneTable.CandidateCount);
        Assert.False(data.BoneTable.ScanExhausted);
        Assert.Equal(4096, data.Bones.Count);
    }

    [Fact]
    public void PackedBoneTableKeepsRepeatedOffsetsAccepted()
    {
        byte[] body = PackedBody(length: 60, packedBits: 128);
        WriteTable(body, 0, [(HashA, 0u), (HashB, 0u)]);

        AnimationData data = Parse(body);

        Assert.True(data.BoneTable.Found);
        Assert.Equal(0, data.BoneTable.SelectedOffset);
        Assert.Equal(2, data.BoneTable.SelectedCount);
        Assert.Equal(2, data.Bones.Count);
        Assert.Equal(0u, data.Bones[0].BitLength);
        Assert.Equal(128u, data.Bones[1].BitLength);
    }

    [Fact]
    public void PackedBoneTableKeepsDuplicateHashesAccepted()
    {
        byte[] body = PackedBody(length: 60, packedBits: 128);
        WriteTable(body, 0, [(HashA, 0u), (HashA, 16u)]);

        AnimationData data = Parse(body);

        Assert.True(data.BoneTable.Found);
        Assert.Equal(2, data.Bones.Count);
        Assert.All(data.Bones, bone => Assert.Equal(HashA, bone.NameHash));
        Assert.Equal(2, data.BoneTable.SelectedCount);
    }

    [Fact]
    public void ParsedFrameDataExposesSingleInferredFrameTable()
    {
        AnimationData data = AnimationData.Parse(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            AnimationTestData.FrameBody(),
            AnimationTestData.LinkBlock(0.5f),
            "test");

        Assert.True(data.FrameTable.Found);
        Assert.True(data.FrameTable.IsInferred);
        Assert.False(data.FrameTable.Ambiguous);
        Assert.False(data.FrameTable.ScanExhausted);
        Assert.Equal(1, data.FrameTable.CandidateCount);
        Assert.Equal(0, data.FrameTable.SelectedOffset);
        Assert.Equal(4, data.FrameTable.SelectedCount);
        Assert.Equal(AnimationTableDiscovery.None, data.BoneTable);
    }

    [Fact]
    public void FrameTableReportsTieAtTheFirstMatchingCandidate()
    {
        byte[] body = FrameBody(length: 58);
        WriteFrameTable(body, 0, 0, 15, 30, 30);
        WriteFrameTable(body, 32, 0, 15, 30, 30);

        AnimationData data = Parse(body);

        Assert.Equal(4, data.FrameEntries);
        Assert.Equal(2, data.FrameTerminators);
        Assert.True(data.FrameTable.Found);
        Assert.Equal(0, data.FrameTable.SelectedOffset);
        Assert.Equal(4, data.FrameTable.SelectedCount);
        Assert.Equal(2, data.FrameTable.CandidateCount);
        Assert.True(data.FrameTable.Ambiguous);
    }

    [Fact]
    public void FrameTableReportsSixteenTryExhaustion()
    {
        byte[] body = FrameBody(length: 168);
        for (int decoy = 0; decoy < 16; decoy++)
        {
            WriteFrameTable(body, decoy * 8, 0);
        }

        WriteFrameTable(body, 128, 0, 15, 30, 30);
        AnimationData data = Parse(body);

        Assert.Equal(0, data.FrameEntries);
        Assert.Equal(0, data.FrameTerminators);
        Assert.False(data.FrameTable.Found);
        Assert.True(data.FrameTable.ScanExhausted);
        Assert.Equal(0, data.FrameTable.CandidateCount);
        Assert.Null(data.FrameTable.SelectedOffset);
        Assert.Null(data.FrameTable.SelectedCount);
    }

    [Fact]
    public void FrameTableReportsFoundButExhaustedAtTheTryLimit()
    {
        byte[] body = FrameBody(length: 168);
        for (int decoy = 0; decoy < 15; decoy++)
        {
            WriteFrameTable(body, decoy * 8, 0);
        }

        WriteFrameTable(body, 120, 0, 15, 30, 30);
        AnimationData data = Parse(body);

        Assert.Equal(4, data.FrameEntries);
        Assert.Equal(2, data.FrameTerminators);
        Assert.True(data.FrameTable.Found);
        Assert.True(data.FrameTable.ScanExhausted);
        Assert.Equal(1, data.FrameTable.CandidateCount);
        Assert.Equal(120, data.FrameTable.SelectedOffset);
    }

    [Fact]
    public void FrameTableFindsAValidCandidateBeforeTheTryLimit()
    {
        byte[] body = FrameBody(length: 138);
        for (int decoy = 0; decoy < 14; decoy++)
        {
            WriteFrameTable(body, decoy * 8, 0);
        }

        WriteFrameTable(body, 112, 0, 15, 30, 30);
        AnimationData data = Parse(body);

        Assert.Equal(4, data.FrameEntries);
        Assert.Equal(2, data.FrameTerminators);
        Assert.True(data.FrameTable.Found);
        Assert.Equal(112, data.FrameTable.SelectedOffset);
        Assert.Equal(1, data.FrameTable.CandidateCount);
        Assert.False(data.FrameTable.ScanExhausted);
    }

    [Fact]
    public void FrameTableAcceptsCountAtTheTwoHundredThousandBoundary()
    {
        const int count = 200_000;
        byte[] body = FrameBody(length: 4 + (count * 2) + AnimationData.FooterSize);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0), (uint)count);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), 30);

        AnimationData data = Parse(body);

        Assert.True(data.FrameTable.Found);
        Assert.Equal(200_000, data.FrameTable.SelectedCount);
        Assert.Equal(200_000, data.FrameEntries);
        Assert.Equal(1, data.FrameTerminators);
    }

    [Fact]
    public void FrameTableIgnoresCountAboveTheTwoHundredThousandBoundary()
    {
        const int count = 200_001;
        byte[] body = FrameBody(length: 4 + (count * 2) + AnimationData.FooterSize);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0), (uint)count);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), 30);

        AnimationData data = Parse(body);

        Assert.False(data.FrameTable.Found);
        Assert.Equal(0, data.FrameTable.CandidateCount);
        Assert.Equal(0, data.FrameEntries);
        Assert.Equal(0, data.FrameTerminators);
    }

    [Fact]
    public void FrameTableReportsNoCandidateWhenTheSixtyHertzRuleDoesNotMatch()
    {
        AnimationData data = AnimationData.Parse(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            AnimationTestData.FrameBody(),
            AnimationTestData.LinkBlock(27.9f / 60f),
            "test");

        Assert.Equal(AnimationTableDiscovery.None, data.FrameTable);
        Assert.False(data.FrameTable.Found);
        Assert.Equal(0, data.FrameTable.CandidateCount);
        Assert.False(data.FrameTable.ScanExhausted);
        Assert.Equal(0, data.FrameEntries);
        Assert.Equal(0, data.FrameTerminators);
    }

    [Fact]
    public void DirectlyConstructedAnimationDataExposesNoDiscovery()
    {
        AnimationData data = new(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            AnimationEncoding.Packed,
            1f,
            30,
            142,
            0,
            16,
            [],
            0,
            0,
            0);

        Assert.Equal(AnimationTableDiscovery.None, data.BoneTable);
        Assert.Equal(AnimationTableDiscovery.None, data.FrameTable);
        Assert.False(data.BoneTable.IsInferred);
        Assert.False(data.FrameTable.IsInferred);
    }

    [Fact]
    public void DiscoveryMetadataSurvivesWithExpressions()
    {
        AnimationData parsed = Parse(AnimationTestData.PackedBody());
        AnimationData changed = parsed with { Duration = 0.5f };

        Assert.Equal(parsed.BoneTable, changed.BoneTable);
        Assert.Equal(parsed.FrameTable, changed.FrameTable);
    }

    private static AnimationData Parse(byte[] body) =>
        AnimationData.Parse(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            body,
            null,
            "test");

    private static byte[] PackedBody(int length, uint packedBits) =>
        Footer(new byte[length], packedBits, 1f);

    private static byte[] FrameBody(int length) =>
        Footer(new byte[length], 0u, 0.5f);

    private static byte[] Footer(byte[] body, uint packedBits, float duration)
    {
        int at = body.Length - AnimationData.FooterSize;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at), packedBits);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 4), duration);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at + 8), 30);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at + 12), 0);
        return body;
    }

    private static void WriteTable(
        byte[] body,
        int at,
        (ulong Hash, uint Offset)[] records)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at), (uint)records.Length);
        for (int index = 0; index < records.Length; index++)
        {
            int record = at + 4 + (index * 12);
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(record), records[index].Hash);
            BinaryPrimitives.WriteUInt32LittleEndian(
                body.AsSpan(record + 8), records[index].Offset);
        }
    }

    private static void WriteFrameTable(byte[] body, int at, params ushort[] values)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at), (uint)values.Length);
        for (int index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(
                body.AsSpan(at + 4 + (index * 2)), values[index]);
        }
    }
}
