// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Animations;

namespace AptStudio.Core.Tests.Animations;

public sealed class AnimationDataTests
{
    [Fact]
    public void ParsesPackedFooterAndBones()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        AnimationData data = AnimationData.Parse(
            head, AnimationTestData.PackedBody(), AnimationTestData.LinkBlock(1f), "test");

        Assert.Equal(AnimationEncoding.Packed, data.Encoding);
        Assert.Equal(1f, data.Duration);
        Assert.Equal(30u, data.KeyCount);
        Assert.Equal(128u, data.PackedBits);
        Assert.Equal(30, data.PackedStreamOffset);
        Assert.Equal(2, data.Bones.Count);
        Assert.Equal(0xAAAA111122223333UL, data.Bones[0].NameHash);
        Assert.Equal(0u, data.Bones[0].BitOffset);
        Assert.Equal(64u, data.Bones[0].BitLength);
        Assert.Equal(0xBBBB444455556666UL, data.Bones[1].NameHash);
        Assert.Equal(64u, data.Bones[1].BitOffset);
        Assert.Equal(64u, data.Bones[1].BitLength);
    }

    [Fact]
    public void CountsBaseAndAnimatedBlocks()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        AnimationData data = AnimationData.Parse(
            head, AnimationTestData.PackedBaseBody(), AnimationTestData.LinkBlock(1f), "test");

        Assert.Equal(2, data.Bones.Count);
        Assert.Equal(1, data.BaseBones);
        Assert.Equal(1, data.AnimatedBones);
        Assert.Equal(142u, data.Bones[0].BitLength);
        Assert.Equal(300u, data.Bones[1].BitLength);
    }

    [Fact]
    public void ReportsFrameTableCountsWithoutDerivedKeys()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        AnimationData data = AnimationData.Parse(
            head, AnimationTestData.FrameBody(), AnimationTestData.LinkBlock(0.5f), "test");

        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(0.5f, data.Duration);
        Assert.Equal(4, data.FrameEntries);
        Assert.Equal(2, data.FrameTerminators);
        Assert.Null(data.KeyCount);
        Assert.Empty(data.Bones);
    }

    [Fact]
    public void NonFinitePackedDurationFallsBackToLinkDuration()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(AnimationTestData.PackedBody(), float.NaN);

        AnimationData data = AnimationData.Parse(
            head, body, AnimationTestData.LinkBlock(2.5f), "test");

        Assert.Equal(AnimationEncoding.Packed, data.Encoding);
        Assert.Equal(2.5f, data.Duration);
        Assert.Equal(30u, data.KeyCount);
    }

    [Fact]
    public void NonFiniteFrameDurationFallsBackToLinkDuration()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(AnimationTestData.FrameBody(), float.PositiveInfinity);

        AnimationData data = AnimationData.Parse(
            head, body, AnimationTestData.LinkBlock(0.5f), "test");

        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(0.5f, data.Duration);
        Assert.Equal(4, data.FrameEntries);
        Assert.Equal(2, data.FrameTerminators);
    }

    [Fact]
    public void NonFiniteFrameDurationIsReplacedBeforeFrameTableScan()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(AnimationTestData.FrameBody(), float.NaN);
        int footer = body.Length - AnimationData.FooterSize;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(footer + 8), 30);

        AnimationData data = AnimationData.Parse(
            head, body, AnimationTestData.LinkBlock(0.5f), "test");

        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(0.5f, data.Duration);
        Assert.Equal(4, data.FrameEntries);
        Assert.Equal(2, data.FrameTerminators);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void RejectsNonFiniteDurationWithoutLinkDuration(float duration)
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(AnimationTestData.PackedBody(), duration);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationData.Parse(head, body, null, "test"));

        Assert.Contains("footer duration", error.Message);
        Assert.Contains("link", error.Message);
    }

    [Fact]
    public void FiniteFooterDurationTakesPrecedenceOverLinkDuration()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");

        AnimationData data = AnimationData.Parse(
            head, AnimationTestData.PackedBody(), AnimationTestData.LinkBlock(4f), "test");

        Assert.Equal(1f, data.Duration);
    }

    [Fact]
    public void NegativeFooterDurationUsesLinkDuration()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterKeyCount(AnimationTestData.FrameBody(), 30);

        AnimationData data = AnimationData.Parse(
            head, body, AnimationTestData.LinkBlock(0.5f), "test");

        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(0.5f, data.Duration);
        Assert.Equal(4, data.FrameEntries);
        Assert.Equal(2, data.FrameTerminators);
    }

    [Fact]
    public void NegativeFooterDurationWithoutLinkUsesZero()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterKeyCount(AnimationTestData.FrameBody(), 30);

        AnimationData data = AnimationData.Parse(head, body, null, "test");

        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(0f, data.Duration);
        Assert.Equal(0, data.FrameEntries);
        Assert.Equal(0, data.FrameTerminators);
    }

    [Fact]
    public void MaxKeyCountUsesLinkDuration()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(AnimationTestData.FrameBody(), 0.5f);

        AnimationData data = AnimationData.Parse(
            head, body, AnimationTestData.LinkBlock(0.5f), "test");

        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(0.5f, data.Duration);
        Assert.Equal(4, data.FrameEntries);
        Assert.Equal(2, data.FrameTerminators);
    }

    [Fact]
    public void MaxKeyCountWithoutLinkUsesZero()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(AnimationTestData.FrameBody(), 0.5f);

        AnimationData data = AnimationData.Parse(head, body, null, "test");

        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(0f, data.Duration);
        Assert.Equal(0, data.FrameEntries);
        Assert.Equal(0, data.FrameTerminators);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(-1f)]
    public void NonFiniteDurationWithInvalidLinkIsRejected(float linkDuration)
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(AnimationTestData.PackedBody(), float.NaN);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationData.Parse(
                head, body, AnimationTestData.LinkBlock(linkDuration), "test"));

        Assert.Contains("link", error.Message);
    }

    [Fact]
    public void ZeroFooterDurationIsKeptForPacked()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(AnimationTestData.PackedBody(), 0f);

        AnimationData data = AnimationData.Parse(
            head, body, AnimationTestData.LinkBlock(4f), "test");

        Assert.Equal(AnimationEncoding.Packed, data.Encoding);
        Assert.Equal(0f, data.Duration);
    }

    [Fact]
    public void ExcessiveFinitePackedDurationIsKept()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(AnimationTestData.PackedBody(), 1e37f);

        AnimationData data = AnimationData.Parse(
            head, body, AnimationTestData.LinkBlock(4f), "test");

        Assert.Equal(AnimationEncoding.Packed, data.Encoding);
        Assert.Equal(1e37f, data.Duration);
        Assert.True(float.IsFinite(data.Duration));
    }

    [Fact]
    public void ExcessiveFiniteFrameDurationDoesNotMatchFrameTable()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterKeyCount(
            WithFooterDuration(AnimationTestData.FrameBody(), 1e37f),
            30);

        AnimationData data = AnimationData.Parse(
            head, body, AnimationTestData.LinkBlock(0.5f), "test");

        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(1e37f, data.Duration);
        Assert.True(float.IsFinite(data.Duration));
        Assert.Equal(0, data.FrameEntries);
        Assert.Equal(0, data.FrameTerminators);
    }

    [Theory]
    [InlineData(28.01f / 60f, 4)]
    [InlineData(27.9f / 60f, 0)]
    public void FrameTableDurationToleranceIsTwoFrames(float duration, int entries)
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        byte[] body = WithFooterDuration(
            WithFooterKeyCount(AnimationTestData.FrameBody(), 30), duration);

        AnimationData data = AnimationData.Parse(
            head, body, AnimationTestData.LinkBlock(0.5f), "test");

        Assert.Equal(AnimationEncoding.Frames, data.Encoding);
        Assert.Equal(duration, data.Duration);
        Assert.Equal(entries, data.FrameEntries);
        Assert.Equal(entries == 0 ? 0 : 2, data.FrameTerminators);
    }

    [Fact]
    public void RejectsShortBodies()
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(0x1234), "test");
        Assert.Throws<InvalidDataException>(
            () => AnimationData.Parse(head, new byte[10], null, "test"));
    }

    private static byte[] WithFooterDuration(byte[] body, float duration)
    {
        BinaryPrimitives.WriteSingleLittleEndian(
            body.AsSpan(body.Length - AnimationData.FooterSize + 4), duration);
        return body;
    }

    private static byte[] WithFooterKeyCount(byte[] body, uint keyCount)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            body.AsSpan(body.Length - AnimationData.FooterSize + 8), keyCount);
        return body;
    }
}
