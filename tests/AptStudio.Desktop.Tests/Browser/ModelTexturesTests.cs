// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections;
using AptStudio.Core.Assets;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ModelTexturesTests
{
    private const ulong HugTorsoMesh = 0x38433B86B7A98701;
    private const ulong HugTorsoMaterial = 0x131C76995DBA2E52;
    private const ulong HugTorsoPacket = 0xDE496FBA31FC38CC;
    private const ulong HugTorsoTexture = 0xDA337B683BD46F87;

    [Fact]
    public void BindsHugTorsoPacketToItsDraw()
    {
        using ModelTexturesFixture fixture = new();
        fixture.AddMaterial("VENICE.DPC", HugTorsoMaterial, HugTorsoPacket, HugTorsoTexture);
        fixture.AddBitmap(
            "VENICE.DPC", HugTorsoTexture, 1024, 1024, 2,
            ModelTexturesFixture.Red(1024, 1024, 2));
        ModelSurfaceContext context = fixture.Skinned(
            "MESH.DPC",
            HugTorsoMesh,
            [HugTorsoMaterial],
            1,
            fixture.Skin(
                "KISSING.DPC", 0x84316AA817823056, 10, HugTorsoMesh, "MESH.DPC",
                HugTorsoPacket));

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal(HugTorsoMaterial, surface.Materials[0]!.Value);
        DecodedTexture image = Assert.IsType<DecodedTexture>(surface.Textures[0]);
        Assert.Equal(512, image.Width);
        Assert.Equal(512, image.Height);
        Assert.Equal(1, image.Mip);
        Assert.Equal(255, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
        Assert.Equal(512L * 512 * 4, set.ResidentBytes);
        Assert.Equal(1, set.DecodedTextures);
    }

    [Fact]
    public void PrefersSkinArchiveMaterialAndTexture()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x1000;
        const ulong packet = 0x2000;
        const ulong skinTexture = 0x3000;
        const ulong globalTexture = 0x4000;
        fixture.AddMaterial("SKIN.DPC", material, packet, skinTexture);
        fixture.AddBitmap("SKIN.DPC", skinTexture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddMaterial("VENICE.DPC", material, packet, globalTexture);
        fixture.AddBitmap(
            "VENICE.DPC", globalTexture, 4, 4, 1, ModelTexturesFixture.Green(4, 4, 1));
        ModelSurfaceContext context = fixture.Skinned(
            "MESH.DPC",
            0x5000,
            [material],
            1,
            fixture.Skin(
                "SKIN.DPC", 0x6000, 0, 0x5000, "MESH.DPC", packet));

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        DecodedTexture image = Assert.IsType<DecodedTexture>(
            Assert.Single(set.Surfaces).Textures[0]);
        Assert.Equal(255, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
    }

    [Fact]
    public void PrefersMeshOccurrenceArchiveMaterialAndTexture()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3101;
        const ulong packet = 0x3201;
        const ulong meshTexture = 0x3301;
        const ulong globalTexture = 0x3401;
        fixture.AddMaterial("MESH.DPC", material, packet, meshTexture);
        fixture.AddBitmap("MESH.DPC", meshTexture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddMaterial("VENICE.DPC", material, packet, globalTexture);
        fixture.AddBitmap(
            "VENICE.DPC", globalTexture, 4, 4, 1, ModelTexturesFixture.Green(4, 4, 1));
        ModelSurfaceContext context = fixture.Direct("MESH.DPC", 0x3500, [material], 1);

        DecodedTexture image = Assert.IsType<DecodedTexture>(
            Assert.Single(fixture.Build().Resolve(context, CancellationToken.None).Surfaces)
                .Textures[0]);

        Assert.Equal(255, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
    }

    [Fact]
    public void PrefersSkinTextureOccurrenceOverGlobalUnderAGlobalMaterial()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3601;
        const ulong packet = 0x3701;
        const ulong texture = 0x3801;
        fixture.AddMaterial("VENICE.DPC", material, packet, texture);
        fixture.AddBitmap("SKIN.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddBitmap(
            "GLOBAL.DPC", texture, 4, 4, 1, ModelTexturesFixture.Green(4, 4, 1));
        ModelSurfaceContext context = fixture.Skinned(
            "MESH.DPC",
            0x3900,
            [material],
            1,
            fixture.Skin("SKIN.DPC", 0x3A00, 0, 0x3900, "MESH.DPC", packet));

        DecodedTexture image = Assert.IsType<DecodedTexture>(
            Assert.Single(fixture.Build().Resolve(context, CancellationToken.None).Surfaces)
                .Textures[0]);

        Assert.Equal(255, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
    }

    [Fact]
    public void FallsBackToGlobalBitmapWhenContextHasNoCopy()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3B01;
        const ulong texture = 0x3C01;
        fixture.AddMaterial("MESH.DPC", material, 0x3D01, texture);
        fixture.AddBitmap(
            "GLOBAL.DPC", texture, 4, 4, 1, ModelTexturesFixture.Blue(4, 4, 1));
        ModelSurfaceContext context = fixture.Direct("MESH.DPC", 0x3E00, [material], 1);

        DecodedTexture image = Assert.IsType<DecodedTexture>(
            Assert.Single(fixture.Build().Resolve(context, CancellationToken.None).Surfaces)
                .Textures[0]);

        Assert.Equal(255, image.Rgba[2]);
    }

    [Fact]
    public void OrdersThreeDrawsByPartPacketSignatures()
    {
        using ModelTexturesFixture fixture = new();
        const ulong b8 = 0xB8A3EDA97F3A571E;
        const ulong ce = 0x91CE8E4C2A4F4AFB;
        const ulong ea = 0xEA792A63D5D06CD4;
        const ulong b8Texture = 0x1001;
        const ulong ceTexture = 0x1002;
        const ulong eaTexture = 0x1003;
        fixture.AddMaterial("COMMON.DPC", b8, 0xC7367DB0AD8FEFD8, b8Texture);
        fixture.AddMaterial("COMMON.DPC", ce, 0xE3225FB64ACFF507, ceTexture);
        fixture.AddMaterial("COMMON.DPC", ea, 0x5DA5436FB43F7265, eaTexture);
        fixture.AddBitmap("COMMON.DPC", b8Texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddBitmap("COMMON.DPC", ceTexture, 4, 4, 1, ModelTexturesFixture.Green(4, 4, 1));
        fixture.AddBitmap("COMMON.DPC", eaTexture, 4, 4, 1, ModelTexturesFixture.Blue(4, 4, 1));
        ModelSurfaceContext context = fixture.Skinned(
            "COMMON.DPC",
            0x82A3394B4439A5DA,
            [b8, ce, ea],
            3,
            fixture.Skin(
                "COMMON.DPC", 0xEDCF3D9C1D107722, 15, 0x82A3394B4439A5DA, "COMMON.DPC",
                0x5DA5436FB43F7265, 0xC7367DB0AD8FEFD8, 0xE3225FB64ACFF507));

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal([ea, b8, ce], surface.Materials.Select(name => name!.Value));
        Assert.Equal(0, surface.Textures[0]!.Rgba[0]);
        Assert.Equal(255, surface.Textures[0]!.Rgba[2]);
        Assert.Equal(255, surface.Textures[1]!.Rgba[0]);
        Assert.Equal(255, surface.Textures[2]!.Rgba[1]);
    }

    [Fact]
    public void BindsDirectStandaloneMeshWithOneDependency()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7066DC392F68466D;
        const ulong texture = 0x681F8DD587C594AC;
        fixture.AddMaterial("SHARED.DPC", material, 0x1234, texture);
        fixture.AddBitmap("SHARED.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        ModelSurfaceContext context = fixture.Direct(
            "SHARED.DPC", 0x6CA11F3C20DC5138, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal(material, surface.Materials[0]!.Value);
        Assert.NotNull(surface.Textures[0]);
    }

    [Fact]
    public void AppliesVerifiedOwnerToDirectMultiDraw()
    {
        using ModelTexturesFixture fixture = new();
        const ulong first = 0x3F01;
        const ulong second = 0x3F02;
        const ulong firstPacket = 0x4F01;
        const ulong secondPacket = 0x4F02;
        fixture.AddMaterial("MESH.DPC", first, firstPacket, 0x5F01);
        fixture.AddMaterial("MESH.DPC", second, secondPacket, 0x5F02);
        fixture.AddBitmap("MESH.DPC", 0x5F01, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddBitmap("MESH.DPC", 0x5F02, 4, 4, 1, ModelTexturesFixture.Green(4, 4, 1));
        ModelSurfaceContext context = fixture.Skinned(
            "MESH.DPC",
            0x3F03,
            [first, second],
            2,
            fixture.Skin(
                "SKIN.DPC", 0x3F04, 0, 0x3F03, "MESH.DPC",
                secondPacket, firstPacket));

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal([second, first], surface.Materials.Select(name => name!.Value));
        Assert.Equal(255, surface.Textures[0]!.Rgba[1]);
        Assert.Equal(255, surface.Textures[1]!.Rgba[0]);
    }

    [Fact]
    public void EqualCountsWithoutPacketsStayShaded()
    {
        using ModelTexturesFixture fixture = new();
        const ulong first = 0x2001;
        const ulong second = 0x2002;
        const ulong third = 0x2003;
        fixture.AddMaterial("COMMON.DPC", first, 0x31, 0x4001);
        fixture.AddMaterial("COMMON.DPC", second, 0x32, 0x4002);
        fixture.AddMaterial("COMMON.DPC", third, 0x33, 0x4003);
        fixture.AddBitmap("COMMON.DPC", 0x4001, 4, 4, 1);
        fixture.AddBitmap("COMMON.DPC", 0x4002, 4, 4, 1);
        fixture.AddBitmap("COMMON.DPC", 0x4003, 4, 4, 1);
        ModelSurfaceContext context = fixture.Direct(
            "COMMON.DPC", 0xAD76B8438F1D47B3, [first, second, third], 3);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.All(surface.Materials, name => Assert.Null(name));
        Assert.All(surface.Textures, texture => Assert.Null(texture));
        Assert.Equal(0, set.ResidentBytes);
        Assert.Equal(0, set.DecodedTextures);
    }

    [Fact]
    public void AmbiguousDuplicateSignaturesStayShaded()
    {
        using ModelTexturesFixture fixture = new();
        const ulong first = 0x2101;
        const ulong second = 0x2102;
        const ulong packet = 0x5101;
        fixture.AddMaterial("COMMON.DPC", first, packet, 0x4101);
        fixture.AddMaterial("COMMON.DPC", second, packet, 0x4102);
        fixture.AddBitmap("COMMON.DPC", 0x4101, 4, 4, 1);
        fixture.AddBitmap("COMMON.DPC", 0x4102, 4, 4, 1);
        ModelSurfaceContext context = fixture.Skinned(
            "COMMON.DPC",
            0x2200,
            [first, second],
            2,
            fixture.Skin(
                "COMMON.DPC", 0x2300, 0, 0x2200, "COMMON.DPC", packet, packet));

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.All(surface.Materials, name => Assert.Null(name));
        Assert.All(surface.Textures, texture => Assert.Null(texture));
    }

    [Fact]
    public void ConflictingSinglePacketStaysShaded()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x2401;
        fixture.AddMaterial("COMMON.DPC", material, 0x5401, 0x4401);
        fixture.AddBitmap("COMMON.DPC", 0x4401, 4, 4, 1);
        ModelSurfaceContext context = fixture.Skinned(
            "COMMON.DPC",
            0x2500,
            [material],
            1,
            fixture.Skin(
                "COMMON.DPC", 0x2600, 0, 0x2500, "COMMON.DPC", 0x5402));

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Null(surface.Materials[0]);
        Assert.Null(surface.Textures[0]);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("part")]
    [InlineData("hash")]
    [InlineData("occurrence")]
    [InlineData("body")]
    [InlineData("offset")]
    public void OwnerScopeMustMatchEveryMeshIdentityField(string mismatch)
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x2701;
        const ulong mesh = 0x2702;
        const ulong packet = 0x5701;
        fixture.AddMaterial("COMMON.DPC", material, packet, 0x4701);
        fixture.AddBitmap("COMMON.DPC", 0x4701, 4, 4, 1);
        ModelSkinContext skin = fixture.Skin(
            "COMMON.DPC", 0x2800, 5, mesh, "COMMON.DPC", packet);
        ModelSurfaceContext context = fixture.Skinned(
            mismatch == "occurrence" ? "OTHER.DPC" : "COMMON.DPC",
            mismatch == "hash" ? mesh + 1 : mesh,
            [material],
            1,
            skin,
            partIndex: mismatch == "part" ? 6 : 5,
            meshBodyArchive: mismatch == "body"
                ? fixture.ArchivePath("OTHER.DPC")
                : null,
            meshBodyOffset: mismatch == "offset" ? 32 : 0);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        if (mismatch == "none")
        {
            Assert.Equal(material, surface.Materials[0]!.Value);
            Assert.NotNull(surface.Textures[0]);
            return;
        }

        Assert.Null(surface.Materials[0]);
        Assert.Null(surface.Textures[0]);
        Assert.Equal(0, set.ResidentBytes);
    }

    [Fact]
    public void UnsupportedSelectedOccurrenceDoesNotFallBackToAnotherCopy()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x2901;
        const ulong texture = 0x4901;
        fixture.AddMaterial("MAT.DPC", material, 0x5901, texture);
        fixture.AddBitmap(
            "MAT.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1), key: 0x001E);
        fixture.AddBitmap(
            "GLOBAL.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        ModelSurfaceContext context = fixture.Direct(
            "MESH.DPC", 0x2A00, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal(material, surface.Materials[0]!.Value);
        Assert.Null(surface.Textures[0]);
    }

    [Fact]
    public void MissingBitmapLeavesTextureNull()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x2A01;
        fixture.AddMaterial("A.DPC", material, 0x5A01, 0x4A01);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x2A02, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal(material, surface.Materials[0]!.Value);
        Assert.Null(surface.Textures[0]);
        Assert.Equal(0, set.ResidentBytes);
    }

    [Fact]
    public void MaterialWithoutSlotZeroLeavesTextureNull()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x2A03;
        fixture.AddMaterial("A.DPC", material, 0x5A03, null);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x2A04, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal(material, surface.Materials[0]!.Value);
        Assert.Null(surface.Textures[0]);
    }

    [Fact]
    public void MaterialLinkHashIsPartOfIdentity()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7201;
        const ulong texture = 0x7202;
        fixture.AddMaterial("A.DPC", material, 0x7203, texture, link: 0x7204);
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddMaterial("B.DPC", material, 0x7203, texture, link: 0x7205);
        ModelSurfaceContext context = fixture.Direct("MESH.DPC", 0x7206, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal(material, surface.Materials[0]!.Value);
        Assert.Null(surface.Textures[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MaterialCopiesWithSameSlotMustAlsoAgreeOnPixels(bool identical)
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x2B01;
        const ulong packet = 0x5B01;
        const ulong texture = 0x4B01;
        fixture.AddMaterial("A.DPC", material, packet, texture);
        fixture.AddMaterial("B.DPC", material, packet, texture);
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddBitmap(
            "B.DPC",
            texture,
            4,
            4,
            1,
            identical
                ? ModelTexturesFixture.Red(4, 4, 1)
                : ModelTexturesFixture.Green(4, 4, 1));
        ModelSurfaceContext context = fixture.Skinned(
            "MESH.DPC",
            0x2C00,
            [material],
            1,
            fixture.Skin(
                "SKIN.DPC", 0x2D00, 0, 0x2C00, "MESH.DPC", packet));

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal(material, surface.Materials[0]!.Value);
        if (identical)
        {
            Assert.NotNull(surface.Textures[0]);
            Assert.Equal(255, surface.Textures[0]!.Rgba[0]);
        }
        else
        {
            Assert.Null(surface.Textures[0]);
            Assert.Equal(0, set.ResidentBytes);
        }
    }

    [Fact]
    public void SameArchiveDuplicateBitmapBodiesMustAgreeOnPixels()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x2E01;
        const ulong texture = 0x4E01;
        fixture.AddMaterial("A.DPC", material, 0x5E01, texture);
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Green(4, 4, 1));
        ModelSurfaceContext context = fixture.Direct(
            "MESH.DPC", 0x2F00, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        Assert.Null(Assert.Single(set.Surfaces).Textures[0]);
    }

    [Fact]
    public void SameStoredBytesWithDifferentDecodableLayoutMustNotAlias()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x2E02;
        const ulong texture = 0x4E02;
        byte[] stored = new byte[16];
        fixture.AddMaterial("A.DPC", material, 0x5E02, texture);
        fixture.AddBitmap("A.DPC", texture, 8, 4, 1, stored);
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1, stored, key: 0x001D);
        ModelSurfaceContext context = fixture.Direct("MESH.DPC", 0x2F02, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        Assert.Null(Assert.Single(set.Surfaces).Textures[0]);
    }

    [Fact]
    public void SameBodyAliasesAreOneCandidate()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3001;
        const ulong texture = 0x5001;
        fixture.AddMaterial("A.DPC", material, 0x6001, texture);
        AssetEntry row = fixture.AddBitmap(
            "A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddBitmapAlias(row, staleHead: true);
        ModelSurfaceContext context = fixture.Direct(
            "MESH.DPC", 0x3100, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        Assert.NotNull(Assert.Single(set.Surfaces).Textures[0]);
        Assert.Equal(1, set.DecodedTextures);
    }

    [Fact]
    public void ChoosesLargestMipNoLargerThan512()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3201;
        const ulong texture = 0x5201;
        fixture.AddMaterial("A.DPC", material, 0x6201, texture);
        fixture.AddBitmap(
            "A.DPC", texture, 2048, 2048, 4, ModelTexturesFixture.Red(2048, 2048, 4));
        ModelSurfaceContext context = fixture.Direct(
            "MESH.DPC", 0x3300, [material], 1);

        DecodedTexture image = Assert.IsType<DecodedTexture>(
            Assert.Single(fixture.Build().Resolve(context, CancellationToken.None).Surfaces)
                .Textures[0]);

        Assert.Equal(512, image.Width);
        Assert.Equal(512, image.Height);
        Assert.Equal(2, image.Mip);
    }

    [Fact]
    public void ShadesLz4BodiesBeyondTheDecodeCeiling()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7101;
        const ulong texture = 0x7102;
        fixture.AddMaterial("A.DPC", material, 0x7103, texture);
        byte[] chain = new byte[22_282_240];
        AssetEntry entry = fixture.AddCompressedBitmap(
            "A.DPC", texture, 4096, 4096, 4, chain);
        Assert.True(entry.Bitmap!.BodySize > ModelTextures.DecodeBodyLimit);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x7104, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal(material, surface.Materials[0]!.Value);
        Assert.Null(surface.Textures[0]);
        Assert.Equal(0, set.ResidentBytes);
    }

    [Fact]
    public void DecodesACompressedModelTexture()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7201;
        const ulong texture = 0x7202;
        fixture.AddMaterial("A.DPC", material, 0x7203, texture);
        fixture.AddCompressedBitmap(
            "A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1), key: 0x001B);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x7204, [material], 1);

        DecodedTexture image = Assert.IsType<DecodedTexture>(
            Assert.Single(fixture.Build().Resolve(context, CancellationToken.None).Surfaces)
                .Textures[0]);

        Assert.Equal(4, image.Width);
        Assert.Equal(4, image.Height);
        Assert.Equal(255, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
    }

    [Fact]
    public void DecodesAnIndependentlyEncodedLz4LiteralBlock()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7205;
        const ulong texture = 0x7206;
        fixture.AddMaterial("A.DPC", material, 0x7207, texture);
        byte[] chain = ModelTexturesFixture.Red(8, 8, 1);
        byte[] body = new byte[chain.Length + 4];
        chain.CopyTo(body, 0);
        fixture.AddCompressedBitmapBlock(
            "A.DPC",
            texture,
            8,
            8,
            1,
            chain,
            ModelTexturesFixture.LiteralLz4Block(body),
            key: 0x001B);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x7208, [material], 1);

        DecodedTexture image = Assert.IsType<DecodedTexture>(
            Assert.Single(fixture.Build().Resolve(context, CancellationToken.None).Surfaces)
                .Textures[0]);

        Assert.Equal(8, image.Width);
        Assert.Equal(8, image.Height);
        Assert.Equal(8 * 8 * 4, image.Rgba.Length);
        for (int at = 0; at < image.Rgba.Length; at += 4)
        {
            Assert.Equal(255, image.Rgba[at]);
            Assert.Equal(0, image.Rgba[at + 1]);
            Assert.Equal(0, image.Rgba[at + 2]);
        }
    }

    [Fact]
    public void DecodesAnIndependentlyEncodedLz4MatchBlock()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7209;
        const ulong texture = 0x720A;
        fixture.AddMaterial("A.DPC", material, 0x720B, texture);
        byte[] red = ModelTexturesFixture.Red(4, 4, 1);
        byte[] blue = ModelTexturesFixture.Blue(4, 4, 1);
        byte[] chain = new byte[72];
        for (int part = 0; part < 4; part++)
        {
            red.CopyTo(chain, part * 8);
        }

        for (int part = 4; part < 9; part++)
        {
            blue.CopyTo(chain, part * 8);
        }

        byte[] body = new byte[chain.Length + 4];
        chain.CopyTo(body, 0);
        byte[] block = ModelTexturesFixture.MatchLz4Block(
            body.AsSpan(0, 8), offset: 8, matchLength: 24, body.AsSpan(32));
        fixture.AddCompressedBitmapBlock(
            "A.DPC", texture, 12, 12, 1, chain, block, key: 0x001B);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x720C, [material], 1);

        DecodedTexture image = Assert.IsType<DecodedTexture>(
            Assert.Single(fixture.Build().Resolve(context, CancellationToken.None).Surfaces)
                .Textures[0]);

        Assert.Equal(12, image.Width);
        Assert.Equal(12, image.Height);
        Assert.Equal(12 * 12 * 4, image.Rgba.Length);
        AssertRed(image, 0, 0);
        AssertRed(image, 8, 0);
        AssertRed(image, 0, 4);
        AssertBlue(image, 4, 4);
        AssertBlue(image, 8, 8);
    }

    private static void AssertRed(DecodedTexture image, int x, int y)
    {
        int at = (y * image.Width + x) * 4;
        Assert.Equal(255, image.Rgba[at]);
        Assert.Equal(0, image.Rgba[at + 1]);
        Assert.Equal(0, image.Rgba[at + 2]);
    }

    private static void AssertBlue(DecodedTexture image, int x, int y)
    {
        int at = (y * image.Width + x) * 4;
        Assert.Equal(0, image.Rgba[at]);
        Assert.Equal(0, image.Rgba[at + 1]);
        Assert.Equal(255, image.Rgba[at + 2]);
    }

    [Fact]
    public void MalformedCompressedBlockLeavesTheTextureUnresolved()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7301;
        const ulong texture = 0x7302;
        fixture.AddMaterial("A.DPC", material, 0x7303, texture);
        AssetEntry entry = fixture.AddCompressedBitmap(
            "A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1), key: 0x001B);
        fixture.CorruptCompressedPayload(entry);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x7304, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        Assert.Null(Assert.Single(set.Surfaces).Textures[0]);
        Assert.Equal(0, set.ResidentBytes);
        Assert.Equal(0, set.DecodedTextures);
    }

    [Fact]
    public void ShortCompressedBodyLeavesTheTextureUnresolved()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7401;
        const ulong texture = 0x7402;
        fixture.AddMaterial("A.DPC", material, 0x7403, texture);
        AssetEntry entry = fixture.AddCompressedBitmap(
            "A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1), key: 0x001B);
        fixture.TruncateCompressedPayload(entry, keepBytes: 2);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x7404, [material], 1);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        Assert.Null(Assert.Single(set.Surfaces).Textures[0]);
        Assert.Equal(0, set.ResidentBytes);
        Assert.Equal(0, set.DecodedTextures);
    }

    [Fact]
    public void CancellationBetweenCompressedSurfacesDoesNotRetainPartialResidency()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7501;
        const ulong texture = 0x7502;
        fixture.AddMaterial("A.DPC", material, 0x7503, texture);
        fixture.AddCompressedBitmap(
            "A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1), key: 0x001B);
        ModelSurfaceContext first = fixture.Direct("A.DPC", 0x7504, [material], 1);
        ModelSurfaceContext second = fixture.Direct("A.DPC", 0x7505, [material], 1);
        using CancellationTokenSource cancel = new();
        CancelOnSecondIndexList contexts = new([first, second], cancel);
        ModelTextures resolver = fixture.Build();

        Assert.Throws<OperationCanceledException>(() =>
            resolver.ResolveAll(contexts, cancel.Token));

        ModelTextureSet retry = resolver.ResolveAll(
            [first, second], CancellationToken.None);
        Assert.Equal(2, retry.Surfaces.Count);
        Assert.All(retry.Surfaces, surface => Assert.NotNull(surface.Textures[0]));
        Assert.Equal(1, retry.DecodedTextures);
    }

    [Fact]
    public void ResidencyStopsAtSixteenMebibytes()
    {
        using ModelTexturesFixture fixture = new();
        const int draws = 17;
        ulong[] names = new ulong[draws];
        ulong[] packets = new ulong[draws];
        for (int draw = 0; draw < draws; draw++)
        {
            names[draw] = 0x7000UL + (ulong)draw;
            packets[draw] = 0x8000UL + (ulong)draw;
            fixture.AddMaterial("A.DPC", names[draw], packets[draw], 0x9000UL + (ulong)draw);
            fixture.AddBitmap("A.DPC", 0x9000UL + (ulong)draw, 512, 512, 1);
        }

        ModelSurfaceContext context = fixture.Skinned(
            "A.DPC",
            0x3400,
            names,
            draws,
            fixture.Skin("A.DPC", 0x3500, 0, 0x3400, "A.DPC", packets));

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.All(surface.Textures.Take(16), texture => Assert.NotNull(texture));
        Assert.Null(surface.Textures[16]);
        Assert.Equal(16L * 1024 * 1024, set.ResidentBytes);
        Assert.Equal(16, set.DecodedTextures);
    }

    [Fact]
    public void ReusesOnePhysicalTextureAcrossSurfaces()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3601;
        const ulong texture = 0x5601;
        fixture.AddMaterial("A.DPC", material, 0x6601, texture);
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        ModelSurfaceContext first = fixture.Direct(
            "A.DPC", 0x3700, [material], 1);
        ModelSurfaceContext second = fixture.Direct(
            "A.DPC", 0x3701, [material], 1);

        ModelTextureSet set = fixture.Build().ResolveAll([first, second], CancellationToken.None);

        Assert.Equal(2, set.Surfaces.Count);
        Assert.Same(set.Surfaces[0].Textures[0], set.Surfaces[1].Textures[0]);
        Assert.Equal(4L * 4 * 4, set.ResidentBytes);
        Assert.Equal(1, set.DecodedTextures);
    }

    [Fact]
    public void CachesFinalResultByScope()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3801;
        const ulong texture = 0x5801;
        fixture.AddMaterial("A.DPC", material, 0x6801, texture);
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1);
        ModelSurfaceContext context = fixture.Direct(
            "A.DPC", 0x3900, [material], 1);
        ModelTextures textures = fixture.Build();

        ModelTextureSet first = textures.Resolve(context, CancellationToken.None);
        ModelTextureSet second = textures.Resolve(context, CancellationToken.None);
        ModelSurfaceContext other = fixture.Direct(
            "A.DPC", 0x3901, [material], 1);
        ModelTextureSet third = textures.Resolve(other, CancellationToken.None);

        Assert.Same(first, second);
        Assert.NotSame(first, third);
    }

    [Fact]
    public void ClearAndNewResolverCannotServeTheOldScope()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3802;
        const ulong texture = 0x5802;
        fixture.AddMaterial("A.DPC", material, 0x6802, texture);
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1);
        ModelSurfaceContext context = fixture.Direct(
            "A.DPC", 0x3902, [material], 1);
        ModelTextures firstResolver = fixture.Build();
        ModelTextureSet first = firstResolver.Resolve(context, CancellationToken.None);
        Assert.Same(first, firstResolver.Resolve(context, CancellationToken.None));

        firstResolver.Clear();
        ModelTextureSet afterClear = firstResolver.Resolve(
            context, CancellationToken.None);

        ModelTextures secondResolver = fixture.Build();
        ModelTextureSet afterReload = secondResolver.Resolve(
            context, CancellationToken.None);

        Assert.NotSame(first, afterClear);
        Assert.NotEqual(firstResolver.CatalogToken, secondResolver.CatalogToken);
        Assert.NotSame(afterClear, afterReload);
    }

    [Fact]
    public void HonorsCancellationBeforeLoading()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3A01;
        fixture.AddMaterial("A.DPC", material, 0x6A01, 0x5A01);
        fixture.AddBitmap("A.DPC", 0x5A01, 4, 4, 1);
        ModelSurfaceContext context = fixture.Direct(
            "A.DPC", 0x3B00, [material], 1);

        Assert.Throws<OperationCanceledException>(() =>
            fixture.Build().Resolve(context, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void ClosesEachArchiveStreamBeforeReadingTheNextSurface()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7901;
        const ulong texture = 0x7902;
        fixture.AddMaterial("A.DPC", material, 0x7903, texture);
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1);
        ModelSurfaceContext first = fixture.Direct("A.DPC", 0x7904, [material], 1);
        ModelSurfaceContext second = fixture.Direct("A.DPC", 0x7905, [material], 1);
        ObservedList contexts = new(
            [first, second],
            index =>
            {
                if (index == 1)
                {
                    AssertArchivesAreClosed(fixture.Directory);
                }
            });

        ModelTextureSet set = fixture.Build().ResolveAll(
            contexts, CancellationToken.None);

        Assert.Equal(2, set.Surfaces.Count);
        Assert.All(set.Surfaces, surface => Assert.NotNull(surface.Textures[0]));
    }

    [Fact]
    public void DisposesArchiveStreamsAfterResolve()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7601;
        const ulong texture = 0x7602;
        fixture.AddMaterial("A.DPC", material, 0x7603, texture);
        fixture.AddCompressedBitmap(
            "A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1), key: 0x001B);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x7604, [material], 1);

        Assert.NotNull(fixture.Build().Resolve(context, CancellationToken.None)
            .Surfaces[0].Textures[0]);

        AssertArchivesAreClosed(fixture.Directory);
    }

    [Fact]
    public void DisposesArchiveStreamsAfterCancellation()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7701;
        const ulong texture = 0x7702;
        fixture.AddMaterial("A.DPC", material, 0x7703, texture);
        fixture.AddBitmap("A.DPC", texture, 4, 4, 1);
        ModelSurfaceContext first = fixture.Direct("A.DPC", 0x7704, [material], 1);
        ModelSurfaceContext second = fixture.Direct("A.DPC", 0x7705, [material], 1);
        using CancellationTokenSource cancel = new();
        CancelOnSecondIndexList contexts = new([first, second], cancel);

        Assert.Throws<OperationCanceledException>(() =>
            fixture.Build().ResolveAll(contexts, cancel.Token));

        AssertArchivesAreClosed(fixture.Directory);
    }

    [Fact]
    public void DisposesArchiveStreamsAfterCompressedDecodeFailure()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x7801;
        const ulong texture = 0x7802;
        fixture.AddMaterial("A.DPC", material, 0x7803, texture);
        AssetEntry entry = fixture.AddCompressedBitmap(
            "A.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1), key: 0x001B);
        fixture.CorruptCompressedPayload(entry);
        ModelSurfaceContext context = fixture.Direct("A.DPC", 0x7804, [material], 1);

        Assert.Null(fixture.Build().Resolve(context, CancellationToken.None)
            .Surfaces[0].Textures[0]);

        AssertArchivesAreClosed(fixture.Directory);
    }

    private static void AssertArchivesAreClosed(string directory)
    {
        foreach (string path in Directory.EnumerateFiles(directory))
        {
            using FileStream stream = new(
                path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
    }

    [Fact]
    public void CancelsBetweenSurfaceLoadsWithoutCaching()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x3A02;
        fixture.AddMaterial("A.DPC", material, 0x6A02, 0x5A02);
        fixture.AddBitmap("A.DPC", 0x5A02, 4, 4, 1);
        ModelSurfaceContext first = fixture.Direct(
            "A.DPC", 0x3B01, [material], 1);
        ModelSurfaceContext second = fixture.Direct(
            "A.DPC", 0x3B02, [material], 1);
        using CancellationTokenSource cancel = new();
        CancelOnSecondIndexList contexts = new([first, second], cancel);
        ModelTextures resolver = fixture.Build();

        Assert.Throws<OperationCanceledException>(() =>
            resolver.ResolveAll(contexts, cancel.Token));

        ModelTextureSet retry = resolver.ResolveAll(
            [first, second], CancellationToken.None);
        Assert.Equal(2, retry.Surfaces.Count);
        Assert.All(retry.Surfaces, surface => Assert.NotNull(surface.Textures[0]));
    }

    private sealed class ObservedList : IReadOnlyList<ModelSurfaceContext>
    {
        private readonly IReadOnlyList<ModelSurfaceContext> _items;
        private readonly Action<int> _observed;

        public ObservedList(IReadOnlyList<ModelSurfaceContext> items, Action<int> observed)
        {
            _items = items;
            _observed = observed;
        }

        public int Count => _items.Count;

        public ModelSurfaceContext this[int index]
        {
            get
            {
                _observed(index);
                return _items[index];
            }
        }

        public IEnumerator<ModelSurfaceContext> GetEnumerator()
        {
            foreach (ModelSurfaceContext item in _items)
            {
                yield return item;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class CancelOnSecondIndexList : IReadOnlyList<ModelSurfaceContext>
    {
        private readonly IReadOnlyList<ModelSurfaceContext> _items;
        private readonly CancellationTokenSource _cancel;

        public CancelOnSecondIndexList(
            IReadOnlyList<ModelSurfaceContext> items,
            CancellationTokenSource cancel)
        {
            _items = items;
            _cancel = cancel;
        }

        public int Count => _items.Count;

        public ModelSurfaceContext this[int index]
        {
            get
            {
                if (index == 1)
                {
                    _cancel.Cancel();
                }

                return _items[index];
            }
        }

        public IEnumerator<ModelSurfaceContext> GetEnumerator()
        {
            foreach (ModelSurfaceContext item in _items)
            {
                yield return item;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
