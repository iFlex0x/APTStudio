// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.IO;

namespace AptStudio.Core.Tests.IO;

public sealed class Lz4BlockTests
{
    [Fact]
    public void AcceptsExactExpansionBound()
    {
        Lz4Block.Validate(23_524, 100, "TEST.DPC 0x1234");
    }

    [Fact]
    public void RejectsOneByteOverExpansionBound()
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => Lz4Block.Validate(23_525, 100, "TEST.DPC 0x1234"));

        Assert.Contains("TEST.DPC 0x1234", error.Message);
        Assert.Contains("23525", error.Message);
        Assert.Contains("100", error.Message);
        Assert.Contains("23524", error.Message);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    [InlineData(5u)]
    [InlineData(6u)]
    [InlineData(7u)]
    public void RejectsStoredSizeBelowFrame(uint stored)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => Lz4Block.Validate(1, stored, "TEST.DPC 0x1234"));

        Assert.Contains("TEST.DPC 0x1234", error.Message);
        Assert.Contains(stored.ToString(), error.Message);
        Assert.Contains("below the 8-byte frame", error.Message);
    }

    [Fact]
    public void AcceptsBlockAtArrayLimit()
    {
        // stored includes the frame prefix, so the block itself is int.MaxValue.
        Lz4Block.Validate(0, (uint)int.MaxValue + 8, "TEST.DPC 0x1234");
    }

    [Fact]
    public void RejectsBlockAboveArrayLimit()
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => Lz4Block.Validate(0, (uint)int.MaxValue + 9, "TEST.DPC 0x1234"));

        Assert.Contains("TEST.DPC 0x1234", error.Message);
        Assert.Contains("block limit", error.Message);
    }

    [Fact]
    public void RejectsOutputAboveArrayLimit()
    {
        // The format bound allows this output, so only the array limit applies.
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => Lz4Block.Validate((uint)int.MaxValue + 1, 9_000_008, "TEST.DPC 0x1234"));

        Assert.Contains("array limit", error.Message);
        Assert.Contains("2147483648", error.Message);
        Assert.Contains("2295000064", error.Message);
    }

    [Fact]
    public void BoundMessageNamesSourceDeclaredStoredAndMaximum()
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => Lz4Block.Validate(1_000_000, 16, "TEST.DPC 0x1234"));

        Assert.Contains("TEST.DPC 0x1234", error.Message);
        Assert.Contains("1000000", error.Message);
        Assert.Contains("16", error.Message);
        Assert.Contains("2104", error.Message);
    }
}
