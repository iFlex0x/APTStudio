// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Collections;
using AptStudio.Core.Animations;

namespace AptStudio.Core.Tests.Animations;

public sealed class AnimationClipBudgetTests
{
    [Fact]
    public void DecodedRotationBudgetRejectsHighKeyMultiTrackExpansion()
    {
        PackedFixture fixture = BuildPackedFixture(keys: 100_000, bits: 2, tracks: 11);
        Assert.Equal(96_876, fixture.FrameCount);
        Assert.Equal(1_005_748, fixture.Body.Length);

        AnimationClipReadResult result = AnimationClipReader.TryRead(fixture.Data, fixture.Body);

        Assert.Equal(AnimationClipReadKind.DecodedBudgetExceeded, result.Kind);
        Assert.False(result.IsDecoded);
        Assert.Null(result.Clip);
        Assert.Contains("1065636", result.Message);
        Assert.Contains("17050176", result.Message);
        Assert.Contains("1048576", result.Message);
        Assert.Contains("16777216", result.Message);
    }

    [Fact]
    public void DecodedRotationBudgetRejectionDoesNotAllocateRotationPayload()
    {
        PackedFixture fixture = BuildPackedFixture(keys: 100_000, bits: 2, tracks: 11);
        long before = GC.GetAllocatedBytesForCurrentThread();

        AnimationClipReadResult result = AnimationClipReader.TryRead(fixture.Data, fixture.Body);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(AnimationClipReadKind.DecodedBudgetExceeded, result.Kind);
        Assert.True(allocated < 2 * 1024 * 1024, $"allocated {allocated} bytes");
    }

    [Fact]
    public void DecodedRotationBudgetAcceptsExactlyTheAggregateLimit()
    {
        PackedFixture fixture = BuildPackedFixture(keys: 264, bits: 2, tracks: 4096);
        Assert.Equal(256, fixture.FrameCount);
        Assert.Equal(1_101_842, fixture.Body.Length);
        Assert.Equal(4096, fixture.Data.Bones.Count);

        AnimationClip clip = AnimationClipReader.Read(fixture.Data, fixture.Body);

        Assert.Equal(4096, clip.Bones.Count);
        long rotations = clip.Bones.Sum(bone => (long)bone.Rotations.Count);
        Assert.Equal(1_048_576L, rotations);
        Assert.Equal(16_777_216L, rotations * 16);
    }

    [Fact]
    public void DecodedRotationBudgetRejectsTheFirstTrackOverTheAggregateLimit()
    {
        // Tracks 1..4080 project 1,048,560 rotations and stay inside the limit.
        // Track 4081 crosses it at 1,048,817 rotations / 16,781,072 bytes. The
        // full 4096-track fixture would be 1,052,672 / 16,842,752, but early
        // rejection reports the detection point, not the full projection.
        PackedFixture fixture = BuildPackedFixture(keys: 265, bits: 2, tracks: 4096);
        Assert.Equal(257, fixture.FrameCount);
        Assert.Equal(1_104_914, fixture.Body.Length);

        AnimationClipReadResult result = AnimationClipReader.TryRead(fixture.Data, fixture.Body);

        Assert.Equal(AnimationClipReadKind.DecodedBudgetExceeded, result.Kind);
        Assert.False(result.IsDecoded);
        Assert.Null(result.Clip);
        Assert.Contains("projected", result.Message);
        Assert.Contains("1048817", result.Message);
        Assert.Contains("16781072", result.Message);
        Assert.Contains("1048576", result.Message);
        Assert.Contains("16777216", result.Message);
    }

    [Fact]
    public void DecodedRotationBudgetCountsStaticBaseBlocksAsOneRotation()
    {
        // The preflight counts one rotation per 142-bit base block, so it
        // under-counts the per-track list/record overhead against the 16 MiB
        // payload. Direct-construction data with more than 1,048,576 base
        // blocks is still rejected by the rotation cap; the exact boundary and
        // the overhead above the payload are a known test limitation and are
        // not exercised here.
        PackedFixture fixture = BuildPackedFixture(
            keys: 100_000, bits: 0, tracks: 4096, staticBlocks: true);
        Assert.Equal(96_876, fixture.FrameCount);
        Assert.Equal(121_874, fixture.Body.Length);

        AnimationClip clip = AnimationClipReader.Read(fixture.Data, fixture.Body);

        Assert.Equal(4096, clip.Bones.Count);
        Assert.All(clip.Bones, bone => Assert.Single(bone.Rotations));
        Assert.All(clip.Bones, bone => Assert.Equal(0, bone.ValueBits));
    }

    [Fact]
    public void DecodedRotationBudgetAcceptsTenMaximalHighKeyTracks()
    {
        PackedFixture fixture = BuildPackedFixture(keys: 100_000, bits: 2, tracks: 10);
        Assert.Equal(914_318, fixture.Body.Length);

        AnimationClip clip = AnimationClipReader.Read(fixture.Data, fixture.Body);

        Assert.Equal(10, clip.Bones.Count);
        long rotations = clip.Bones.Sum(bone => (long)bone.Rotations.Count);
        Assert.Equal(968_760L, rotations);
        Assert.Equal(15_500_160L, rotations * 16);
    }

