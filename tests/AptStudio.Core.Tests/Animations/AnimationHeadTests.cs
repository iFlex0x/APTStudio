// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Animations;

namespace AptStudio.Core.Tests.Animations;

public sealed class AnimationHeadTests
{
    [Fact]
    public void ReadsExtraAndPayload()
    {
        AnimationHead head = AnimationHead.Parse(
            AnimationTestData.Header(0x1234, linkSize: 26, extra: 11), "test");
        Assert.Equal(0x1234UL, head.NameHash);
        Assert.Equal((ushort)11, head.ExtraSize);
        Assert.Equal(0x33 + 26 + 11, head.PayloadOffset);
        Assert.Equal(AnimationStorage.Lz4, head.Storage);
    }

    [Theory]
    [InlineData((ushort)0)]
    [InlineData((ushort)15)]
    public void AcceptsMeasuredExtraSizes(ushort extra)
    {
        AnimationHead head = AnimationHead.Parse(AnimationTestData.Header(1, extra: extra), "test");
        Assert.Equal(extra, head.ExtraSize);
    }

    [Fact]
    public void RejectsOtherClasses()
    {
        Assert.Throws<InvalidDataException>(
            () => AnimationHead.Parse(
                AnimationTestData.Header(1, classHash: 0x7703A856BA5776DD), "test"));
    }

    [Fact]
    public void RejectsHeaderShorterThanTheMeasuredSize()
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationHead.Parse(new byte[AnimationHead.HeaderSize - 1], "test"));

        Assert.Contains($"animation header is {AnimationHead.HeaderSize - 1} bytes", error.Message);
        Assert.Contains($"need {AnimationHead.HeaderSize}", error.Message);
    }

    [Fact]
    public void AcceptsHeaderExactlyAtTheMeasuredSize()
    {
        byte[] header = AnimationTestData.Header(0x1234);

        AnimationHead head = AnimationHead.Parse(header, "test");

        Assert.Equal(AnimationHead.HeaderSize, header.Length);
        Assert.Equal(0x1234UL, head.NameHash);
    }

    [Theory]
    [InlineData((byte)1)]
    [InlineData((byte)3)]
    [InlineData((byte)255)]
    public void RejectsUnmeasuredStorageModes(byte storage)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationHead.Parse(
                AnimationTestData.Header(1, storage: storage), "test"));

        Assert.Contains($"animation storage {storage} is not measured", error.Message);
    }

    [Theory]
    [InlineData((byte)0, 0u)]
    [InlineData((byte)0, 4096u)]
    public void RawStorageUsesBodySizeAndIgnoresStoredSize(byte storage, uint storedSize)
    {
        AnimationHead head = AnimationHead.Parse(
            AnimationTestData.Header(
                1,
                linkSize: 26,
                extra: 11,
                bodySize: 128,
                storedSize: storedSize,
                storage: storage),
            "test");

        Assert.Equal(51 + 26 + 11, head.PayloadOffset);
        Assert.Equal(51 + 26 + 11 + 128, head.TotalSize);
    }

    [Fact]
    public void Lz4StorageUsesStoredSize()
    {
        AnimationHead head = AnimationHead.Parse(
            AnimationTestData.Header(
                1,
                linkSize: 26,
                extra: 11,
                bodySize: 128,
                storedSize: 64,
                storage: 2),
            "test");

        Assert.Equal(51 + 26 + 11 + 64, head.TotalSize);
    }

    [Theory]
    [InlineData(8u, false)]
    [InlineData(9u, true)]
    public void Lz4StoredSizeBoundaryIsMeasured(uint storedSize, bool accepted)
    {
        Action parse = () => AnimationHead.Parse(
            AnimationTestData.Header(1, storage: 2, storedSize: storedSize), "test");

        if (accepted)
        {
            parse();
        }
        else
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(parse);
            Assert.Contains($"stored size {storedSize}", error.Message);
        }
    }

    [Fact]
    public void ExtentArithmeticWidensBeforeAddingUintFields()
    {
        AnimationHead head = AnimationHead.Parse(
            AnimationTestData.Header(
                1,
                linkSize: uint.MaxValue,
                extra: 15,
                bodySize: uint.MaxValue,
                storedSize: 0,
                storage: 0),
            "test");

        Assert.Equal(51L + uint.MaxValue + 15L, head.PayloadOffset);
        Assert.Equal(51L + uint.MaxValue + 15L + uint.MaxValue, head.TotalSize);
    }

    [Fact]
    public void RejectsUnmeasuredExtraSize()
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationHead.Parse(AnimationTestData.Header(1, extra: 16), "test"));
        Assert.Contains("extra size 16", error.Message);
    }
}
