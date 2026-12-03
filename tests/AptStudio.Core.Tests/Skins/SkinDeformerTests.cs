// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;
using AptStudio.Core.Tests.Skeletons;

namespace AptStudio.Core.Tests.Skins;

public sealed class SkinDeformerTests
{
    [Fact]
    public void IdentityPoseKeepsBindPositions()
    {
        SkinDeformer deformer = Build(out MeshGeometry mesh);

        MeshGeometry result = deformer.Deform(null);

        Assert.Equal(new[] { 0, 1 }, deformer.Bones.Select(bone => bone.SkeletonBone));
        Assert.Equal(mesh.Positions.Length, result.Positions.Length);
        Assert.Equal(mesh.Indices, result.Indices);
        AssertVector(new Vector3(0.5f, 0f, 0f), result.Positions[0]);
        AssertVector(new Vector3(2f, 0f, 0f), result.Positions[1]);
    }

    [Fact]
    public void DeformResultDoesNotAliasTheSourceGeometry()
    {
        SkinDeformer deformer = Build(out MeshGeometry mesh);
        Vector3 sourcePosition = mesh.Positions[0];
        int sourceIndex = mesh.Indices[0];

        MeshGeometry result = deformer.Deform(null);
        result.Positions[0] = new Vector3(99, 99, 99);
        result.Indices[0] = 99;

        Assert.Equal(sourcePosition, mesh.Positions[0]);
        Assert.Equal(sourceIndex, mesh.Indices[0]);
    }

    [Fact]
    public void RotatesChildAroundItsOwnOrigin()
    {
        SkinDeformer deformer = Build(out _);
        Dictionary<int, Quaternion> rotations = new()
        {
            [1] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
        };

        MeshGeometry result = deformer.Deform(rotations);

        AssertVector(new Vector3(0.5f, 0f, 0f), result.Positions[0]);
        AssertVector(new Vector3(1f, 1f, 0f), result.Positions[1]);
    }

    [Fact]
    public void AbsoluteRotationReplacesTheBindLocalRotation()
    {
        SkinDeformer deformer = Build(out _);

        MeshGeometry result = deformer.DeformAbsolute(
        [
            Quaternion.Identity,
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
        ]);

        AssertVector(new Vector3(0.5f, 0f, 0f), result.Positions[0]);
        AssertVector(new Vector3(1f, 1f, 0f), result.Positions[1]);
    }

    [Fact]
    public void AbsoluteIdentityReplacesTheBindLocalRotation()
    {
        SkinDeformer deformer = BuildRotatedBind(out _);

        MeshGeometry result = deformer.DeformAbsolute([Quaternion.Identity]);

        AssertVector(new Vector3(1f, 0f, 0f), result.Positions[0]);
    }

