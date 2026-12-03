// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Links;

namespace AptStudio.Core.Tests.Links;

public sealed class MeshMaterialBindingTests
{
    private static readonly IReadOnlyDictionary<ulong, ulong> NoSignatures =
        new Dictionary<ulong, ulong>();

    [Fact]
    public void BindsSoleDependencyToOneDraw()
    {
        IReadOnlyList<ulong>? order = MeshMaterialBinding.Order([0xAA], NoSignatures, [], 1);

        Assert.NotNull(order);
        Assert.Equal([0xAAUL], order);
    }

    [Fact]
    public void ConfirmingSinglePacketBindsOneDraw()
    {
        Dictionary<ulong, ulong> signatures = new() { [0xAA] = 0x11 };

        Assert.Equal([0xAAUL], MeshMaterialBinding.Order([0xAA], signatures, [0x11], 1));
    }

    [Fact]
    public void ConflictingSinglePacketDoesNotBind()
    {
        Dictionary<ulong, ulong> signatures = new() { [0xAA] = 0x11 };

        Assert.Null(MeshMaterialBinding.Order([0xAA], signatures, [0x22], 1));
        Assert.Null(MeshMaterialBinding.Order([0xAA], NoSignatures, [0x11], 1));
    }

    [Fact]
    public void ReordersEqualCountDrawsByPacketSignatures()
    {
        const ulong b8 = 0xB8A3EDA97F3A571E;
        const ulong ce = 0x91CE8E4C2A4F4AFB;
        const ulong ea = 0xEA792A63D5D06CD4;
        Dictionary<ulong, ulong> signatures = new()
        {
            [b8] = 0xC7367DB0AD8FEFD8,
            [ce] = 0xE3225FB64ACFF507,
            [ea] = 0x5DA5436FB43F7265,
        };

        IReadOnlyList<ulong>? order = MeshMaterialBinding.Order(
            [b8, ce, ea],
            signatures,
            [0x5DA5436FB43F7265, 0xC7367DB0AD8FEFD8, 0xE3225FB64ACFF507],
            3);

        Assert.NotNull(order);
        Assert.Equal([ea, b8, ce], order);
    }

    [Fact]
    public void RejectsReusedSignatureForTwoNames()
    {
        Dictionary<ulong, ulong> signatures = new()
        {
            [0xA1] = 0x51,
            [0xA2] = 0x51,
        };

        Assert.Null(MeshMaterialBinding.Order([0xA1, 0xA2], signatures, [0x51, 0x51], 2));
    }

    [Fact]
    public void RejectsCountMismatch()
    {
        Dictionary<ulong, ulong> signatures = new()
        {
            [0xA1] = 0x51,
            [0xA2] = 0x52,
            [0xA3] = 0x53,
        };

        Assert.Null(MeshMaterialBinding.Order([0xA1, 0xA2, 0xA3], signatures, [0x51, 0x52], 3));
        Assert.Null(MeshMaterialBinding.Order([0xA1, 0xA2], signatures, [0x51, 0x52], 3));
        Assert.Null(MeshMaterialBinding.Order([0xA1, 0xA2, 0xA3, 0xA4], signatures, [0x51, 0x52, 0x53, 0x54], 3));
    }

    [Fact]
    public void RejectsAbsentMultiDrawPackets()
    {
        Dictionary<ulong, ulong> signatures = new()
        {
            [0xA1] = 0x51,
            [0xA2] = 0x52,
        };

        Assert.Null(MeshMaterialBinding.Order([0xA1, 0xA2], signatures, [], 2));
    }

    [Fact]
    public void RejectsPacketWithoutUniqueDeclaredMatch()
    {
        Dictionary<ulong, ulong> signatures = new()
        {
            [0xA1] = 0x51,
            [0xA2] = 0x52,
        };

        Assert.Null(MeshMaterialBinding.Order([0xA1, 0xA2], signatures, [0x51, 0x53], 2));
        Assert.Null(MeshMaterialBinding.Order([0xA1, 0xA2], signatures, [0x51, 0x51], 2));
    }

    [Fact]
    public void RejectsExtraDependencyOnOneDraw()
    {
        Assert.Null(MeshMaterialBinding.Order([0xA1, 0xA2], NoSignatures, [], 1));
        Assert.Null(MeshMaterialBinding.Order([], NoSignatures, [], 1));
        Assert.Null(MeshMaterialBinding.Order([0xA1], NoSignatures, [], 0));
    }

    [Fact]
    public void RejectsMultipleSingleDrawPackets()
    {
        Dictionary<ulong, ulong> signatures = new() { [0xA1] = 0x51 };

        Assert.Null(MeshMaterialBinding.Order([0xA1], signatures, [0x51, 0x51], 1));
    }

    [Fact]
    public void ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(
            () => MeshMaterialBinding.Order(null!, NoSignatures, [], 1));
        Assert.Throws<ArgumentNullException>(
            () => MeshMaterialBinding.Order([0xA1], null!, [], 1));
        Assert.Throws<ArgumentNullException>(
            () => MeshMaterialBinding.Order([0xA1], NoSignatures, null!, 1));
    }
}
