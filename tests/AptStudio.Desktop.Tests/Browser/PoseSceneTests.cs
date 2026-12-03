// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Skeletons;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class PoseSceneTests
{
    private const ulong AnimationHash = 0x4444;

    [Fact]
    public void FirstInvalidThenValidSkeletonOccurrenceUsesTheDecodableBody()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        string validPath = Path.Combine(game.Root, "DATAS", "pose-skeleton.DPC");
        string invalidPath = Path.Combine(game.Root, "DATAS", "a-invalid-skeleton.DPC");
        File.Copy(validPath, invalidPath);
        CorruptLz4Payload(invalidPath);

        PoseScene scene = PoseScene.Load(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            CancellationToken.None);

        Assert.NotEmpty(scene.BindPose.Positions);
        string diagnostic = Assert.Single(scene.Diagnostics);
        Assert.Contains("only decodable occurrence", diagnostic, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(invalidPath), diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidThenInvalidSkeletonOccurrenceUsesTheDecodableBody()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        string validPath = Path.Combine(game.Root, "DATAS", "pose-skeleton.DPC");
        string invalidPath = Path.Combine(game.Root, "DATAS", "z-invalid-skeleton.DPC");
        File.Copy(validPath, invalidPath);
        CorruptLz4Payload(invalidPath);

        PoseScene scene = PoseScene.Load(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            CancellationToken.None);

        Assert.NotEmpty(scene.BindPose.Positions);
        Assert.Contains(
            "only decodable occurrence",
            Assert.Single(scene.Diagnostics),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitSkeletonOccurrenceResolvesTwoDecodableBodiesWithoutGuessing()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        string firstPath = Path.Combine(game.Root, "DATAS", "pose-skeleton.DPC");
        string secondPath = Path.Combine(game.Root, "DATAS", "pose-skeleton-copy.DPC");
        File.Copy(firstPath, secondPath, overwrite: true);

        PoseScene scene = PoseScene.Load(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            CancellationToken.None,
            new AnimationSkeletonOccurrence(firstPath, 0));

        Assert.NotEmpty(scene.BindPose.Positions);
        Assert.Empty(scene.Diagnostics);
    }

    [Fact]
    public void TwoDifferentValidMeshesWithTheSameHashAreAmbiguous()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        AssetEntry different = PoseViewTests.CreateDifferentValidMesh(game);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            PoseScene.Load(
                game.Profile,
                [skin, mesh, different],
                skin,
                skeletonRoot,
                CancellationToken.None));

        Assert.Contains("ambiguous", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Path.GetFileName(mesh.ArchivePath), error.Message);
        Assert.Contains(Path.GetFileName(different.ArchivePath), error.Message);
    }

    [Fact]
    public void ExplicitInvalidSkeletonOccurrenceIsNotReplacedByAValidFallback()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        string validPath = Path.Combine(game.Root, "DATAS", "pose-skeleton.DPC");
        string invalidPath = Path.Combine(game.Root, "DATAS", "a-invalid-skeleton.DPC");
        File.Copy(validPath, invalidPath);
        CorruptLz4Payload(invalidPath);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            PoseScene.Load(
                game.Profile,
                [skin, mesh],
                skin,
                skeletonRoot,
                CancellationToken.None,
                new AnimationSkeletonOccurrence(invalidPath, 0)));

        Assert.Contains(Path.GetFileName(invalidPath), error.Message);
        Assert.Contains("no decodable occurrence", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StaleExplicitSkeletonOccurrenceIsRejected()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        string stalePath = Path.Combine(game.Root, "DATAS", "stale-skeleton.DPC");

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            PoseScene.Load(
                game.Profile,
                [skin, mesh],
                skin,
                skeletonRoot,
                CancellationToken.None,
                new AnimationSkeletonOccurrence(stalePath, 0)));

        Assert.Contains("is not in the current catalog", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyDecodableMeshOccurrenceIsUsedWithADiagnostic()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        string invalidPath = Path.Combine(game.Root, "DATAS", "a-invalid-mesh.DPC");
        File.Copy(mesh.ArchivePath, invalidPath);
        CorruptMeshBodySize(invalidPath);
        AssetEntry invalid = mesh with
        {
            ArchivePath = invalidPath,
            BodyArchivePath = invalidPath,
        };

        PoseScene scene = PoseScene.Load(
            game.Profile,
            [skin, invalid, mesh],
            skin,
            skeletonRoot,
            CancellationToken.None);

        Assert.NotEmpty(scene.BindPose.Positions);
        Assert.Contains(
            "mesh 0x",
            Assert.Single(scene.Diagnostics),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveAnimationRejectsASelectedRowOfAnotherClass()
    {
        AssetEntry mesh = GameSessionTestData.Entry(
            @"C:\game\DATAS\MESH.DPC",
            AnimationHash,
            32,
            AssetClass.Mesh);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => PoseScene.ResolveAnimation([mesh], mesh, AnimationHash));

        Assert.Contains("Animation_Z", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveAnimationReportsAnExplicitlySelectedUnavailableOccurrence()
    {
        AssetEntry unavailable = GameSessionTestData.Entry(
            @"C:\game\DATAS\ANIM.DPC",
            AnimationHash,
            32,
            AssetClass.Animation,
            bodyAvailable: false) with
        {
            BodyError = "COMMON.DPC is missing.",
        };
        AssetEntry available = GameSessionTestData.Entry(
            @"C:\game\DATAS\LOCALANIM.DPC",
            AnimationHash,
            32,
            AssetClass.Animation);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => PoseScene.ResolveAnimation(
                [unavailable, available], unavailable, AnimationHash));

        Assert.Contains("COMMON.DPC is missing.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveAnimationFallsBackOnlyWhenNoOccurrenceIsExplicitlySelected()
    {
        AssetEntry unavailable = GameSessionTestData.Entry(
            @"C:\game\DATAS\ANIM.DPC",
            AnimationHash,
            32,
            AssetClass.Animation,
            bodyAvailable: false) with
        {
            BodyError = "COMMON.DPC is missing.",
        };
        AssetEntry available = GameSessionTestData.Entry(
            @"C:\game\DATAS\LOCALANIM.DPC",
            AnimationHash,
            32,
            AssetClass.Animation);

        AssetEntry resolved = PoseScene.ResolveAnimation(
            [unavailable, available], null, AnimationHash);

        Assert.Same(available, resolved);
    }

    private static void CorruptLz4Payload(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        uint linkSize = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0x24));
        int payload = checked(SkeletonHead.HeaderSize + (int)linkSize + 1);
        Assert.True(payload + 8 < file.Length, "fixture has no LZ4 block to corrupt");
        file[payload + 8] ^= 0xFF;
        File.WriteAllBytes(path, file);
    }

    private static void CorruptMeshBodySize(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        Assert.True(file.Length > 0x2C, "fixture is too short to carry a mesh header");
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x28), 0);
        File.WriteAllBytes(path, file);
    }
}