    [Fact]
    public void RelativeIdentityKeepsTheBindLocalRotation()
    {
        SkinDeformer deformer = BuildRotatedBind(out _);

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = Quaternion.Identity,
        });

        AssertVector(new Vector3(0f, 1f, 0f), result.Positions[0]);
    }

    [Fact]
    public void AbsoluteMissingRotationKeepsTheBindLocalRotation()
    {
        SkinDeformer deformer = BuildRotatedBind(out _);

        AssertVector(new Vector3(0f, 1f, 0f), deformer.DeformAbsolute([]).Positions[0]);
        AssertVector(new Vector3(0f, 1f, 0f), deformer.DeformAbsolute(null).Positions[0]);
    }

    [Fact]
    public void AbsoluteTracksIdentityReplacesTheBindLocalRotation()
    {
        SkinDeformer deformer = BuildRotatedBind(out _);

        MeshGeometry result = deformer.DeformAbsoluteTracks([Quaternion.Identity]);

        AssertVector(new Vector3(1f, 0f, 0f), result.Positions[0]);
    }

    [Fact]
    public void AbsoluteTracksNullKeepsTheBindLocalRotation()
    {
        SkinDeformer deformer = BuildRotatedBind(out _);

        AssertVector(new Vector3(0f, 1f, 0f), deformer.DeformAbsoluteTracks([null]).Positions[0]);
        AssertVector(new Vector3(0f, 1f, 0f), deformer.DeformAbsoluteTracks(null).Positions[0]);
    }

    [Fact]
    public void AbsoluteIdentityKeepsUniformBindScale()
    {
        SkinDeformer deformer = BuildBind(
            Matrix4x4.CreateScale(2f),
            new Vector3(1f, 0f, 0f),
            out _);

        MeshGeometry result = deformer.DeformAbsolute([Quaternion.Identity]);

        AssertVector(new Vector3(1f, 0f, 0f), result.Positions[0]);
    }

    [Fact]
    public void AbsoluteIdentityKeepsNonUniformBindScale()
    {
        SkinDeformer deformer = BuildBind(
            Matrix4x4.CreateScale(2f, 3f, 4f),
            new Vector3(1f, 1f, 1f),
            out _);

        MeshGeometry result = deformer.DeformAbsolute([Quaternion.Identity]);

        AssertVector(new Vector3(1f, 1f, 1f), result.Positions[0]);
    }

    [Fact]
    public void AbsoluteIdentityRejectsShearedBind()
    {
        Matrix4x4 shear = Matrix4x4.Identity;
        shear.M12 = 0.5f;
        SkinDeformer deformer = BuildBind(shear, new Vector3(1f, 1f, 0f), out _);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.DeformAbsolute([Quaternion.Identity]));
        Assert.Contains("shear", error.Message);

        // The preview path uses the track-presence overload.
        Assert.Throws<InvalidDataException>(
            () => deformer.DeformAbsoluteTracks([Quaternion.Identity]));
    }

    [Fact]
    public void AbsoluteRotationPreservesScaledBindAndTranslation()
    {
        Matrix4x4 bind = Matrix4x4.CreateScale(2f, 3f, 4f)
            * Matrix4x4.CreateRotationZ(MathF.PI / 2f)
            * Matrix4x4.CreateTranslation(5f, 6f, 7f);
        Vector3 point = new(1f, 1f, 1f);
        SkinDeformer deformer = BuildBind(bind, point, out _);
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);

        MeshGeometry result = deformer.DeformAbsolute([rotation]);

        Assert.True(Matrix4x4.Invert(bind, out Matrix4x4 inverse));
        Matrix4x4 local = Matrix4x4.CreateScale(2f, 3f, 4f)
            * Matrix4x4.CreateFromQuaternion(rotation);
        local.M41 = 5f;
        local.M42 = 6f;
        local.M43 = 7f;
        Vector3 expected = Vector3.Transform(point, inverse * local);
        AssertVector(expected, result.Positions[0]);
    }

    [Fact]
    public void ComposeAbsoluteLocalUsesScaleRotationAndKeepsTranslation()
    {
        Matrix4x4 bind = Matrix4x4.CreateScale(2f, 3f, 4f)
            * Matrix4x4.CreateRotationZ(MathF.PI / 2f)
            * Matrix4x4.CreateTranslation(5f, 6f, 7f);
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);

        Matrix4x4 replaced = SkinDeformer.ComposeAbsoluteLocal(
            bind, rotation, 0xABCD, 0);

        Matrix4x4 expected = Matrix4x4.CreateScale(2f, 3f, 4f)
            * Matrix4x4.CreateFromQuaternion(rotation);
        expected.M41 = 5f;
        expected.M42 = 6f;
        expected.M43 = 7f;
        AssertMatrix(expected, replaced);
    }

    [Fact]
    public void ComposeAbsoluteLocalRejectsDegenerateScale()
    {
        Matrix4x4 local = Matrix4x4.Identity;
        local.M11 = 0f;

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.ComposeAbsoluteLocal(
                local, Quaternion.Identity, 0xABCD, 0));

        Assert.Contains("degenerate", error.Message);
    }

    [Fact]
    public void ComposeAbsoluteLocalRejectsReflectedBind()
    {
        Matrix4x4 local = Matrix4x4.CreateScale(-1f, 1f, 1f);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.ComposeAbsoluteLocal(
                local, Quaternion.Identity, 0xABCD, 0));

        Assert.Contains("proper scale and rotation", error.Message);
    }

    [Fact]
    public void MergesPartsWithIndexOffsets()
    {
        byte[] body = SkinTestData.BodyWithBones(
            [
                new TestPart(1, 12, 0xAA, Array.Empty<ulong>(), Rigid(0)),
                new TestPart(1, 12, 0xBB, Array.Empty<ulong>(), Rigid(1)),
            ],
            [(0x2000, 0), (0x2001, 1)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"),
            body,
            "test",
            _ => 1);
        SkeletonData skeleton = BuildSkeleton();
        Dictionary<ulong, MeshGeometry> meshes = new()
        {
            [0x1000] = Point(new Vector3(0.5f, 0f, 0f)),
            [0x1001] = Point(new Vector3(2f, 0f, 0f)),
        };

        SkinDeformer deformer = SkinDeformer.Create(
            skin, skeleton, hash => meshes.GetValueOrDefault(hash));
        MeshGeometry result = deformer.Deform(null);

        Assert.Equal(2, result.Positions.Length);
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 1 }, result.Indices);
    }

    [Fact]
    public void UsesPaletteSlotsNotArrayOrder()
    {
        byte[] body = SkinTestData.BodyWithBones(
            [new TestPart(2, 12, 0xAA, Array.Empty<ulong>(), Rigid(5, 2))],
            [(0x2000, 5), (0x2001, 2)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 2);
        MeshGeometry mesh = new(
            [new Vector3(0.5f, 0f, 0f), new Vector3(2f, 0f, 0f)],
            [0, 1, 0],
            new Vector3(0.5f, 0f, 0f),
            new Vector3(2f, 0f, 0f));
        SkinDeformer deformer = SkinDeformer.Create(skin, BuildSkeleton(), _ => mesh);

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [1] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
        });

        AssertVector(new Vector3(0.5f, 0f, 0f), result.Positions[0]);
        AssertVector(new Vector3(1f, 1f, 0f), result.Positions[1]);
    }

    [Fact]
    public void PropagatesRootRotationToGrandchild()
    {
        byte[] body = SkinTestData.BodyWithBones(
            [new TestPart(1, 12, 0xAA, Array.Empty<ulong>(), Rigid(2))],
            [(0x2000, 0), (0x2001, 1), (0x2002, 2)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 1);
        byte[] skeletonBody = SkeletonTestData.Body(
            new TestBone(0x2000),
            new TestBone(0x2001, Parent: 0, X: 1f),
            new TestBone(0x2002, Parent: 1, X: 2f));
        SkeletonData skeleton = SkeletonData.Parse(
            SkeletonHead.Parse(SkeletonTestData.Header(), "test"),
            skeletonBody,
            "test");
        MeshGeometry mesh = Point(new Vector3(3f, 0f, 0f));
        SkinDeformer deformer = SkinDeformer.Create(skin, skeleton, _ => mesh);

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
        });

        AssertVector(new Vector3(0f, 3f, 0f), result.Positions[0]);
    }

    [Fact]
    public void BlendsFourInfluenceWeights()
    {
        byte[] weights = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(weights, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(weights.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(weights.AsSpan(8), 0x8000);
        BinaryPrimitives.WriteUInt16LittleEndian(weights.AsSpan(10), 0x8000);
        byte[] body = SkinTestData.BodyWithBones(
            [new TestPart(1, 16, 0xAA, Array.Empty<ulong>(), weights)],
            [(0x2000, 0), (0x2001, 1)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 1);
        MeshGeometry mesh = Point(new Vector3(2f, 0f, 0f));
        SkinDeformer deformer = SkinDeformer.Create(skin, BuildSkeleton(), _ => mesh);

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [1] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
        });

        AssertVector(new Vector3(1.5f, 0.5f, 0f), result.Positions[0]);
    }

    [Fact]
    public void DeformRejectsPositiveWeightOnSlotOutsidePalette()
    {
        byte[] weights = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(weights, 99);
        BinaryPrimitives.WriteUInt16LittleEndian(weights.AsSpan(8), 0x8000);
        byte[] body = SkinTestData.BodyWithBones(
            [new TestPart(1, 16, 0xAA, Array.Empty<ulong>(), weights)],
            [(0x2000, 0)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 1);
        SkinDeformer deformer = SkinDeformer.Create(
            skin, BuildSkeleton(), _ => Point(new Vector3(1f, 0f, 0f)));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(null));

        Assert.Contains("part 0", error.Message);
        Assert.Contains("vertex 0", error.Message);
        Assert.Contains("slot 99", error.Message);
        Assert.Contains("palette", error.Message);
    }

    [Fact]
    public void DeformRejectsPositiveWeightOnUnboundSkeletonBone()
    {
        byte[] weights = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(weights.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(weights.AsSpan(10), 0x8000);
        byte[] body = SkinTestData.BodyWithBones(
            [new TestPart(1, 16, 0xAA, Array.Empty<ulong>(), weights)],
            [(0x2000, 0), (0x2002, 1)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 1);
        SkinDeformer deformer = SkinDeformer.Create(
            skin, BuildSkeleton(), _ => Point(new Vector3(1f, 0f, 0f)));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(null));

        Assert.Contains("slot 1", error.Message);
        Assert.Contains("not bound", error.Message);
        Assert.Contains("skeleton 0x", error.Message);
    }

    [Fact]
    public void DeformAllowsZeroWeightOnUnusedSlot()
    {
        byte[] weights = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(weights, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(weights.AsSpan(2), 99);
        BinaryPrimitives.WriteUInt16LittleEndian(weights.AsSpan(8), 0xFFFF);
        byte[] body = SkinTestData.BodyWithBones(
            [new TestPart(1, 16, 0xAA, Array.Empty<ulong>(), weights)],
            [(0x2000, 0)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(1), "test"), body, "test", _ => 1);
        SkinDeformer deformer = SkinDeformer.Create(
            skin, BuildSkeleton(), _ => Point(new Vector3(1f, 0f, 0f)));

        MeshGeometry result = deformer.Deform(null);

        AssertVector(new Vector3(1f, 0f, 0f), result.Positions[0]);
    }

    [Theory]
    [InlineData((long)int.MaxValue + 1, 0L)]
    [InlineData(0L, (long)int.MaxValue + 1)]
    public void AggregateGeometryCountsRejectIntOverflow(
        long vertexCount,
        long indexCount)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.ValidateAggregateCounts(
                vertexCount, indexCount, 0xABCD));

        Assert.Contains("aggregate geometry", error.Message);
        Assert.Contains("2147483648", error.Message);
    }

    [Fact]
    public void AggregateGeometryCountsAcceptIntMaximum()
    {
        SkinDeformer.ValidateAggregateCounts(
            int.MaxValue, int.MaxValue, 0xABCD);
    }

    [Fact]
    public void RejectsSkinWithoutGeometry()
    {
        SkinData skin = BuildSkin(out _);
        SkeletonData skeleton = BuildSkeleton();

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.Create(skin, skeleton, _ => null));
        Assert.Contains("no decodable geometry", error.Message);
    }

    [Theory]
    [InlineData(1e13f)]
    [InlineData(1.8e19f)]
    public void CreateRejectsNonFiniteInverseForFiniteBindScale(float scale)
    {
        (SkinData skin, SkeletonData skeleton, MeshGeometry mesh) = BuildBindInputs(
            Matrix4x4.CreateScale(scale),
            new Vector3(1f, 0f, 0f));

        // The parser accepts the finite, affine bind; only the inverse fails.
        Assert.Single(skeleton.Bones);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.Create(skin, skeleton, _ => mesh));
        Assert.True(
            error.Message.Contains("finite", StringComparison.Ordinal)
            || error.Message.Contains("invertible", StringComparison.Ordinal),
            error.Message);
    }

    [Fact]
    public void CreateRejectsNonFiniteBindMatrix()
    {
        Matrix4x4 bind = Matrix4x4.Identity;
        bind.M22 = float.NaN;
        SkeletonData skeleton = BuildStandaloneSkeleton((0x2000, -1, bind));
        SkinData skin = BuildSkin(out MeshGeometry mesh);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.Create(skin, skeleton, _ => mesh));
        Assert.Contains("non-finite", error.Message);
    }

    [Fact]
    public void CreateRejectsNonAffineBindMatrix()
    {
        Matrix4x4 bind = Matrix4x4.Identity;
        bind.M44 = 2f;
        SkeletonData skeleton = BuildStandaloneSkeleton((0x2000, -1, bind));
        SkinData skin = BuildSkin(out MeshGeometry mesh);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.Create(skin, skeleton, _ => mesh));
        Assert.Contains("affine", error.Message);
    }

    [Fact]
    public void CreateRejectsZeroScaleBind()
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BuildBind(
                Matrix4x4.CreateScale(0f),
                new Vector3(1f, 0f, 0f),
                out _));

        Assert.True(
            error.Message.Contains("invertible", StringComparison.Ordinal)
            || error.Message.Contains("finite", StringComparison.Ordinal),
            error.Message);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void DeformRejectsNonFiniteQuaternion(float value)
    {
        SkinDeformer deformer = Build(out _);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(new Dictionary<int, Quaternion>
            {
                [0] = new Quaternion(value, 0f, 0f, 1f),
            }));

        Assert.Contains("bone 0", error.Message);
        Assert.Contains("not finite", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void DeformRejectsNonUnitQuaternion(int kind)
    {
        Quaternion rotation = kind switch
        {
            0 => Quaternion.Zero,
            1 => new Quaternion(2f, 0f, 0f, 0f),
            _ => Quaternion.CreateFromAxisAngle(new Vector3(0.3f, 0.5f, 0.7f), 1.234f),
        };
        Assert.True(
            MathF.Abs(rotation.LengthSquared() - 1f) > 1e-3f,
            $"fixture squared length {rotation.LengthSquared()} is inside tolerance");
        SkinDeformer deformer = Build(out _);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(new Dictionary<int, Quaternion>
            {
                [0] = rotation,
            }));

        Assert.Contains("length squared", error.Message);
    }

    [Fact]
    public void DeformAcceptsQuaternionWithinLengthTolerance()
    {
        SkinDeformer deformer = Build(out _);
        float scale = MathF.Sqrt(1.0005f);
        Quaternion unit = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        Quaternion rotation = new(
            unit.X * scale,
            unit.Y * scale,
            unit.Z * scale,
            unit.W * scale);
        Assert.True(
            MathF.Abs(rotation.LengthSquared() - 1f) <= 1e-3f,
            $"fixture squared length {rotation.LengthSquared()} is outside tolerance");

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = rotation,
        });

        Assert.All(result.Positions, AssertFinite);
    }

    [Fact]
    public void DeformRejectsQuaternionOutsideLengthTolerance()
    {
        SkinDeformer deformer = Build(out _);
        float scale = MathF.Sqrt(1.002f);
        Quaternion unit = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        Quaternion rotation = new(
            unit.X * scale,
            unit.Y * scale,
            unit.Z * scale,
            unit.W * scale);
        Assert.True(
            MathF.Abs(rotation.LengthSquared() - 1f) > 1e-3f,
            $"fixture squared length {rotation.LengthSquared()} is inside tolerance");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(new Dictionary<int, Quaternion>
            {
                [0] = rotation,
            }));

        Assert.Contains("length squared", error.Message);
    }

    [Fact]
    public void DeformRejectsNonFiniteWorldProduct()
    {
        Matrix4x4 rootBind = Matrix4x4.CreateTranslation(3e38f, 0f, 0f);
        Matrix4x4 childBind = Matrix4x4.Identity;
        SkeletonData skeleton = ParseSkeleton(
            SkeletonTestData.BodyWithBindMatrices(
                (0x2000, -1, rootBind),
                (0x2001, 0, childBind)));
        Assert.True(Matrix4x4.Invert(rootBind, out Matrix4x4 rootInverse));
        Matrix4x4 local = childBind * rootInverse;
        Assert.True(IsFiniteMatrix(local), $"fixture local is not finite: {local}");
        Quaternion rootRotation = Quaternion.CreateFromAxisAngle(
            Vector3.UnitZ, MathF.PI);
        Matrix4x4 rootWorld = Matrix4x4.CreateFromQuaternion(rootRotation) * rootBind;
        Assert.True(IsFiniteMatrix(rootWorld), $"fixture root world is not finite: {rootWorld}");
        Assert.False(
            IsFiniteMatrix(local * rootWorld),
            $"fixture child world is finite: {local * rootWorld}");
        SkinDeformer deformer = CreateForMesh(
            skeleton, 0x2001, [new Vector3(1f, 0f, 0f)], out _);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(new Dictionary<int, Quaternion>
            {
                [0] = rootRotation,
            }));

        Assert.Contains("world", error.Message);
        Assert.Contains("not finite", error.Message);
    }

    [Fact]
    public void DeformRejectsNonFiniteSkinnedPosition()
    {
        SkinDeformer deformer = BuildBind(
            Matrix4x4.Identity,
            new Vector3(3e38f, 3e38f, 0f),
            out _);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(new Dictionary<int, Quaternion>
            {
                [0] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4f),
            }));

        Assert.Contains("part 0", error.Message);
        Assert.Contains("vertex 0", error.Message);
        Assert.Contains("not finite", error.Message);
    }

    [Fact]
    public void DeformAllowsExtremeFinitePosition()
    {
        SkinDeformer deformer = BuildBind(
            Matrix4x4.Identity,
            new Vector3(1e30f, 0f, 0f),
            out _);

        MeshGeometry result = deformer.Deform(null);

        Assert.Equal(new Vector3(1e30f, 0f, 0f), result.Positions[0]);
    }

    [Fact]
    public void ComposeAbsoluteLocalAcceptsLargeFiniteScaleLength()
    {
        Matrix4x4 local = Matrix4x4.Identity;
        local.M11 = 1.9e19f;
        Assert.True(float.IsFinite(local.M11));
        // The old float Vector3.Length() overflowed here; the double length is
        // a normal single-precision value and must not be rejected.
        Assert.True(float.IsPositiveInfinity(new Vector3(local.M11, 0f, 0f).Length()));

        Matrix4x4 replaced = SkinDeformer.ComposeAbsoluteLocal(
            local, Quaternion.Identity, 0xABCD, 0);

        Assert.Equal(local.M11, replaced.M11);
        Assert.True(IsFiniteMatrix(replaced));
    }

    [Fact]
    public void ComposeAbsoluteLocalRejectsSubnormalScaleLength()
    {
        Matrix4x4 local = Matrix4x4.Identity;
        local.M11 = 1e-40f;
        Assert.True(float.IsFinite(local.M11));
        Assert.True(local.M11 > 0f && !float.IsNormal(local.M11));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.ComposeAbsoluteLocal(
                local, Quaternion.Identity, 0xABCD, 0));

        Assert.Contains("scale", error.Message);
        Assert.Contains("single-precision", error.Message);
    }

    [Fact]
    public void ComposeAbsoluteLocalRejectsAboveRangeScaleLength()
    {
        Matrix4x4 local = Matrix4x4.Identity;
        local.M11 = 3e38f;
        local.M12 = 3e38f;
        Assert.True(float.IsFinite(local.M11) && float.IsFinite(local.M12));
        Assert.True(float.IsPositiveInfinity(new Vector3(local.M11, local.M12, 0f).Length()));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.ComposeAbsoluteLocal(
                local, Quaternion.Identity, 0xABCD, 0));

        Assert.Contains("scale", error.Message);
        Assert.Contains("single-precision", error.Message);
    }

    [Fact]
    public void DeformPreservesRigidDistances()
    {
        Vector3[] points = [new Vector3(1f, 0f, 0f), new Vector3(2f, 2f, 0f)];
        SkinDeformer deformer = CreateForMesh(
            BuildStandaloneSkeleton((0x2000, -1, Matrix4x4.Identity)),
            0x2000,
            points,
            out _);
        float before = Vector3.Distance(points[0], points[1]);
        AssertClose(MathF.Sqrt(5f), before);

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
        });

        AssertClose(before, Vector3.Distance(result.Positions[0], result.Positions[1]));
    }

    [Fact]
    public void DeformInverseTransformRoundTrip()
    {
        Vector3 source = new(1f, 2f, 3f);
        SkinDeformer deformer = BuildBind(Matrix4x4.Identity, source, out _);
        Quaternion rotation = Quaternion.CreateFromAxisAngle(
            Vector3.Normalize(new Vector3(0.3f, 0.5f, 0.7f)),
            1.234f);

        Vector3 posed = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = rotation,
        }).Positions[0];
        Vector3 restored = Vector3.Transform(
            posed,
            Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(rotation)));

        AssertVector(source, restored);
    }

    [Fact]
    public void RelativeRotationIsConjugatedByNonIdentityBindRotation()
    {
        Matrix4x4 bind = Matrix4x4.CreateScale(2f, 3f, 4f)
            * Matrix4x4.CreateRotationZ(MathF.PI / 2f)
            * Matrix4x4.CreateTranslation(5f, 6f, 7f);
        Vector3 source = new(1f, 2f, 3f);
        SkinDeformer deformer = BuildBind(bind, source, out _);
        Quaternion rotation = Quaternion.CreateFromAxisAngle(
            Vector3.Normalize(new Vector3(0.3f, 0.5f, 0.7f)),
            1.234f);

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = rotation,
        });

        // Independent reference computed outside the deformer from
        // bind^-1 * R * bind in row-vector order. With an identity bind rotation
        // the conjugation vanishes and this value would equal a plain world
        // rotation, which is exactly the vacuous case the old tests covered.
        Vector3 expected = new(7.863194f, 1.40181f, 10.04911f);
        AssertClose(expected.X, result.Positions[0].X, 1e-4f);
        AssertClose(expected.Y, result.Positions[0].Y, 1e-4f);
        AssertClose(expected.Z, result.Positions[0].Z, 1e-4f);

        // A model that ignores the bind rotation rotates about the world origin.
        Vector3 worldRotationOnly = new(1.256865f, 1.825072f, 3.014864f);
        Assert.True(
            Vector3.Distance(worldRotationOnly, result.Positions[0]) > 1f,
            $"bind rotation was not applied: {result.Positions[0]}");
    }

    [Fact]
    public void RelativeRotationKeepsTheBoneOriginUnderNonIdentityBindRotation()
    {
        Matrix4x4 bind = Matrix4x4.CreateScale(2f, 3f, 4f)
            * Matrix4x4.CreateRotationZ(MathF.PI / 2f)
            * Matrix4x4.CreateTranslation(5f, 6f, 7f);
        Vector3 origin = new(bind.M41, bind.M42, bind.M43);
        SkinDeformer deformer = BuildBind(bind, origin, out _);
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.75f);

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = rotation,
        });

        AssertVector(origin, result.Positions[0]);

        // bind^-1 * R without re-applying bind moves the origin, so the fixed
        // origin is a direct check that both sides of the conjugation ran.
        Assert.True(Matrix4x4.Invert(bind, out Matrix4x4 inverse));
        Vector3 halfConjugated = Vector3.Transform(
            origin, inverse * Matrix4x4.CreateFromQuaternion(rotation));
        Assert.True(
            Vector3.Distance(halfConjugated, origin) > 1f,
            $"the oracle cannot distinguish a missing bind rotation: {halfConjugated}");
    }

    [Fact]
    public void RelativeRotationOnChildUsesTheParentBindConjugation()
    {
        Matrix4x4 rootBind = Matrix4x4.CreateRotationZ(MathF.PI / 2f);
        Matrix4x4 childLocal = Matrix4x4.CreateScale(2f, 3f, 4f)
            * Matrix4x4.CreateTranslation(5f, 6f, 7f);
        Matrix4x4 childBind = childLocal * rootBind;
        SkeletonData skeleton = ParseSkeleton(
            SkeletonTestData.BodyWithBindMatrices(
                (0x2000, -1, rootBind),
                (0x2001, 0, childBind)));
        byte[] skinBody = SkinTestData.BodyWithBones(
            [new TestPart(1, 12, 0xAA, Array.Empty<ulong>(), SkinTestData.Rigid(1, 0))],
            [(0x2001, 0)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(0x5678), "test"),
            skinBody,
            "test",
            _ => 1);
        Vector3 source = new(1f, 2f, 3f);
        MeshGeometry mesh = Point(source);
        SkinDeformer deformer = SkinDeformer.Create(skin, skeleton, _ => mesh);

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = new Quaternion(0.5f, 0.5f, 0.5f, 0.5f),
        });

        // Independent reference: p * B1^-1 * (L1 * R * B0). The child local
        // cancels, leaving p * B0^-1 * R * B0 = (-2, 3, -1).
        AssertClose(-2f, result.Positions[0].X, 1e-4f);
        AssertClose(3f, result.Positions[0].Y, 1e-4f);
        AssertClose(-1f, result.Positions[0].Z, 1e-4f);
        Assert.True(
            Vector3.Distance(source, result.Positions[0]) > 1f,
            $"parent bind rotation was not applied: {result.Positions[0]}");
    }

    [Fact]
    public void AbsoluteIdentityReplacesARotatedScaledTranslatedBindRotation()
    {
        Matrix4x4 bind = Matrix4x4.CreateScale(2f, 3f, 4f)
            * Matrix4x4.CreateRotationZ(MathF.PI / 2f)
            * Matrix4x4.CreateTranslation(5f, 6f, 7f);
        Vector3 source = new(1f, 2f, 3f);
        SkinDeformer deformer = BuildBind(bind, source, out _);

        MeshGeometry result = deformer.DeformAbsolute([Quaternion.Identity]);

        // ComposeAbsoluteLocal replaces the bind rotation with identity while
        // keeping scale and translation: p * B^-1 * (S * T) = (1, 10, 3).
        AssertClose(1f, result.Positions[0].X, 1e-4f);
        AssertClose(10f, result.Positions[0].Y, 1e-4f);
        AssertClose(3f, result.Positions[0].Z, 1e-4f);
    }

    [Fact]
    public void DeformKeepsBindPoseWithNonUniformScale()
    {
        Vector3 source = new(1f, 2f, 3f);
        SkinDeformer deformer = BuildBind(
            Matrix4x4.CreateScale(2f, 3f, 4f),
            source,
            out _);

        MeshGeometry result = deformer.Deform(null);

        AssertVector(source, result.Positions[0]);
    }

    [Fact]
    public void DeformDeepChainPropagatesRootRotation()
    {
        const int depth = 1024;
        TestBone[] bones = new TestBone[depth];
        for (int index = 0; index < bones.Length; index++)
        {
            bones[index] = new TestBone(
                0x1000 + (ulong)index,
                index == 0 ? -1 : index - 1,
                X: index);
        }

        SkeletonData skeleton = ParseSkeleton(SkeletonTestData.Body(bones));
        SkinDeformer deformer = CreateForMesh(
            skeleton,
            0x1000 + (ulong)(depth - 1),
            [new Vector3(depth, 0f, 0f)],
            out _);

        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
        });

        Vector3 expected = new(0f, depth, 0f);
        Assert.True(
            Vector3.Distance(expected, result.Positions[0]) < 1e-3f,
            $"expected {expected}, got {result.Positions[0]}");
    }

    [Fact]
    public void DeformThrowsForConstructedParentCycle()
    {
        SkeletonData skeleton = BuildStandaloneSkeleton(
            (0x2000, 1, Matrix4x4.Identity),
            (0x2001, 0, Matrix4x4.Identity));
        SkinDeformer deformer = CreateForMesh(
            skeleton, 0x2000, [new Vector3(1f, 0f, 0f)], out _);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(null));

        Assert.Contains("parent cycle", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CreateRejectsInvalidBindInverseAtScale(int scaleCase)
    {
        Matrix4x4 dependent = new(
            0.1f, 0.2f, 0.3f, 0f,
            0.4f, 0.5f, 0.6f, 0f,
            0.7f, 0.8f, 0.9f, 0f,
            0f, 0f, 0f, 1f);
        Assert.True(MathF.Abs(dependent.GetDeterminant()) < 1e-6f);
        Matrix4x4 bind = scaleCase switch
        {
            1 => ScaleRows(dependent, 1e10f, 1e10f, 1e10f),
            2 => ScaleRows(dependent, 1e19f, 1e10f, 1e10f),
            _ => dependent,
        };
        (SkinData skin, SkeletonData skeleton, MeshGeometry mesh) = BuildBindInputs(
            bind,
            new Vector3(1f, 0f, 0f));
        Assert.True(Matrix4x4.Invert(bind, out Matrix4x4 inverse));
        Assert.True(IsFiniteMatrix(inverse));
        Matrix4x4 forward = bind * inverse;
        Matrix4x4 reverse = inverse * bind;
        Assert.True(IsFiniteMatrix(forward) && IsFiniteMatrix(reverse));
        Assert.True(
            MaxIdentityResidual(forward) > 1e-3f
            || MaxIdentityResidual(reverse) > 1e-3f,
            "fixture inverse products are too close to identity");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.Create(skin, skeleton, _ => mesh));

        Assert.Contains("proper inverse", error.Message);
    }

    [Fact]
    public void CreateRejectsNonUniformScaleTranslationDistortion()
    {
        Matrix4x4 bind = Matrix4x4.CreateScale(1e-30f, 1e10f, 1e10f)
            * Matrix4x4.CreateTranslation(1e6f, 0f, 0f);
        (SkinData skin, SkeletonData skeleton, MeshGeometry mesh) = BuildBindInputs(
            bind,
            new Vector3(1f, 2f, 3f));
        Assert.True(Matrix4x4.Invert(bind, out Matrix4x4 inverse));
        Assert.True(IsFiniteMatrix(inverse));
        Assert.True(MaxIdentityResidual(bind * inverse) <= 1e-3f);
        Assert.True(MaxIdentityResidual(inverse * bind) > 1e-3f);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.Create(skin, skeleton, _ => mesh));

        Assert.Contains("proper inverse", error.Message);
    }

    [Fact]
    public void CreateRejectsAllZeroInverse()
    {
        Matrix4x4 bind = new(
            6.9795e12f, 0f, 0f, 0f,
            0f, 6.9795e12f, 0f, 0f,
            0f, 0f, 6.9795e12f, 0f,
            0f, 0f, 0f, 1.0009f);
        (SkinData skin, SkeletonData skeleton, MeshGeometry mesh) = BuildBindInputs(
            bind,
            new Vector3(1f, 0f, 0f));
        Assert.True(Matrix4x4.Invert(bind, out Matrix4x4 inverse));
        Assert.True(IsFiniteMatrix(inverse));
        Assert.True(IsZeroMatrix(inverse));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinDeformer.Create(skin, skeleton, _ => mesh));

        Assert.Contains("proper inverse", error.Message);
    }

    [Fact]
    public void CreateAcceptsValidExtremeScaleBind()
    {
        Matrix4x4 bind = Matrix4x4.CreateScale(1e19f, 1e19f, 1f);
        (SkinData skin, SkeletonData skeleton, MeshGeometry mesh) = BuildBindInputs(
            bind,
            new Vector3(1f, 0f, 0f));
        AssertProperInverse(bind);

        SkinDeformer deformer = SkinDeformer.Create(skin, skeleton, _ => mesh);
        MeshGeometry result = deformer.Deform(null);

        AssertVector(new Vector3(1f, 0f, 0f), result.Positions[0]);
    }

    [Fact]
    public void DeformAbsoluteAcceptsUnderflowingFiniteScaleLength()
    {
        Matrix4x4 bind = Matrix4x4.CreateScale(1e-30f, 1e10f, 1e10f);
        (SkinData skin, SkeletonData skeleton, MeshGeometry mesh) = BuildBindInputs(
            bind,
            new Vector3(1f, 2f, 3f));
        AssertProperInverse(bind);

        SkinDeformer deformer = SkinDeformer.Create(skin, skeleton, _ => mesh);
        MeshGeometry result = deformer.DeformAbsolute([Quaternion.Identity]);

        AssertVector(new Vector3(1f, 2f, 3f), result.Positions[0]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-2)]
    public void DeformRejectsOutOfRangeConstructedParent(int parent)
    {
        SkeletonData skeleton = BuildStandaloneSkeleton(
            (0x2000, parent, Matrix4x4.Identity));
        SkinDeformer deformer = CreateForMesh(
            skeleton, 0x2000, [new Vector3(1f, 0f, 0f)], out _);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(null));

        Assert.Contains("parent", error.Message);
        Assert.Contains("out of range", error.Message);
        Assert.Contains("bone 0", error.Message);
    }

    [Fact]
    public void DeformAcceptsQuaternionAtLowerLengthBoundary() =>
        AssertLengthBoundaryAccepted(0.999f, "lower");

    [Fact]
    public void DeformAcceptsQuaternionAtUpperLengthBoundary()
    {
        // The float literal 1.001f rounds to 1.0010000467, just outside the
        // exact 1e-3 margin; use the largest float inside the boundary.
        AssertLengthBoundaryAccepted(MathF.BitDecrement(1.001f), "upper");
    }

    [Fact]
    public void DeformRejectsNonFiniteSkinMatrixIsolatedFromWorld()
    {
        Matrix4x4 bind = Matrix4x4.CreateTranslation(3e38f, 3e38f, 3e38f);
        Quaternion rotation = Quaternion.CreateFromAxisAngle(
            Vector3.UnitZ, MathF.PI / 4f);
        Assert.True(Matrix4x4.Invert(bind, out Matrix4x4 inverse));
        Matrix4x4 world = Matrix4x4.CreateFromQuaternion(rotation) * bind;
        Assert.True(IsFiniteMatrix(world), $"fixture world is not finite: {world}");
        Assert.False(IsFiniteMatrix(inverse * world), "fixture skin matrix is finite");
        (SkinData skin, SkeletonData skeleton, MeshGeometry mesh) = BuildBindInputs(
            bind,
            new Vector3(1f, 0f, 0f));
        SkinDeformer deformer = SkinDeformer.Create(skin, skeleton, _ => mesh);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => deformer.Deform(new Dictionary<int, Quaternion>
            {
                [0] = rotation,
            }));

        Assert.Contains("skin matrix", error.Message);
    }

    private static void AssertLengthBoundaryAccepted(float squaredLength, string boundary)
    {
        const float half = 0.5f;
        float x = MathF.Sqrt(squaredLength - half * half);
        Quaternion rotation = new(x, 0f, 0f, half);
        float actual = rotation.LengthSquared();
        Assert.True(
            MathF.Abs(actual - 1f) > 5e-4f,
            $"{boundary} fixture squared length {actual} is too close to unit");
        Assert.True(
            MathF.Abs(actual - 1f) <= 1e-3f,
            $"{boundary} fixture squared length {actual} is outside tolerance");

        SkinDeformer deformer = BuildBind(
            Matrix4x4.Identity,
            new Vector3(0f, 1f, 0f),
            out _);
        MeshGeometry result = deformer.Deform(new Dictionary<int, Quaternion>
        {
            [0] = rotation,
        });
        Vector3 position = result.Positions[0];
        AssertFinite(position);
        // Quadratic form for q=(x,0,0,w) applied to (0,1,0):
        // |Mv|^2 = 1 + 4*x^2*(s^2 - 1). A normalizing implementation would
        // return length 1 here and fail the expected-deviation assertion.
        float expected = MathF.Sqrt(1f + 4f * x * x * (actual - 1f));
        Assert.True(
            MathF.Abs(expected - 1f) > 5e-4f,
            $"{boundary} expected length {expected} is too close to unit");
        Assert.True(
            MathF.Abs(position.Length() - expected) <= 1e-4f,
            $"{boundary} expected length {expected}, got {position.Length()}");
    }

    private static (SkinData Skin, SkeletonData Skeleton, MeshGeometry Mesh) BuildBindInputs(
        Matrix4x4 bind,
        Vector3 point)
    {
        byte[] body = SkinTestData.BodyWithBones(
            [new TestPart(1, 12, 0xAA, Array.Empty<ulong>(), Rigid(0))],
            [(0x2000, 0)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(0x5678), "test"),
            body,
            "test",
            _ => 1);
        byte[] skeletonBody = SkeletonTestData.Body(new TestBone(0x2000));
        WriteBindMatrix(skeletonBody, bind);
        return (skin, ParseSkeleton(skeletonBody), Point(point));
    }

    private static SkinDeformer CreateForMesh(
        SkeletonData skeleton,
        ulong skinBone,
        Vector3[] positions,
        out MeshGeometry mesh)
    {
        byte[] body = SkinTestData.BodyWithBones(
            [
                new TestPart(
                    positions.Length,
                    12,
                    0xAA,
                    Array.Empty<ulong>(),
                    SkinTestData.Rigid(positions.Length, 0)),
            ],
            [(skinBone, 0)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(0x5678), "test"),
            body,
            "test",
            _ => positions.Length);
        mesh = new MeshGeometry(positions, [0, 0, 0], positions[0], positions[^1]);
        MeshGeometry geometry = mesh;
        return SkinDeformer.Create(skin, skeleton, _ => geometry);
    }

    private static SkeletonData ParseSkeleton(byte[] body) =>
        SkeletonData.Parse(
            SkeletonHead.Parse(SkeletonTestData.Header(), "test"),
            body,
            "test");

    private static SkeletonData BuildStandaloneSkeleton(
        params (ulong Name, int Parent, Matrix4x4 Bind)[] bones)
    {
        SkeletonBone[] records = new SkeletonBone[bones.Length];
        for (int index = 0; index < records.Length; index++)
        {
            records[index] = new SkeletonBone(
                bones[index].Name,
                SkeletonTestData.Name,
                bones[index].Parent,
                -1,
                bones[index].Bind);
        }

        return new SkeletonData(
            SkeletonHead.Parse(SkeletonTestData.Header(), "test"),
            records,
            0,
            0);
    }

    private static bool IsFiniteMatrix(Matrix4x4 matrix) =>
        float.IsFinite(matrix.M11) && float.IsFinite(matrix.M12)
        && float.IsFinite(matrix.M13) && float.IsFinite(matrix.M14)
        && float.IsFinite(matrix.M21) && float.IsFinite(matrix.M22)
        && float.IsFinite(matrix.M23) && float.IsFinite(matrix.M24)
        && float.IsFinite(matrix.M31) && float.IsFinite(matrix.M32)
        && float.IsFinite(matrix.M33) && float.IsFinite(matrix.M34)
        && float.IsFinite(matrix.M41) && float.IsFinite(matrix.M42)
        && float.IsFinite(matrix.M43) && float.IsFinite(matrix.M44);

    private static bool IsZeroMatrix(Matrix4x4 matrix) =>
        matrix.M11 == 0f && matrix.M12 == 0f && matrix.M13 == 0f && matrix.M14 == 0f
        && matrix.M21 == 0f && matrix.M22 == 0f && matrix.M23 == 0f && matrix.M24 == 0f
        && matrix.M31 == 0f && matrix.M32 == 0f && matrix.M33 == 0f && matrix.M34 == 0f
        && matrix.M41 == 0f && matrix.M42 == 0f && matrix.M43 == 0f && matrix.M44 == 0f;

    private static float MaxIdentityResidual(Matrix4x4 matrix)
    {
        float max = 0f;
        max = MathF.Max(max, MathF.Abs(matrix.M11 - 1f));
        max = MathF.Max(max, MathF.Abs(matrix.M12));
        max = MathF.Max(max, MathF.Abs(matrix.M13));
        max = MathF.Max(max, MathF.Abs(matrix.M14));
        max = MathF.Max(max, MathF.Abs(matrix.M21));
        max = MathF.Max(max, MathF.Abs(matrix.M22 - 1f));
        max = MathF.Max(max, MathF.Abs(matrix.M23));
        max = MathF.Max(max, MathF.Abs(matrix.M24));
        max = MathF.Max(max, MathF.Abs(matrix.M31));
        max = MathF.Max(max, MathF.Abs(matrix.M32));
        max = MathF.Max(max, MathF.Abs(matrix.M33 - 1f));
        max = MathF.Max(max, MathF.Abs(matrix.M34));
        max = MathF.Max(max, MathF.Abs(matrix.M41));
        max = MathF.Max(max, MathF.Abs(matrix.M42));
        max = MathF.Max(max, MathF.Abs(matrix.M43));
        max = MathF.Max(max, MathF.Abs(matrix.M44 - 1f));
        return max;
    }

    private static Matrix4x4 AssertProperInverse(Matrix4x4 bind)
    {
        Assert.True(Matrix4x4.Invert(bind, out Matrix4x4 inverse));
        Assert.True(IsFiniteMatrix(inverse));
        Assert.False(IsZeroMatrix(inverse));
        Matrix4x4 forward = bind * inverse;
        Matrix4x4 reverse = inverse * bind;
        Assert.True(IsFiniteMatrix(forward) && IsFiniteMatrix(reverse));
        Assert.True(
            MaxIdentityResidual(forward) <= 1e-3f,
            $"forward residual {MaxIdentityResidual(forward)}");
        Assert.True(
            MaxIdentityResidual(reverse) <= 1e-3f,
            $"reverse residual {MaxIdentityResidual(reverse)}");
        return inverse;
    }

    private static Matrix4x4 ScaleRows(Matrix4x4 matrix, float x, float y, float z) =>
        new(
            matrix.M11 * x, matrix.M12 * x, matrix.M13 * x, matrix.M14 * x,
            matrix.M21 * y, matrix.M22 * y, matrix.M23 * y, matrix.M24 * y,
            matrix.M31 * z, matrix.M32 * z, matrix.M33 * z, matrix.M34 * z,
            matrix.M41, matrix.M42, matrix.M43, matrix.M44);

    private static void AssertFinite(Vector3 value) =>
        Assert.True(
            float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z),
            $"expected a finite position, got {value}");

    private static SkinDeformer Build(out MeshGeometry mesh)
    {
        SkinData skin = BuildSkin(out MeshGeometry geometry);
        SkeletonData skeleton = BuildSkeleton();
        mesh = geometry;
        return SkinDeformer.Create(skin, skeleton, _ => geometry);
    }

    private static SkinData BuildSkin(out MeshGeometry mesh)
    {
        byte[] body = SkinTestData.BodyWithBones(
            [new TestPart(2, 12, 0xAA, Array.Empty<ulong>(), Rigid(0, 1))],
            [(0x2000, 0), (0x2001, 1)]);
        mesh = new MeshGeometry(
            [new Vector3(0.5f, 0f, 0f), new Vector3(2f, 0f, 0f)],
            [0, 1, 0],
            new Vector3(0.5f, 0f, 0f),
            new Vector3(2f, 0f, 0f));
        return SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(0x5678), "test"),
            body,
            "test",
            _ => 2);
    }

    private static SkeletonData BuildSkeleton()
    {
        byte[] body = SkeletonTestData.Body(
            new TestBone(0x2000),
            new TestBone(0x2001, Parent: 0, X: 1f));
        return SkeletonData.Parse(
            SkeletonHead.Parse(SkeletonTestData.Header(), "test"),
            body,
            "test");
    }

    private static SkinDeformer BuildRotatedBind(out MeshGeometry mesh) =>
        BuildBind(
            new Matrix4x4(
                0f, 1f, 0f, 0f,
                -1f, 0f, 0f, 0f,
                0f, 0f, 1f, 0f,
                0f, 0f, 0f, 1f),
            new Vector3(0f, 1f, 0f),
            out mesh);

    private static SkinDeformer BuildBind(Matrix4x4 bind, Vector3 point, out MeshGeometry mesh)
    {
        byte[] body = SkinTestData.BodyWithBones(
            [new TestPart(1, 12, 0xAA, Array.Empty<ulong>(), Rigid(0))],
            [(0x2000, 0)]);
        SkinData skin = SkinData.Parse(
            SkinHead.Parse(SkinTestData.Header(0x5678), "test"),
            body,
            "test",
            _ => 1);
        byte[] skeletonBody = SkeletonTestData.Body(new TestBone(0x2000));
        WriteBindMatrix(skeletonBody, bind);
        SkeletonData skeleton = SkeletonData.Parse(
            SkeletonHead.Parse(SkeletonTestData.Header(), "test"),
            skeletonBody,
            "test");

        MeshGeometry geometry = Point(point);
        mesh = geometry;
        return SkinDeformer.Create(skin, skeleton, _ => geometry);
    }

    private static void WriteBindMatrix(byte[] body, Matrix4x4 matrix)
    {
        int at = 4 + 0xD4;
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x00), matrix.M11);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x04), matrix.M12);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x08), matrix.M13);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x0C), matrix.M14);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x10), matrix.M21);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x14), matrix.M22);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x18), matrix.M23);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x1C), matrix.M24);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x20), matrix.M31);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x24), matrix.M32);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x28), matrix.M33);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x2C), matrix.M34);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x30), matrix.M41);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x34), matrix.M42);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x38), matrix.M43);
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 0x3C), matrix.M44);
    }

    private static MeshGeometry Point(Vector3 position) =>
        new([position], [0, 0, 0], position, position);

    private static byte[] Rigid(params uint[] slots)
    {
        byte[] data = new byte[slots.Length * 12];
        for (int index = 0; index < slots.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(index * 12), slots[index]);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(index * 12 + 8), 1f);
        }

        return data;
    }

    private static void AssertMatrix(Matrix4x4 expected, Matrix4x4 actual)
    {
        AssertClose(expected.M11, actual.M11);
        AssertClose(expected.M12, actual.M12);
        AssertClose(expected.M13, actual.M13);
        AssertClose(expected.M14, actual.M14);
        AssertClose(expected.M21, actual.M21);
        AssertClose(expected.M22, actual.M22);
        AssertClose(expected.M23, actual.M23);
        AssertClose(expected.M24, actual.M24);
        AssertClose(expected.M31, actual.M31);
        AssertClose(expected.M32, actual.M32);
        AssertClose(expected.M33, actual.M33);
        AssertClose(expected.M34, actual.M34);
        AssertClose(expected.M41, actual.M41);
        AssertClose(expected.M42, actual.M42);
        AssertClose(expected.M43, actual.M43);
        AssertClose(expected.M44, actual.M44);
    }

    private static void AssertClose(float expected, float actual) =>
        AssertClose(expected, actual, 1e-5f);

    private static void AssertClose(float expected, float actual, float tolerance) =>
        Assert.True(
            MathF.Abs(expected - actual) < tolerance,
            $"expected {expected}, got {actual}");

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.True(
            Vector3.Distance(expected, actual) < 1e-5f,
            $"expected {expected}, got {actual}");
    }
}
