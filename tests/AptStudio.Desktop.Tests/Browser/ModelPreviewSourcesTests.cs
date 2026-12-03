// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Meshes;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ModelPreviewSourcesTests
{
    [Fact]
    public void DirectSingleDrawPaintsWithoutAnOwner()
    {
        using ModelTexturesFixture fixture = new();
        const ulong material = 0x8101;
        const ulong texture = 0x8102;
        fixture.AddMaterial("MESH.DPC", material, 0x8103, texture);
        fixture.AddBitmap(
            "MESH.DPC", texture, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        AssetEntry mesh = MeshEntry(fixture, "MESH.DPC", 0x8104);
        ModelSurfaceContext? context = ModelPreviewSources.Direct(
            mesh, Surface(1, material));

        Assert.NotNull(context);
        Assert.Null(context.Skin);
        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);

        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal(material, surface.Materials[0]);
        Assert.NotNull(surface.Textures[0]);
    }

    [Fact]
    public void FromSourceCarriesTheExactSkinPartAndMeshBody()
    {
        using ModelTexturesFixture fixture = new();
        const ulong skinHash = 0x8201;
        const ulong meshHash = 0x8202;
        const ulong first = 0x8203;
        const ulong second = 0x8204;
        const ulong firstPacket = 0x8205;
        const ulong secondPacket = 0x8206;
        fixture.AddMaterial("SKIN.DPC", first, firstPacket, 0x8207);
        fixture.AddMaterial("SKIN.DPC", second, secondPacket, 0x8208);
        fixture.AddBitmap(
            "SKIN.DPC", 0x8207, 4, 4, 1, ModelTexturesFixture.Red(4, 4, 1));
        fixture.AddBitmap(
            "SKIN.DPC", 0x8208, 4, 4, 1, ModelTexturesFixture.Green(4, 4, 1));
        AssetEntry mesh = MeshEntry(fixture, "COMMON.DPC", meshHash);
        AssetEntry skin = SkinEntry(fixture, "SKIN.DPC", skinHash);
        SkinMeshSource source = new(
            new SkinOccurrence(
                skinHash, skin.ArchivePath, skin.BodyArchivePath, skin.Row.BodyOffset),
            7,
            [secondPacket, firstPacket]);

        ModelSurfaceContext? context = ModelPreviewSources.FromSource(
            mesh, Surface(2, first, second), skin, source);

        Assert.NotNull(context);
        Assert.Equal(7, context.PartIndex);
        Assert.Equal(mesh.Row, context.MeshRow);
        Assert.Equal(mesh.ArchivePath, context.MeshOccurrenceArchivePath);
        Assert.Equal(mesh.BodyArchivePath, context.MeshBodyArchivePath);
        Assert.Equal(mesh.Row.BodyOffset, context.MeshBodyOffset);
        Assert.NotNull(context.Skin);
        Assert.Equal(skin.Row, context.Skin.Row);
        Assert.Equal(skin.ArchivePath, context.Skin.ArchivePath);
        Assert.Equal(7, context.Skin.PartIndex);
        Assert.Equal(meshHash, context.Skin.MeshHash);
        Assert.Equal(mesh.ArchivePath, context.Skin.MeshOccurrenceArchivePath);
        Assert.Equal(mesh.BodyArchivePath, context.Skin.MeshBodyArchivePath);
        Assert.Equal(mesh.Row.BodyOffset, context.Skin.MeshBodyOffset);
        Assert.Equal([secondPacket, firstPacket], context.Skin.Packets);

        ModelTextureSet set = fixture.Build().Resolve(context, CancellationToken.None);
        ModelSurfaceTextures surface = Assert.Single(set.Surfaces);
        Assert.Equal([second, first], surface.Materials.Select(name => name!.Value));
        Assert.Equal(255, surface.Textures[0]!.Rgba[1]);
        Assert.Equal(255, surface.Textures[1]!.Rgba[0]);
    }

    [Fact]
    public void FromSourceRejectsAnotherSkinOccurrence()
    {
        using ModelTexturesFixture fixture = new();
        AssetEntry mesh = MeshEntry(fixture, "COMMON.DPC", 0x8301);
        AssetEntry skin = SkinEntry(fixture, "SKIN.DPC", 0x8302);
        SkinMeshSource source = new(
            new SkinOccurrence(
                0x8303, skin.ArchivePath, skin.BodyArchivePath, skin.Row.BodyOffset),
            0,
            [0x8304]);

        ModelSurfaceContext? context = ModelPreviewSources.FromSource(
            mesh, Surface(1, 0x8305), skin, source);

        Assert.Null(context);
    }

    [Fact]
    public void SkinPartCarriesItsOwnPackets()
    {
        using ModelTexturesFixture fixture = new();
        AssetEntry mesh = MeshEntry(fixture, "COMMON.DPC", 0x8401);
        AssetEntry skin = SkinEntry(fixture, "SKIN.DPC", 0x8402);

        ModelSurfaceContext? context = ModelPreviewSources.SkinPart(
            mesh, Surface(1, 0x8403), skin, 5, [0x8404]);

        Assert.NotNull(context);
        Assert.Equal(5, context.PartIndex);
        Assert.NotNull(context.Skin);
        Assert.Equal(5, context.Skin.PartIndex);
        Assert.Equal(mesh.NameHash, context.Skin.MeshHash);
        Assert.Equal([0x8404], context.Skin.Packets);
    }

    [Fact]
    public void OwnedUsesTheOwnerPartAndPackets()
    {
        using ModelTexturesFixture fixture = new();
        AssetEntry mesh = MeshEntry(fixture, "COMMON.DPC", 0x8501);
        MeshOwnerCandidate owner = Candidate(
            fixture.ArchivePath("SKIN.DPC"), 640, 3, 0x8502, 0x8503);

        ModelSurfaceContext? context = ModelPreviewSources.Owned(
            mesh, Surface(2, 0x8504, 0x8505), owner);

        Assert.NotNull(context);
        Assert.Equal(3, context.PartIndex);
        Assert.NotNull(context.Skin);
        Assert.Equal(owner.Row, context.Skin.Row);
        Assert.Equal(owner.ArchivePath, context.Skin.ArchivePath);
        Assert.Equal([0x8502, 0x8503], context.Skin.Packets);
    }

    [Fact]
    public void TwoOwnerBodiesStayShaded()
    {
        MeshOwnerCandidate first = Candidate(
            @"C:\game\LEVELS\A.DPC", 64, 0, 0x8601);
        MeshOwnerCandidate second = Candidate(
            @"C:\game\LEVELS\B.DPC", 96, 0, 0x8602);

        Assert.Null(MeshOwnerPolicy.Choose([first, second]));
    }

    [Fact]
    public void OneBodyWithConflictingPartsStaysShaded()
    {
        string body = @"C:\game\LEVELS\A.DPC";
        MeshOwnerCandidate first = Candidate(body, 64, 0, 0x8701);
        MeshOwnerCandidate second = Candidate(body, 64, 1, 0x8702);

        Assert.Null(MeshOwnerPolicy.Choose([first, second]));
    }

    [Fact]
    public void OneBodyWithOnePartWins()
    {
        string body = @"C:\game\LEVELS\A.DPC";
        MeshOwnerCandidate first = Candidate(body, 64, 0, 0x8801);
        MeshOwnerCandidate repeated = Candidate(body, 64, 0, 0x8801);

        MeshOwnerCandidate? owner = MeshOwnerPolicy.Choose([first, repeated]);

        Assert.NotNull(owner);
        Assert.Equal(0, owner.PartIndex);
        Assert.Equal([0x8801], owner.Packets);
    }

    [Fact]
    public void OneBodySpelledWithDifferentCaseWinsOnce()
    {
        MeshOwnerCandidate first = Candidate(
            @"C:\game\LEVELS\A.DPC", 64, 0, 0x8851);
        MeshOwnerCandidate second = Candidate(
            @"C:\game\levels\a.dpc", 64, 0, 0x8851);

        MeshOwnerCandidate? owner = MeshOwnerPolicy.Choose([first, second]);

        Assert.NotNull(owner);
        Assert.Equal(0, owner.PartIndex);
    }

    [Fact]
    public void DifferentBodyPathsWithTheSameOffsetStayShaded()
    {
        MeshOwnerCandidate first = Candidate(
            @"C:\game\LEVELS\A.DPC", 64, 0, 0x8861);
        MeshOwnerCandidate second = Candidate(
            @"C:\game\LEVELS\B.DPC", 64, 0, 0x8861);

        Assert.Null(MeshOwnerPolicy.Choose([first, second]));
    }

    [Fact]
    public void OneBodyPathWithDifferentOffsetsStaysShaded()
    {
        string body = @"C:\game\LEVELS\A.DPC";
        MeshOwnerCandidate first = Candidate(body, 64, 0, 0x8871);
        MeshOwnerCandidate second = Candidate(body, 96, 0, 0x8871);

        Assert.Null(MeshOwnerPolicy.Choose([first, second]));
    }

    [Fact]
    public void BodyIdentityIgnoresTheOccurrenceArchivePath()
    {
        string body = @"C:\game\LEVELS\A.DPC";
        MeshOwnerCandidate first = Candidate(
            @"C:\game\LEVELS\ONE.DPC", body, 64, 0, 0x8881);
        MeshOwnerCandidate second = Candidate(
            @"C:\game\LEVELS\TWO.DPC", body, 64, 0, 0x8881);

        MeshOwnerCandidate? owner = MeshOwnerPolicy.Choose([first, second]);

        Assert.NotNull(owner);
        Assert.Equal(0, owner.PartIndex);
        Assert.Equal([0x8881], owner.Packets);
    }

    [Fact]
    public void BodyIdentityNormalizesRelativeSegments()
    {
        MeshOwnerCandidate first = Candidate(
            @"C:\game\LEVELS\A.DPC", 64, 0, 0x8891);
        MeshOwnerCandidate second = Candidate(
            @"C:\game\LEVELS\sub\..\A.DPC", 64, 0, 0x8891);

        Assert.NotNull(MeshOwnerPolicy.Choose([first, second]));
    }

    [Theory]
    [InlineData(@"C:\game\LEVELS\a.dpc")]
    [InlineData(@"C:\game\LEVELS\sub\..\A.DPC")]
    public void OneBodyWithEquivalentPathSpellingsAndDifferentPacketsStaysShaded(
        string secondBody)
    {
        MeshOwnerCandidate first = Candidate(
            @"C:\game\LEVELS\A.DPC", 64, 0, 0x88A1);
        MeshOwnerCandidate second = Candidate(secondBody, 64, 0, 0x88A2);

        Assert.Null(MeshOwnerPolicy.Choose([first, second]));
    }

    [Fact]
    public void OneBodyWithDifferentOccurrencePathsAndDifferentPacketsStaysShaded()
    {
        string body = @"C:\game\LEVELS\A.DPC";
        MeshOwnerCandidate first = Candidate(
            @"C:\game\LEVELS\ONE.DPC", body, 64, 0, 0x88B1);
        MeshOwnerCandidate second = Candidate(
            @"C:\game\LEVELS\TWO.DPC", body, 64, 0, 0x88B2);

        Assert.Null(MeshOwnerPolicy.Choose([first, second]));
    }

    [Fact]
    public void OneBodyWithIdenticalPartsWinsOnce()
    {
        string body = @"C:\game\LEVELS\A.DPC";
        MeshOwnerCandidate first = Candidate(body, 64, 0, 0x8901);
        MeshOwnerCandidate second = Candidate(body, 64, 1, 0x8901);

        MeshOwnerCandidate? owner = MeshOwnerPolicy.Choose([second, first]);

        Assert.NotNull(owner);
        Assert.Equal(0, owner.PartIndex);
    }

    private static MeshSurface Surface(int draws, params ulong[] names)
    {
        MeshDraw[] ranges = new MeshDraw[draws];
        for (int draw = 0; draw < draws; draw++)
        {
            ranges[draw] = new MeshDraw(draw * 3, 3);
        }

        return new MeshSurface(
            new MeshGeometry([], [], Vector3.Zero, Vector3.Zero),
            [],
            ranges,
            names);
    }

    private static AssetEntry MeshEntry(
        ModelTexturesFixture fixture,
        string archive,
        ulong hash,
        long offset = 0)
    {
        string path = fixture.ArchivePath(archive);
        DpcEntry row = new(
            hash, MeshHead.ClassHash, hash, (uint)(offset / 32), 0, 0, 0, 0, 0);
        return new AssetEntry(path, path, false, row, null, null);
    }

    private static AssetEntry SkinEntry(
        ModelTexturesFixture fixture,
        string archive,
        ulong hash)
    {
        string path = fixture.ArchivePath(archive);
        DpcEntry row = new(hash, AssetClass.Skin, hash, 0, 0, 0, 0, 0, 0);
        return new AssetEntry(path, path, false, row, null, null);
    }

    private static MeshOwnerCandidate Candidate(
        string body,
        long offset,
        int part,
        params ulong[] packets) =>
        Candidate(@"C:\game\LEVELS\A.DPC", body, offset, part, packets);

    private static MeshOwnerCandidate Candidate(
        string archivePath,
        string body,
        long offset,
        int part,
        params ulong[] packets)
    {
        DpcEntry row = new(
            0x8F00 + (ulong)part,
            AssetClass.Skin,
            0,
            (uint)(offset / 32),
            0,
            0,
            0,
            0,
            0);
        return new MeshOwnerCandidate(archivePath, body, row, part, packets);
    }
}