    [Fact]
    public void DecodedRotationBudgetPrecedesSphereValidation()
    {
        PackedFixture fixture = BuildPackedFixture(
            keys: 100_000, bits: 2, tracks: 11, invalidFirstBase: true);
        long before = GC.GetAllocatedBytesForCurrentThread();

        AnimationClipReadResult result = AnimationClipReader.TryRead(fixture.Data, fixture.Body);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(AnimationClipReadKind.DecodedBudgetExceeded, result.Kind);
        Assert.DoesNotContain("unit sphere", result.Message);
        Assert.Contains("1065636", result.Message);
        Assert.True(allocated < 2 * 1024 * 1024, $"allocated {allocated} bytes");
    }

    [Fact]
    public void CancellationBeforeExpansionStopsTryRead()
    {
        PackedFixture fixture = BuildPackedFixture(keys: 264, bits: 2, tracks: 1);
        using CancellationTokenSource source = new();
        source.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => AnimationClipReader.TryRead(fixture.Data, fixture.Body, source.Token));
    }

    [Fact]
    public void CancellationBeforeExpansionStopsRead()
    {
        PackedFixture fixture = BuildPackedFixture(keys: 264, bits: 2, tracks: 1);
        using CancellationTokenSource source = new();
        source.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => AnimationClipReader.Read(fixture.Data, fixture.Body, source.Token));
    }

    [Fact]
    public void CancellationBetweenTracksStopsBeforeTheNextTrackIsAllocated()
    {
        PackedFixture fixture = BuildPackedFixture(keys: 100_000, bits: 2, tracks: 2);
        using CancellationTokenSource source = new();
        AnimationData data = fixture.Data with
        {
            Bones = new CancelingBoneList([.. fixture.Data.Bones], source),
        };
        long before = GC.GetAllocatedBytesForCurrentThread();

        Assert.Throws<OperationCanceledException>(
            () => AnimationClipReader.TryRead(data, fixture.Body, source.Token));

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        // One 96,876-rotation track is 1,550,016 bytes. The first track must be
        // allocated before the decode per-bone checkpoint observes the cancel;
        // a second track would push the delta past 3 MB.
        Assert.True(allocated > 1_500_000, $"allocated {allocated} bytes");
        Assert.True(allocated < 2_000_000, $"allocated {allocated} bytes");
    }

    private static PackedFixture BuildPackedFixture(
        uint keys,
        int bits,
        int tracks,
        bool staticBlocks = false,
        bool invalidFirstBase = false)
    {
        int groups = (int)((keys + 31) / 32);
        int frameCount = (int)(keys - groups + 1);
        long slots = 3L * (keys - groups);
        long blockBits = staticBlocks
            ? AnimationData.BaseBlockBits
            : 48L * groups + 94 + bits * slots;
        int tableBytes = 4 + tracks * 12;
        long streamBits = blockBits * tracks;
        long streamBytes = (streamBits + 7) / 8;
        byte[] body = new byte[tableBytes + (int)streamBytes + AnimationData.FooterSize];

        BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)tracks);
        for (int index = 0; index < tracks; index++)
        {
            int record = 4 + index * 12;
            BinaryPrimitives.WriteUInt64LittleEndian(
                body.AsSpan(record), 0x1000UL + (ulong)index);
            BinaryPrimitives.WriteUInt32LittleEndian(
                body.AsSpan(record + 8), (uint)(index * blockBits));
        }

        long streamBit = tableBytes * 8L;
        for (int index = 0; index < tracks; index++)
        {
            long at = streamBit + (index * blockBits);
            bool invalid = invalidFirstBase && index == 0;
            WriteBits(body, at, 16, invalid ? 65535u : 32768u);
            WriteBits(body, at + 16, 16, invalid ? 0u : 32768u);
            WriteBits(body, at + 32, 16, invalid ? 65535u : 32768u);
        }

        int footer = body.Length - AnimationData.FooterSize;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(footer), (uint)streamBits);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(footer + 4), 1f);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(footer + 8), keys);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(footer + 12), 0);

        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        AnimationData data = AnimationData.Parse(head, body, linkBlock: null, "test");
        return new PackedFixture(body, data, frameCount);
    }

    private static void WriteBits(byte[] body, long bit, int width, uint value)
    {
        for (int index = 0; index < width; index++)
        {
            if (((value >> index) & 1) == 0)
            {
                continue;
            }

            int at = (int)((bit + index) >> 3);
            int offset = (int)((bit + index) & 7);
            body[at] |= (byte)(1 << offset);
        }
    }

    private sealed record PackedFixture(
        byte[] Body,
        AnimationData Data,
        int FrameCount);

    /// <summary>
    /// Cancels the token on the fourth indexer access. The reader enumerates the
    /// list once in the preflight (indexes 0 and 1) and again in the decode; the
    /// fourth access is decode index 1, after the first 100k-key track has been
    /// allocated and before the second. This isolates the decode per-bone
    /// checkpoint from the entry and preflight checks.
    /// </summary>
    private sealed class CancelingBoneList : IReadOnlyList<AnimationBone>
    {
        private readonly AnimationBone[] _bones;
        private readonly CancellationTokenSource _source;
        private int _accesses;

        public CancelingBoneList(AnimationBone[] bones, CancellationTokenSource source)
        {
            _bones = bones;
            _source = source;
        }

        public int Count => _bones.Length;

        public AnimationBone this[int index]
        {
            get
            {
                _accesses++;
                if (_accesses == 4)
                {
                    _source.Cancel();
                }

                return _bones[index];
            }
        }

        public IEnumerator<AnimationBone> GetEnumerator()
        {
            for (int index = 0; index < Count; index++)
            {
                yield return this[index];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
