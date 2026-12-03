// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using AptStudio.Core.Animations;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Tests.Skeletons;

namespace AptStudio.Core.Tests.Animations;

public sealed class AnimationClipTests
{
    private const int StreamOffset = 16;
    private const ulong BoneHash = 0xAAAA111122223333;

    [Fact]
    public void DecodesSingleGroupAsAbsoluteLocals()
    {
        const int bits = 8;
        const uint length = 142 + 93 * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 32768);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        for (int frame = 0; frame < 31; frame++)
        {
            Write(body, stream + 48 + (frame * 3 + 0) * bits, bits, 1);
            Write(body, stream + 48 + (frame * 3 + 1) * bits, bits, 0x81);
            Write(body, stream + 48 + (frame * 3 + 2) * bits, bits, 0);
        }

        AnimationClip clip = AnimationClipReader.Read(Data(32, length), body);

        Assert.Equal(32, clip.FrameCount);
        Assert.Equal(1, clip.GroupCount);
        Assert.Single(clip.Bones);
        Assert.Equal(bits, clip.Bones[0].ValueBits);
        Assert.Equal(32, clip.Bones[0].Rotations.Count);
        Assert.True(clip.Bones[0].Rotations[^1].X > clip.Bones[0].Rotations[0].X);
        Assert.True(clip.Bones[0].Rotations[^1].Y < clip.Bones[0].Rotations[0].Y);
    }

    [Fact]
    public void DecodesOneContinuousStreamAcrossGroups()
    {
        const int bits = 4;
        const uint keys = 63;
        const uint length = 48 * 2 + 94 + 3 * (keys - 2) * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 32768);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);

        AnimationClip clip = AnimationClipReader.Read(Data(keys, length), body);

        Assert.Equal(2, clip.GroupCount);
        Assert.Equal(62, clip.FrameCount);
        Assert.Equal(62, clip.Bones[0].Rotations.Count);
    }

    [Fact]
    public void StaticBlockKeepsOneKey()
    {
        byte[] body = Body(142);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 32768);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);

        AnimationClip clip = AnimationClipReader.Read(Data(63, 142), body);

        Assert.Equal(62, clip.FrameCount);
        Assert.Single(clip.Bones[0].Rotations);
    }

    [Fact]
    public void RejectsBlocksOutsideTheLengthLaw()
    {
        byte[] body = Body(150);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipReader.Read(Data(63, 150), body));

        Assert.Contains("no readable rotation blocks", error.Message);
    }

    [Fact]
    public void BuildsQuaternionFromValidQuantizedComponents()
    {
        Quaternion rotation = AnimationClipReader.BuildQuat(65534, 32768, 32768, BoneHash);

        AssertClose(0.9999694819562066, rotation.X);
        AssertClose(1.5259021896696422e-05, rotation.Y);
        AssertClose(1.5259021896696422e-05, rotation.Z);
        AssertClose(0.0078124701958017725, rotation.W);
    }

    [Theory]
    [InlineData(65535, 0, 0)]
    [InlineData(0, 65535, 65535)]
    [InlineData(32767, 65535, 65535)]
    [InlineData(65535, 40000, 32768)]
    public void RejectsQuantizedComponentsOutsideTheUnitSphere(int x, int y, int z)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipReader.BuildQuat(x, y, z, BoneHash));

        Assert.Contains("0xAAAA111122223333", error.Message);
        Assert.Contains("unit sphere", error.Message);
    }

    [Fact]
    public void AcceptsQuantizedSquaredSumWithinTolerance()
    {
        // 1/sqrt(3) rounded onto the 16-bit grid overshoots the squared length
        // by about 1.85e-5, which the decoder must treat as quantization noise.
        Quaternion rotation = AnimationClipReader.BuildQuat(51686, 51686, 51686, BoneHash);

        Assert.Equal(0f, rotation.W);
        AssertClose(0.5773502691896258, rotation.X);
        AssertClose(0.5773502691896258, rotation.Y);
        AssertClose(0.5773502691896258, rotation.Z);
    }

    [Fact]
    public void AcceptsQuantizedSquaredSumAtToleranceBoundary()
    {
        // 1 + 2e-4 is not representable on the 16-bit component grid; this is
        // a grid triple just below the bound.
        Quaternion rotation = AnimationClipReader.BuildQuat(65535, 33230, 32780, BoneHash);

        Assert.Equal(0f, rotation.W);
        AssertClose(
            1.0,
            Math.Sqrt(
                rotation.X * rotation.X
                + rotation.Y * rotation.Y
                + rotation.Z * rotation.Z));
    }

    [Fact]
    public void RejectsQuantizedSquaredSumJustAboveToleranceBoundary()
    {
        // A grid triple just above 1 + 2e-4.
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipReader.BuildQuat(65535, 33231, 32767, BoneHash));

        Assert.Contains("unit sphere", error.Message);
    }

    [Fact]
    public void IsSquaredLengthWithinToleranceAcceptsExactlyTheBoundary()
    {
        Assert.True(AnimationClipReader.IsSquaredLengthWithinTolerance(1.0 + 2e-4));
    }

    [Fact]
    public void IsSquaredLengthWithinToleranceRejectsJustAboveTheBoundary()
    {
        Assert.False(AnimationClipReader.IsSquaredLengthWithinTolerance(
            Math.BitIncrement(1.0 + 2e-4)));
    }

    [Fact]
    public void RejectsInvalidQuantizedBaseBlock()
    {
        byte[] body = Body(142);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 65535);
        Write(body, stream + 16, 16, 0);
        Write(body, stream + 32, 16, 65535);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipReader.Read(Data(63, 142), body));

        Assert.Contains("unit sphere", error.Message);
    }

    [Fact]
    public void BuildQuatAcceptsLargestComponentWithinTolerance()
    {
        // 65538 is the largest x component whose triple, with y and z on the
        // positive 16-bit grid, stays within the 1 + 2e-4 squared bound.
        Quaternion rotation = AnimationClipReader.BuildQuat(65538, 32768, 32768, BoneHash);

        double cx = 65538 * 2.0 / 65535.0 - 1.0;
        double cy = 32768 * 2.0 / 65535.0 - 1.0;
        double squared = cx * cx + cy * cy + cy * cy;
        Assert.True(squared > 1.0 && squared <= 1.0 + 2e-4);
        double length = Math.Sqrt(squared);
        AssertClose(cx / length, rotation.X);
        AssertClose(cy / length, rotation.Y);
        AssertClose(cy / length, rotation.Z);
        Assert.Equal(0f, rotation.W);
    }

    [Fact]
    public void BuildQuatRejectsComponentJustAboveTolerance()
    {
        double cx = 65539 * 2.0 / 65535.0 - 1.0;
        double cy = 32768 * 2.0 / 65535.0 - 1.0;
        Assert.True(cx * cx + cy * cy + cy * cy > 1.0 + 2e-4);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipReader.BuildQuat(65539, 32768, 32768, BoneHash));

        Assert.Contains("unit sphere", error.Message);
    }

    [Theory]
    [InlineData(32768, 32768, 32768)]
    [InlineData(65538, 32768, 32768)]
    [InlineData(32768, 65538, 32768)]
    [InlineData(51686, 51686, 51686)]
    public void BuildQuatOutputsUnitQuaternionForAcceptedGrid(int x, int y, int z)
    {
        Quaternion rotation = AnimationClipReader.BuildQuat(x, y, z, BoneHash);

        double lengthSquared =
            rotation.X * rotation.X
            + rotation.Y * rotation.Y
            + rotation.Z * rotation.Z
            + rotation.W * rotation.W;
        Assert.True(
            Math.Abs(lengthSquared - 1.0) <= 1e-6,
            $"({x},{y},{z}) produced squared length {lengthSquared}");
    }

    [Fact]
    public void BuildQuatKeepsWNonNegativeForTheAntipodalGridTriple()
    {
        // The 16-bit grid reflects about 32767.5, so the antipodal triple is
        // 65535 - component, not the negated component. Both describe the same
        // orientation and both reconstruct w = 0.
        Quaternion positive = AnimationClipReader.BuildQuat(51686, 51686, 51686, BoneHash);
        Quaternion negative = AnimationClipReader.BuildQuat(13849, 13849, 13849, BoneHash);

        Assert.Equal(0f, positive.W);
        Assert.Equal(0f, negative.W);
        AssertClose(-positive.X, negative.X, 1e-9);
        AssertClose(-positive.Y, negative.Y, 1e-9);
        AssertClose(-positive.Z, negative.Z, 1e-9);
    }

    [Fact]
    public void BuildQuatMapsTheComplementTripleToTheInverseRotation()
    {
        // 65535 - v reflects the quantized component. With w > 0 the reflected
        // triple is the conjugate (inverse) of the original, not the same
        // orientation, and both reconstruct w >= 0.
        Quaternion a = AnimationClipReader.BuildQuat(32768, 21845, 32768, BoneHash);
        Quaternion c = AnimationClipReader.BuildQuat(32767, 43690, 32767, BoneHash);

        AssertClose(1.0 / 65535.0, a.X, 1e-9);
        AssertClose(-1.0 / 3.0, a.Y, 1e-7);
        AssertClose(1.0 / 65535.0, a.Z, 1e-9);
        AssertClose(0.9428090415820634, a.W, 1e-7);
        AssertClose(-a.X, c.X, 1e-9);
        AssertClose(-a.Y, c.Y, 1e-7);
        AssertClose(-a.Z, c.Z, 1e-9);
        AssertClose(a.W, c.W, 1e-7);

        Quaternion product = Quaternion.Multiply(a, c);
        AssertClose(1f, product.W, 1e-6);
        AssertClose(0f, product.X, 1e-6);
        AssertClose(0f, product.Y, 1e-6);
        AssertClose(0f, product.Z, 1e-6);
    }

    [Theory]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void BuildQuatRejectsExtremeQuantizedComponent(long component)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipReader.BuildQuat(component, 0, 0, BoneHash));

        Assert.Contains("unit sphere", error.Message);
    }

    [Fact]
    public void DecodePackedDeltaMatchesIndependentOracle()
    {
        const int bits = 8;
        const uint length = 48 + 94 + 3 * 2 * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 20000);
        Write(body, stream + 16, 16, 20000);
        Write(body, stream + 32, 16, 20000);
        Write(body, stream + 48, bits, 64);
        Write(body, stream + 56, bits, 0);
        Write(body, stream + 64, bits, 0);
        Write(body, stream + 72, bits, 0);
        Write(body, stream + 80, bits, 32);
        Write(body, stream + 88, bits, 0);

        // Value/reconstruction oracle: the encoded squared length is below 1,
        // so w = sqrt(1 - squared) and the normalization divisor is 1. This
        // does not independently prove normalization; A3 covers normalization,
        // including the within-tolerance squared-length overshoot.
        // Expected components were computed from the documented double formula
        // outside the decoder, not by calling BuildQuat.
        double raw = 20000 * 2.0 / 65535.0 - 1.0;
        Assert.True(Math.Sqrt(3 * raw * raw) < 0.9);
        AnimationClip clip = AnimationClipReader.Read(Data(3, length), body);

        Assert.Single(clip.Bones);
        Quaternion[] frames = [.. clip.Bones[0].Rotations];
        Assert.Equal(3, frames.Length);
        AssertQuat(-0.3896391, frames[0].X);
        AssertQuat(-0.3896391, frames[0].Y);
        AssertQuat(-0.3896391, frames[0].Z);
        AssertQuat(0.73793226, frames[0].W);
        AssertQuat(-0.38768595, frames[1].X);
        AssertQuat(-0.3896391, frames[1].Y);
        AssertQuat(-0.3896391, frames[1].Z);
        AssertQuat(0.73896027, frames[1].W);
        AssertQuat(-0.38768595, frames[2].X);
        AssertQuat(-0.38866255, frames[2].Y);
        AssertQuat(-0.3896391, frames[2].Z);
        AssertQuat(0.73947436, frames[2].W);
        foreach (Quaternion frame in frames)
        {
            double lengthSquared =
                frame.X * frame.X
                + frame.Y * frame.Y
                + frame.Z * frame.Z
                + frame.W * frame.W;
            Assert.True(
                Math.Abs(lengthSquared - 1.0) <= 1e-6,
                $"decoded frame squared length {lengthSquared} is not unit");
        }
    }

    [Fact]
    public void RejectsMaximalDeltaOnFirstFrameOfLongTrack()
    {
        const int bits = 24;
        const uint keys = 300;
        const uint length = 48 * 10 + 94 + 3 * (keys - 10) * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 65535);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        Write(body, stream + 48, bits, 8388607);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipReader.Read(Data(keys, length), body));

        Assert.Contains("unit sphere", error.Message);
        Assert.Contains("8454142", error.Message);
    }

    [Fact]
    public void SampleTracksPreservesExplicitIdentityAndMissingTracks()
    {
        AnimationClip clip = new(
            1f,
            2u,
            1,
            2,
            [new AnimationClipBone(0x1000, 0, [Quaternion.Identity, Quaternion.Identity])],
            0);
        SkeletonData skeleton = SkeletonData.Parse(
            SkeletonHead.Parse(SkeletonTestData.Header(), "test"),
            SkeletonTestData.Body(
                new TestBone(0x1000),
                new TestBone(0x2000, Parent: 0, X: 1f)),
            "test");

        AnimationClipBinding binding = AnimationClipBinding.Create(clip, skeleton);
        Quaternion?[] tracks = binding.SampleTracks(1);

        Assert.Equal(2, tracks.Length);
        Assert.True(tracks[0].HasValue);
        Assert.Equal(Quaternion.Identity, tracks[0].GetValueOrDefault());
        Assert.Null(tracks[1]);
    }

    [Fact]
    public void RejectsFrameEncodedBodies()
    {
        byte[] body = Body(0);
        AnimationData data = new(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            AnimationEncoding.Frames,
            1f,
            30,
            0,
            0,
            -1,
            [],
            0,
            0,
            0);

        Assert.Throws<InvalidDataException>(() => AnimationClipReader.Read(data, body));
    }

    [Fact]
    public void TryReadClassifiesPackedExtentMismatchAsMalformed()
    {
        byte[] body = Body(142);
        AnimationData data = new(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            AnimationEncoding.Packed,
            1f,
            30,
            142,
            0,
            -1,
            [],
            0,
            0,
            0);

        AnimationClipReadResult result = AnimationClipReader.TryRead(data, body);

        Assert.Equal(AnimationClipReadKind.MalformedData, result.Kind);
        Assert.NotEqual(AnimationClipReadKind.UnrecognizedEncoding, result.Kind);
        Assert.False(result.IsDecoded);
        Assert.Null(result.Clip);
        Assert.Equal(
            "animation 0x0000000000001234: packed stream of 142 bits does not fit the body.",
            result.Message);
    }

    [Fact]
    public void TryReadClassifiesFrameOnlyDataAsUnrecognizedEncoding()
    {
        byte[] body = AnimationTestData.FrameBody();
        AnimationData data = AnimationData.Parse(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            body,
            AnimationTestData.LinkBlock(1f),
            "test");

        AnimationClipReadResult result = AnimationClipReader.TryRead(data, body);

        Assert.Equal(AnimationClipReadKind.UnrecognizedEncoding, result.Kind);
        Assert.NotEqual(AnimationClipReadKind.MalformedData, result.Kind);
        Assert.False(result.IsDecoded);
        Assert.Null(result.Clip);
        Assert.Equal(
            "animation 0x0000000000001234: no packed rotation stream.",
            result.Message);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(100_001u)]
    public void TryReadClassifiesInvalidKeyCountAsMalformed(uint keys)
    {
        byte[] body = Body(142);
        AnimationData data = new(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            AnimationEncoding.Packed,
            1f,
            keys,
            142,
            0,
            StreamOffset,
            [new AnimationBone(BoneHash, 0, AnimationData.BaseBlockBits)],
            0,
            0,
            0);

        AnimationClipReadResult result = AnimationClipReader.TryRead(data, body);

        Assert.Equal(AnimationClipReadKind.MalformedData, result.Kind);
        Assert.False(result.IsDecoded);
        Assert.Null(result.Clip);
        Assert.Equal(
            $"animation 0x0000000000001234: key count {keys} is out of range.",
            result.Message);
    }

    [Fact]
    public void TryReadClassifiesBitReadOutOfRangeAsMalformed()
    {
        byte[] body = Body(0);
        AnimationData data = new(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            AnimationEncoding.Packed,
            1f,
            63,
            AnimationData.BaseBlockBits,
            0,
            40,
            [new AnimationBone(BoneHash, 0, AnimationData.BaseBlockBits)],
            0,
            0,
            0);

        AnimationClipReadResult result = AnimationClipReader.TryRead(data, body);

        Assert.Equal(AnimationClipReadKind.MalformedData, result.Kind);
        Assert.False(result.IsDecoded);
        Assert.Null(result.Clip);
        Assert.Equal("animation bit read is out of range.", result.Message);
    }

    [Fact]
    public void TryReadDistinguishesNoReadableBlocksFromSphereRejection()
    {
        byte[] outsideLaw = Body(150);
        AnimationClipReadResult unreadable = AnimationClipReader.TryRead(Data(63, 150), outsideLaw);

        byte[] sphereBody = Body(142);
        long stream = StreamOffset * 8L;
        Write(sphereBody, stream, 16, 65535);
        Write(sphereBody, stream + 16, 16, 0);
        Write(sphereBody, stream + 32, 16, 65535);
        AnimationClipReadResult sphere = AnimationClipReader.TryRead(Data(63, 142), sphereBody);

        Assert.Equal(AnimationClipReadKind.NoReadableRotationBlock, unreadable.Kind);
        Assert.Equal(AnimationClipReadKind.RotationOutsideUnitSphere, sphere.Kind);
        Assert.NotEqual(unreadable.Kind, sphere.Kind);
        Assert.False(unreadable.IsDecoded);
        Assert.False(sphere.IsDecoded);
        Assert.Null(unreadable.Clip);
        Assert.Null(sphere.Clip);
        Assert.Contains("no readable rotation blocks", unreadable.Message);
        Assert.Contains("unit sphere", sphere.Message);
    }

    [Fact]
    public void TryReadClassifiesFrameSphereRejectionAsRotationOutsideUnitSphere()
    {
        const int bits = 24;
        const uint keys = 300;
        const uint length = 48 * 10 + 94 + 3 * (keys - 10) * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 65535);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        Write(body, stream + 48, bits, 8388607);

        AnimationClipReadResult result = AnimationClipReader.TryRead(Data(keys, length), body);

        Assert.Equal(AnimationClipReadKind.RotationOutsideUnitSphere, result.Kind);
        Assert.False(result.IsDecoded);
        Assert.Null(result.Clip);
        Assert.Contains("unit sphere", result.Message);
        Assert.Contains("8454142", result.Message);
    }

    [Fact]
    public void TryReadDecodedClipMatchesReadOutput()
    {
        const int bits = 8;
        const uint length = 142 + 93 * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 32768);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        for (int frame = 0; frame < 31; frame++)
        {
            Write(body, stream + 48 + (frame * 3 + 0) * bits, bits, 1);
            Write(body, stream + 48 + (frame * 3 + 1) * bits, bits, 0x81);
            Write(body, stream + 48 + (frame * 3 + 2) * bits, bits, 0);
        }

        AnimationData data = Data(32, length);
        AnimationClip read = AnimationClipReader.Read(data, body);
        AnimationClipReadResult result = AnimationClipReader.TryRead(data, body);

        Assert.True(result.IsDecoded);
        Assert.Equal(AnimationClipReadKind.Decoded, result.Kind);
        Assert.Empty(result.Message);
        AnimationClip clip = Assert.IsType<AnimationClip>(result.Clip);
        Assert.Equal(read.Duration, clip.Duration);
        Assert.Equal(read.KeyCount, clip.KeyCount);
        Assert.Equal(read.GroupCount, clip.GroupCount);
        Assert.Equal(read.FrameCount, clip.FrameCount);
        Assert.Equal(read.UnreadableBones, clip.UnreadableBones);
        Assert.Equal(read.Bones.Count, clip.Bones.Count);
        for (int index = 0; index < read.Bones.Count; index++)
        {
            Assert.Equal(read.Bones[index].NameHash, clip.Bones[index].NameHash);
            Assert.Equal(read.Bones[index].ValueBits, clip.Bones[index].ValueBits);
            Assert.Equal(
                read.Bones[index].Rotations.ToArray(),
                clip.Bones[index].Rotations.ToArray());
        }
    }

    [Fact]
    public void AcceptsMaximumKeyCountAtTheGuardBoundary()
    {
        const uint keys = 100_000;
        byte[] body = Body(142);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 32768);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);

        AnimationClip clip = AnimationClipReader.Read(Data(keys, 142), body);

        Assert.Equal(3125, clip.GroupCount);
        Assert.Equal(96_876, clip.FrameCount);
        Assert.Single(clip.Bones);
        Assert.Single(clip.Bones[0].Rotations);
        Assert.Equal(0, clip.Bones[0].ValueBits);
    }

    [Fact]
    public void AccumulatesOneDeltasContinuouslyAcrossTheGroupBoundary()
    {
        const int bits = 4;
        const uint keys = 63;
        const uint length = 48 * 2 + 94 + 3 * (keys - 2) * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 32768);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        for (uint frame = 0; frame < keys - 2; frame++)
        {
            Write(body, stream + 48 + (frame * 3 * bits), bits, 1);
        }

        AnimationClip clip = AnimationClipReader.Read(Data(keys, length), body);
        IReadOnlyList<Quaternion> rotations = clip.Bones[0].Rotations;

        Assert.Equal(62, rotations.Count);
        // The 16-bit grid step is 2/65535; these values were computed from the
        // documented double formula outside the decoder. A group reset would
        // show up as a discontinuity at rotations[32].
        AssertClose(0.000930800335698479, rotations[30].X, 1e-9);
        AssertClose(0.000961318379491871, rotations[31].X, 1e-9);
        AssertClose(0.000991836423285264, rotations[32].X, 1e-9);
        AssertClose(1.52590218966964e-05, rotations[32].Y, 1e-9);
        AssertClose(1.52590218966964e-05, rotations[32].Z, 1e-9);
        AssertClose(0.999999507897296, rotations[32].W, 1e-6);
        AssertClose(0.00187685969329365, rotations[61].X, 1e-9);
    }

    [Fact]
    public void RejectsMaximalNegativeDeltaAtTheQuantizedComponentBoundary()
    {
        const int bits = 24;
        const uint keys = 63;
        const uint length = 48 * 2 + 94 + 3 * (keys - 2) * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 0);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        Write(body, stream + 48, bits, 0xFFFFFF);

        AnimationClipReadResult result = AnimationClipReader.TryRead(Data(keys, length), body);

        Assert.Equal(AnimationClipReadKind.RotationOutsideUnitSphere, result.Kind);
        Assert.Contains("(-8388607, 32768, 32768)", result.Message);
    }

    [Fact]
    public void NegativeZeroDeltaKeepsTheQuantizedComponent()
    {
        const int bits = 24;
        const uint keys = 63;
        const uint length = 48 * 2 + 94 + 3 * (keys - 2) * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 20000);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        Write(body, stream + 48, bits, 1 << (bits - 1));

        AnimationClip clip = AnimationClipReader.Read(Data(keys, length), body);

        Assert.Equal(clip.Bones[0].Rotations[0], clip.Bones[0].Rotations[1]);
        AssertClose(-0.389639124132143, clip.Bones[0].Rotations[1].X, 1e-6);
    }

    [Fact]
    public void LongAcceptedDeltaRunStaysBelowTheSphereBound()
    {
        // 32,770 accepted +1 deltas push x from 32768 to the largest accepted
        // component 65538. This is two orders of magnitude beyond the 257
        // maximal deltas the audit needed for int32 wraparound.
        const int bits = 2;
        const uint keys = 33_828;
        uint groups = (keys + 31) / 32;
        uint frames = keys - groups;
        uint length = 48 * groups + 94 + 3 * frames * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 32768);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        for (uint frame = 0; frame < frames; frame++)
        {
            Write(body, stream + 48 + frame * 3 * bits, bits, 1);
        }

        AnimationClip clip = AnimationClipReader.Read(Data(keys, length), body);

        Assert.Equal(1058, clip.GroupCount);
        Assert.Equal(32_771, clip.FrameCount);
        Assert.Equal(32_771, clip.Bones[0].Rotations.Count);
        Quaternion last = clip.Bones[0].Rotations[^1];
        AssertClose(0.999999999767205, last.X, 1e-6);
        AssertClose(1.52576249945408e-05, last.Y, 1e-6);
        AssertClose(1.52576249945408e-05, last.Z, 1e-6);
        Assert.Equal(0f, last.W);
    }

    [Fact]
    public void LongAcceptedDeltaRunRejectsTheFirstStepAboveTheSphereBound()
    {
        const int bits = 2;
        const uint keys = 33_829;
        uint groups = (keys + 31) / 32;
        uint frames = keys - groups;
        uint length = 48 * groups + 94 + 3 * frames * bits;
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 32768);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        for (uint frame = 0; frame < frames; frame++)
        {
            Write(body, stream + 48 + frame * 3 * bits, bits, 1);
        }

        AnimationClipReadResult result = AnimationClipReader.TryRead(Data(keys, length), body);

        Assert.Equal(AnimationClipReadKind.RotationOutsideUnitSphere, result.Kind);
        Assert.Contains("(65539, 32768, 32768)", result.Message);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1e37f)]
    public void ClipKeepsFiniteDurationBounds(float duration)
    {
        byte[] body = Body(142);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 32768);
        Write(body, stream + 16, 16, 32768);
        Write(body, stream + 32, 16, 32768);
        AnimationData data = Data(63, 142) with { Duration = duration };

        AnimationClip clip = AnimationClipReader.Read(data, body);

        Assert.Equal(duration, clip.Duration);
        Assert.True(float.IsFinite(clip.Duration));
    }

    [Fact]
    public void ReadStillThrowsPlainInvalidDataExceptionForClassifiedFailure()
    {
        byte[] body = Body(142);
        AnimationData data = new(
            AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
            AnimationEncoding.Packed,
            1f,
            30,
            142,
            0,
            -1,
            [],
            0,
            0,
            0);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipReader.Read(data, body));

        Assert.Equal(typeof(InvalidDataException), error.GetType());
        Assert.Equal(
            "animation 0x0000000000001234: packed stream of 142 bits does not fit the body.",
            error.Message);
    }

    [Fact]
    public void BindingRejectsNonPositiveFrameCount()
    {
        AnimationClip zero = new(1f, 1, 1, 0, [], 0);
        AnimationClip negative = new(1f, 1, 1, -3, [], 0);

        InvalidDataException zeroError = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(zero, Skeleton(0x1000)));
        InvalidDataException negativeError = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(negative, Skeleton(0x1000)));

        Assert.Contains("frame count 0", zeroError.Message);
        Assert.Contains("not positive", zeroError.Message);
        Assert.Contains("frame count -3", negativeError.Message);
    }

    [Fact]
    public void BindingRejectsFrameCountInvalidatedByWithExpression()
    {
        AnimationClip clip = ValidClip();
        AnimationClip invalid = clip with { FrameCount = 0 };

        Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(invalid, Skeleton(0x1000)));
    }

    [Fact]
    public void BindingRejectsMissingBoneListAndBone()
    {
        SkeletonData skeleton = Skeleton(0x1000);
        AnimationClip nullBones = new(1f, 1, 1, 1, null!, 0);
        AnimationClip nullBone = new(1f, 1, 1, 1, [null!], 0);

        InvalidDataException bonesError = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(nullBones, skeleton));
        InvalidDataException boneError = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(nullBone, skeleton));

        Assert.Contains("no bone list", bonesError.Message);
        Assert.Contains("bone 0 is missing", boneError.Message);
    }

    [Fact]
    public void BindingRejectsMissingSkeletonListAndBone()
    {
        SkeletonHead head = SkeletonHead.Parse(SkeletonTestData.Header(), "test");
        SkeletonData nullBones = new(head, null!, 0, 0);
        SkeletonData nullBone = new(head, [null!], 0, 0);

        InvalidDataException listError = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(ValidClip(), nullBones));
        InvalidDataException boneError = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(ValidClip(), nullBone));

        Assert.Contains("skeleton has no bone list", listError.Message);
        Assert.Contains("skeleton bone 0 is missing", boneError.Message);
    }

    [Fact]
    public void BindingRejectsMissingOrEmptyRotationTrack()
    {
        SkeletonData skeleton = Skeleton(0x1000);
        AnimationClip missing = new(
            1f, 1, 1, 1, [new AnimationClipBone(0x1000, 0, null!)], 0);
        AnimationClip empty = new(
            1f, 1, 1, 1, [new AnimationClipBone(0x1000, 0, [])], 0);

        InvalidDataException missingError = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(missing, skeleton));
        InvalidDataException emptyError = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(empty, skeleton));

        Assert.Contains("0x0000000000001000", missingError.Message);
        Assert.Contains("no rotation list", missingError.Message);
        Assert.Contains("no rotation keys", emptyError.Message);
    }

    [Fact]
    public void BindingRejectsNonFiniteRotation()
    {
        AnimationClip clip = new(
            1f, 1, 1, 1,
            [new AnimationClipBone(0x1000, 0, [new Quaternion(float.NaN, 0f, 0f, 1f)])],
            0);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(clip, Skeleton(0x1000)));

        Assert.Contains("rotation 0 is not finite", error.Message);
    }

    [Fact]
    public void BindingRejectsRotationOutsideLengthSquaredMargin()
    {
        AnimationClip clip = new(
            1f, 1, 1, 1,
            [new AnimationClipBone(0x1000, 0, [new Quaternion(0f, 0f, 0f, 1.002f)])],
            0);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => AnimationClipBinding.Create(clip, Skeleton(0x1000)));

        Assert.Contains("rotation 0 length squared", error.Message);
        Assert.Contains("outside 1 +/-", error.Message);
    }

    [Fact]
    public void BindingAcceptsRotationWithinLengthSquaredMargin()
    {
        Quaternion slightlyLong = new(0.5f, 0.5f, 0.5f, 0.5005f);
        Assert.True(MathF.Abs(slightlyLong.LengthSquared() - 1f) <= 1e-3f);
        AnimationClip clip = new(
            1f, 1, 1, 1,
            [new AnimationClipBone(0x1000, 0, [slightlyLong])],
            0);

        AnimationClipBinding binding = AnimationClipBinding.Create(clip, Skeleton(0x1000));

        Assert.Equal(1, binding.MappedBones);
        Assert.Equal(slightlyLong, binding.SampleTracks(0)[0]);
    }

    [Fact]
    public void BindingAcceptsOneKeyStaticTrackAndClampsLaterFrames()
    {
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.75f);
        AnimationClip clip = new(
            1f, 31, 1, 31,
            [new AnimationClipBone(0x1000, 0, [rotation])],
            0);

        AnimationClipBinding binding = AnimationClipBinding.Create(clip, Skeleton(0x1000));

        Assert.Equal(rotation, binding.SampleTracks(0)[0]);
        Assert.Equal(rotation, binding.SampleTracks(30)[0]);
    }

    [Fact]
    public void BindingClampsSampleFramesToClipEndpoints()
    {
        Quaternion first = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f);
        Quaternion second = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        AnimationClip clip = new(
            1f, 2, 1, 2,
            [new AnimationClipBone(0x1000, 0, [first, second])],
            0);
        AnimationClipBinding binding = AnimationClipBinding.Create(clip, Skeleton(0x1000));

        Assert.Equal(first, binding.SampleTracks(-4)[0]);
        Assert.Equal(first, binding.SampleTracks(0)[0]);
        Assert.Equal(second, binding.SampleTracks(1)[0]);
        Assert.Equal(second, binding.SampleTracks(99)[0]);
    }

    [Fact]
    public void BindingKeepsTheFirstDuplicateTrackForAName()
    {
        Quaternion first = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        Quaternion second = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.25f);
        AnimationClip clip = new(
            1f, 2, 1, 2,
            [
                new AnimationClipBone(0x1000, 0, [first, first]),
                new AnimationClipBone(0x1000, 0, [second, second]),
            ],
            0);

        AnimationClipBinding binding = AnimationClipBinding.Create(clip, Skeleton(0x1000));

        Assert.Equal(1, binding.MappedBones);
        Assert.Equal(first, binding.SampleTracks(1)[0]);
    }

    [Fact]
    public void BindingMapsEverySkeletonBoneWithADuplicateName()
    {
        // Duplicate skeleton names are not collapsed by the binding: each bone
        // maps to the single track for that name.
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        AnimationClip clip = new(
            1f, 1, 1, 1,
            [new AnimationClipBone(0x1000, 0, [rotation])],
            0);

        AnimationClipBinding binding = AnimationClipBinding.Create(
            clip, Skeleton(0x1000, 0x1000));

        Assert.Equal(2, binding.MappedBones);
        Quaternion?[] tracks = binding.SampleTracks(0);
        Assert.Equal(rotation, tracks[0]);
        Assert.Equal(rotation, tracks[1]);
    }

    [Fact]
    public void BindingAndMatchScoreAgreeOnDistinctMappedNames()
    {
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        AnimationClipBone[] bones =
        [
            new(0x1000, 0, [rotation]),
            new(0x1000, 0, [rotation]),
            new(0x2000, 0, [rotation]),
        ];
        AnimationClip clip = new(1f, 1, 1, 1, bones, 0);
        SkeletonData skeleton = Skeleton(0x1000, 0x2000, 0x3000);

        int score = AnimationSkeletonMatch.Count(
            bones.Select(bone => bone.NameHash).ToArray(),
            skeleton.Bones.Select(bone => bone.NameHash).ToHashSet());
        AnimationClipBinding binding = AnimationClipBinding.Create(clip, skeleton);

        Assert.Equal(2, score);
        Assert.Equal(score, binding.MappedBones);
    }

    [Fact]
    public void ScoreCountsNamesWhileBindingCountsSkeletonSlots()
    {
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        AnimationClip clip = new(
            1f, 1, 1, 1,
            [new AnimationClipBone(0x1000, 0, [rotation])],
            0);
        SkeletonData skeleton = Skeleton(0x1000, 0x1000);

        int score = AnimationSkeletonMatch.Count(
            [0x1000],
            skeleton.Bones.Select(bone => bone.NameHash).ToHashSet());
        AnimationClipBinding binding = AnimationClipBinding.Create(clip, skeleton);

        Assert.Equal(1, score);
        Assert.Equal(2, binding.MappedBones);
    }

    [Fact]
    public void Bits4PositiveSevenDeltaMatchesIndependentOracle()
    {
        AnimationClip clip = DecodeBits4FirstFrame(0x7);

        Assert.Equal(1, clip.GroupCount);
        Assert.Equal(32, clip.FrameCount);
        Assert.Equal(4, clip.Bones[0].ValueBits);
        Assert.Equal(32, clip.Bones[0].Rotations.Count);
        AssertBits4Rotation(clip.Bones[0].Rotations[1], 20_007);
    }

    [Fact]
    public void Bits4NegativeSevenDeltaMatchesIndependentOracle()
    {
        AnimationClip clip = DecodeBits4FirstFrame(0xF);

        Assert.Equal(4, clip.Bones[0].ValueBits);
        AssertBits4Rotation(clip.Bones[0].Rotations[1], 19_993);
    }

    [Fact]
    public void Bits4NegativeZeroDeltaKeepsTheQuantizedComponent()
    {
        AnimationClip clip = DecodeBits4FirstFrame(0x8);

        Assert.Equal(clip.Bones[0].Rotations[0], clip.Bones[0].Rotations[1]);
        AssertBits4Rotation(clip.Bones[0].Rotations[1], 20_000);
    }

    [Theory]
    [InlineData(0x0u, 0)]
    [InlineData(0x1u, 1)]
    [InlineData(0x7u, 7)]
    [InlineData(0x8u, 0)]
    [InlineData(0x9u, -1)]
    [InlineData(0xFu, -7)]
    public void Bits4SignMagnitudeFieldBoundariesMapToExpectedDeltas(uint field, int delta)
    {
        AnimationClip clip = DecodeBits4FirstFrame(field);

        AssertBits4Rotation(clip.Bones[0].Rotations[1], 20_000 + delta);
    }

    private static AnimationClip DecodeBits4FirstFrame(uint field)
    {
        const int bits = 4;
        const uint keys = 32;
        const uint length = 48 + 94 + (3 * (keys - 1) * bits);
        byte[] body = Body(length);
        long stream = StreamOffset * 8L;
        Write(body, stream, 16, 20_000);
        Write(body, stream + 16, 16, 32_768);
        Write(body, stream + 32, 16, 32_768);
        Write(body, stream + 48, bits, field);
        return AnimationClipReader.Read(Data(keys, length), body);
    }

    private static void AssertBits4Rotation(Quaternion rotation, long x)
    {
        const long y = 32_768;
        const long z = 32_768;
        double cx = x * 2.0 / 65535.0 - 1.0;
        double cy = y * 2.0 / 65535.0 - 1.0;
        double cz = z * 2.0 / 65535.0 - 1.0;
        double squared = cx * cx + cy * cy + cz * cz;
        double w = Math.Sqrt(Math.Max(0.0, 1.0 - squared));
        double length = Math.Sqrt(squared + (w * w));
        AssertClose(cx / length, rotation.X, 1e-6);
        AssertClose(cy / length, rotation.Y, 1e-6);
        AssertClose(cz / length, rotation.Z, 1e-6);
        AssertClose(w / length, rotation.W, 1e-6);
    }

    private static AnimationClip ValidClip() => new(
        1f, 2, 1, 2,
        [
            new AnimationClipBone(
                0x1000,
                0,
                [
                    Quaternion.Identity,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f),
                ]),
        ],
        0);

    private static SkeletonData Skeleton(params ulong[] hashes)
    {
        TestBone[] bones = new TestBone[hashes.Length];
        for (int index = 0; index < bones.Length; index++)
        {
            bones[index] = new TestBone(hashes[index], Parent: index == 0 ? -1 : 0);
        }

        return SkeletonData.Parse(
            SkeletonHead.Parse(SkeletonTestData.Header(), "test"),
            SkeletonTestData.Body(bones),
            "test");
    }

    private static AnimationData Data(uint keys, uint length) => new(
        AnimationHead.Parse(AnimationTestData.Header(0x1234), "test"),
        AnimationEncoding.Packed,
        1f,
        keys,
        length,
        0,
        StreamOffset,
        [new AnimationBone(BoneHash, 0, length)],
        0,
        0,
        0);

    private static byte[] Body(uint bits) =>
        new byte[StreamOffset + (int)((bits + 7) / 8) + AnimationData.FooterSize];

    private static void AssertClose(double expected, double actual, double tolerance = 1e-6) =>
        Assert.True(
            Math.Abs(expected - actual) <= tolerance,
            $"expected {expected}, got {actual}");

    private static void AssertQuat(double expected, float actual) =>
        AssertClose(expected, actual, 1e-7);

    private static void Write(byte[] body, long bit, int width, uint value)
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
}
