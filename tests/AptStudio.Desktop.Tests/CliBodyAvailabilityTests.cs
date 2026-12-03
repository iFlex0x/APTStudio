// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Skeletons;
using AptStudio.Desktop.Tests.Browser;
using K4os.Compression.LZ4;

namespace AptStudio.Desktop.Tests;

public sealed class CliBodyAvailabilityTests
{
    private const ulong SkinName = 0x3333;
    private const ulong MeshName = 0x2222;
    private const ulong AnimationName = 0x4444;
    private const ulong SkeletonName = 0x1111;

    [Fact]
    public void SkinCommandReportsBodyErrorInsteadOfOpeningMissingCommon()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            (int code, string output, string error) = RunCli(work, "skin", game, "3333");

            Assert.Equal(2, code);
            Assert.Contains("COMMON.DPC", error);
            Assert.Contains("not found", error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Could not find file", error);
            Assert.DoesNotContain("version", output);
        }));
    }

    [Fact]
    public void AnimationCommandsReportBodyErrorInsteadOfOpeningMissingCommon()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            (int animCode, _, string animError) = RunCli(work, "animation", game, "4444");
            (int clipCode, _, string clipError) = RunCli(work, "animclip", game, "4444");

            Assert.Equal(2, animCode);
            Assert.Equal(2, clipCode);
            foreach (string error in new[] { animError, clipError })
            {
                Assert.Contains("COMMON.DPC", error);
                Assert.Contains("not found", error, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Could not find file", error);
            }
        }));
    }

    [Fact]
    public void PoseCommandRejectsUnavailableSkinBodyBeforeOpeningIt()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            (int code, string output, string error) = RunCli(
                work, "pose", game, "3333", "1", "0");

            Assert.Equal(2, code);
            Assert.Contains("COMMON.DPC", error);
            Assert.Contains("not found", error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Could not find file", error);
            Assert.DoesNotContain("pose:", output);
        }));
    }

    [Fact]
    public void MeshCommandReportsBodyErrorAndReturnsPartialFailure()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            (int code, string output, string error) = RunCli(work, "mesh", game, "2222");

            Assert.Equal(2, code);
            Assert.Contains("COMMON.DPC", error);
            Assert.Contains("not found", error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Could not find file", error);
            Assert.DoesNotContain("version", output);
        }));
    }

    [Fact]
    public void MeshCommandProcessesAvailableLocalOccurrenceAndReportsUnavailableExternal()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            (int code, string output, string error) = RunCli(work, "mesh", game, "2222");

            Assert.Equal(2, code);
            Assert.Contains("version 11", output);
            Assert.Contains("COMMON.DPC", error);
            Assert.Contains("not found", error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Could not find file", error);
        }), localMesh: true);
    }

    [Fact]
    public void MeshCommandReportsUnsupportedMultiSetProjectionAndReturnsPartialFailure()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            (int code, string output, string error) = RunCli(work, "mesh", game, "2222");

            Assert.Equal(2, code);
            Assert.Contains("streams 2, index sets 2", output, StringComparison.Ordinal);
            Assert.Contains("indices 0:", output, StringComparison.Ordinal);
            Assert.Contains("indices 1:", output, StringComparison.Ordinal);
            Assert.Contains("0x0000000000002222", error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("index sets", error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ToSurface", error, StringComparison.Ordinal);
            Assert.DoesNotContain("Unhandled exception", error, StringComparison.OrdinalIgnoreCase);
        }), localMultiSetMesh: true);
    }

    [Fact]
    public void SkinsCommandReportsUnavailableMeshAndReturnsPartialFailure()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            (int code, string output, string error) = RunCli(work, "skins", game);

            Assert.Equal(2, code);
            Assert.Contains("skins:", output);
            Assert.Contains("MESH.DPC", error);
            Assert.Contains("not found", error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Could not find file", error);
        }), localSkin: true, externalSkin: false);
    }

    [Fact]
    public void SkinCommandProcessesAvailableLocalOccurrenceAndReportsUnavailableMesh()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            (int code, string output, string error) = RunCli(work, "skin", game, "3333");

            Assert.Equal(2, code);
            Assert.Contains("version 11", output);
            Assert.Contains("part", output);
            Assert.Contains("MESH.DPC", error);
            Assert.Contains("COMMON.DPC", error);
            Assert.Contains("not found", error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SKIN.DPC row", error);
            Assert.DoesNotContain("Could not find file", error);
        }), localSkin: true, externalSkin: false);
    }

    [Fact]
    public void PoseScreenshotReportsBodyErrorInsteadOfOpeningMissingCommon()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            string output = Path.Combine(work, "pose.png");
            (int code, _, string error) = RunDesktop(
                work, "--poseshot", output, "--game", game, "--skin", "3333");

            Assert.Equal(2, code);
            Assert.False(File.Exists(output));
            string report = File.Exists(output + ".log")
                ? File.ReadAllText(output + ".log")
                : error;
            Assert.Contains("COMMON.DPC", report);
            Assert.Contains("not found", report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Could not find file", report);
        }));
    }

    [Fact]
    public void PoseScreenshotDoesNotWriteAnErrorViewWhenThePoseCannotLoad()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            string output = Path.Combine(work, "pose.png");
            (int code, _, string error) = RunDesktop(
                work, "--poseshot", output, "--game", game, "--skin", "3333");

            Assert.Equal(2, code);
            Assert.False(File.Exists(output));
            string report = File.Exists(output + ".log")
                ? File.ReadAllText(output + ".log")
                : error;
            Assert.Contains("skeleton 0x0000000000001111", report, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("not found", report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Could not find file", report);
        }), localSkin: true, externalSkin: false);
    }

    [Fact]
    public void PoseScreenshotLoadAnimUnavailableAnimationWritesNoImageAndReturnsOne()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            string output = Path.Combine(work, "pose.png");
            (int code, string _, string error) = RunDesktop(
                work,
                "--poseshot",
                output,
                "--game",
                game,
                "--skin",
                "3333",
                "--load",
                "--anim",
                "4444");

            Assert.Equal(1, code);
            Assert.False(File.Exists(output));
            Assert.True(File.Exists(output + ".log"));
            Assert.Contains(
                "animation 0x0000000000004444",
                File.ReadAllText(output + ".log"),
                StringComparison.Ordinal);
            Assert.DoesNotContain("Unhandled exception", error, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFiles(work, ".apts-*.tmp"));
        }), localMesh: true, localSkin: true, externalSkin: false, localSkeleton: true);
    }

    [Theory]
    [InlineData("--anim", "zz", "not a 64-bit animation hash.")]
    [InlineData("--bone", "zz", "not a 64-bit bone hash.")]
    [InlineData("--frame", "zz", "not a frame number.")]
    [InlineData("--x", "zz", "not a number.")]
    [InlineData("--bogus", null, "unknown option '--bogus'.")]
    [InlineData("--anim", null, "--anim needs a value.")]
    public void PoseScreenshotRejectsMalformedOptionsBeforeCapture(
        string option,
        string? value,
        string expected)
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            string output = Path.Combine(work, "pose.png");
            List<string> args = ["--poseshot", output, "--game", game, "--skin", "3333", option];
            if (value is not null)
            {
                args.Add(value);
            }

            (int code, string _, string error) = RunDesktop(work, args.ToArray());

            Assert.Equal(1, code);
            Assert.False(File.Exists(output));
            Assert.True(File.Exists(output + ".log"));
            Assert.Contains(
                expected,
                File.ReadAllText(output + ".log"),
                StringComparison.Ordinal);
            Assert.DoesNotContain("Unhandled exception", error, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFiles(work, ".apts-*.tmp"));
        }));
    }

    [Fact]
    public void PoseScreenshotSyntheticPoseCommitsImageAndReturnsZero()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            string output = Path.Combine(work, "pose.png");
            string staleLog = output + ".log";
            File.WriteAllText(staleLog, "stale");
            (int code, string _, string error) = RunDesktop(
                work, "--poseshot", output, "--game", game, "--skin", "3333");

            Assert.Equal(0, code);
            Assert.True(File.Exists(output));
            byte[] png = File.ReadAllBytes(output);
            Assert.True(png.Length > 8);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.Take(4).ToArray());
            Assert.Equal("stale", File.ReadAllText(staleLog));
            Assert.Equal(string.Empty, error);
            Assert.Empty(Directory.EnumerateFiles(work, ".apts-*.tmp"));
        }), localMesh: true, localSkin: true, externalSkin: false, localSkeleton: true);
    }

    [Fact]
    public void PoseScreenshotSaveFailureReturnsTwoAndWritesLog()
    {
        WithSyntheticGame(game => WithWork(work =>
        {
            string output = Path.Combine(work, "pose.png");
            Directory.CreateDirectory(output);
            File.WriteAllText(output + ".log", "stale");

            (int code, _, _) = RunDesktop(
                work, "--poseshot", output, "--game", game, "--skin", "3333");

            Assert.Equal(2, code);
            Assert.True(Directory.Exists(output));
            Assert.Contains(
                "UnauthorizedAccessException",
                File.ReadAllText(output + ".log"),
                StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFiles(work, ".apts-*.tmp"));
        }), localMesh: true, localSkin: true, externalSkin: false, localSkeleton: true);
    }

    private static (int Code, string Output, string Error) RunCli(
        string workingDirectory, params string[] args) =>
        ProcessTestRunner.RunCli(workingDirectory, args);

    private static (int Code, string Output, string Error) RunDesktop(
        string workingDirectory, params string[] args) =>
        ProcessTestRunner.RunDesktop(workingDirectory, args);

    private static void WithSyntheticGame(
        Action<string> action,
        bool localMesh = false,
        bool localMultiSetMesh = false,
        bool localSkin = false,
        bool externalSkin = true,
        bool localSkeleton = false)
    {
        WithFolder(root =>
        {
            string game = Path.Combine(root, "game");
            Directory.CreateDirectory(game);
            File.WriteAllText(Path.Combine(game, "Resonance.exe"), "");
            string datas = Path.Combine(game, "DATAS");
            Directory.CreateDirectory(datas);
            Directory.CreateDirectory(Path.Combine(game, "FONT"));
            Directory.CreateDirectory(Path.Combine(game, "LEVELS"));
            if (externalSkin)
            {
                File.WriteAllBytes(
                    Path.Combine(datas, "SKIN.DPC"),
                    BuildDpc(AssetClass.Skin, SkinName, null));
            }

            File.WriteAllBytes(
                Path.Combine(datas, "MESH.DPC"),
                BuildDpc(AssetClass.Mesh, MeshName, null));
            File.WriteAllBytes(
                Path.Combine(datas, "ANIM.DPC"),
                BuildDpc(AssetClass.Animation, AnimationName, null));
            if (localMesh)
            {
                File.WriteAllBytes(
                    Path.Combine(datas, "LOCALMESH.DPC"),
                    BuildDpc(
                        AssetClass.Mesh,
                        MeshName,
                        BuildMeshBody(BuildCompactMeshPayload())));
            }

            if (localMultiSetMesh)
            {
                File.WriteAllBytes(
                    Path.Combine(datas, "LOCALMESH.DPC"),
                    BuildDpc(
                        AssetClass.Mesh,
                        MeshName,
                        BuildMeshBody(BuildMultiSetMeshPayload())));
            }

            if (localSkin)
            {
                File.WriteAllBytes(
                    Path.Combine(datas, "LOCALSKIN.DPC"),
                    BuildDpc(AssetClass.Skin, SkinName, BuildSkinBody()));
            }

            if (localSkeleton)
            {
                File.WriteAllBytes(
                    Path.Combine(datas, "SKELETON.DPC"),
                    BuildDpc(
                        SkeletonHead.SkeletonClass,
                        SkeletonName,
                        BuildSkeletonBody()));
            }

            action(game);
        });
    }

    private static void WithWork(Action<string> action) => WithFolder(action);

    private static void WithFolder(Action<string> action)
    {
        string folder = Path.Combine(
            Path.GetTempPath(), "aptstudio-cli-body-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            action(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static byte[] BuildDpc(ulong classHash, ulong name, byte[]? body)
    {
        const int fileLength = 32768;
        const int blockTable = 100 * 32;
        const int resourcesMap = 128 * 32;
        const int rowCountOffset = resourcesMap + 40 + 52 * 28;
        uint bodySize = (uint)(body?.Length ?? 132);
        uint resourceOffset = body is null ? 0u : 300u;
        uint resourceSize = body is null ? 0u : bodySize;
        byte[] data = new byte[fileLength];
        Encoding.ASCII.GetBytes("v2.128.58.19 - test").CopyTo(data, 0);
        int header = DpcHeader.Offset;
        data[header] = 1;
        WriteU32(data, header + 1, 2);
        WriteU32(data, header + 5, 100);
        WriteU32(data, header + 9, resourceSize);
        WriteU32(data, header + 13, resourceOffset);
        WriteU32(data, header + 17, 0);
        WriteU32(data, header + 21, 0);
        WriteU32(data, blockTable, 1);
        WriteU32(data, blockTable + 4 + 24, 128);
        WriteU32(data, resourcesMap, 1);
        WriteU32(data, resourcesMap + 4, 300);
        WriteU32(data, resourcesMap + 40, 1);
        WriteU32(data, rowCountOffset, 1);
        int row = rowCountOffset + 4;
        WriteU64(data, row, name);
        WriteU64(data, row + 8, classHash);
        WriteU64(data, row + 16, 0x9999);
        WriteU32(data, row + 24, 300);
        WriteU32(data, row + 28, bodySize);
        WriteU32(data, row + 32, 0);
        WriteU32(data, row + 36, bodySize);
        WriteU16(data, row + 40, 0);
        WriteU16(data, row + 42, 0);
        int end = row + DpcArchive.NormalEntrySize;
        WriteU64(data, end, 0);
        WriteU32(data, end + 8, 0);
        WriteU32(data, end + 12, 0);
        WriteU32(data, end + 16, 0);
        if (body is not null)
        {
            body.CopyTo(data, 300 * 32);
        }

        return data;
    }

    private static byte[] BuildMeshBody(byte[] payload)
    {
        const int linkSize = 13;
        int payloadOffset = (0x33 + 8 + linkSize + 7) & ~7;
        byte[] body = new byte[payloadOffset + payload.Length];
        WriteU64(body, 0, AssetClass.Mesh);
        WriteU64(body, 8, MeshName);
        WriteU64(body, 0x10, 0x9999);
        WriteU32(body, 0x24, linkSize);
        WriteU32(body, 0x28, (uint)payload.Length);
        WriteU32(body, 0x2C, 0);
        WriteU16(body, 0x30, 11);
        body[0x32] = 0;
        payload.CopyTo(body, payloadOffset);
        return body;
    }

    private static byte[] BuildMultiSetMeshPayload()
    {
        const int firstStride = 32;
        const int secondStride = 32;
        const int secondCount = 3;
        int size = 0x18 + 20 + 4 * firstStride + 20 + secondCount * secondStride
            + 4 + 16 + 6 * 2 + 16 + 3 * 2 + 8 + 2 * 40 + 24;
        byte[] payload = new byte[size];
        WriteU32(payload, 0x14, 2);
        int at = 0x18;
        WriteMeshStream(payload, ref at, 4, firstStride, 0x0102, 0xA1);
        WriteMeshPosition(payload, at, 0, 0f, 0f, 0f);
        WriteMeshPosition(payload, at, 1, 1f, 0f, 0f);
        WriteMeshPosition(payload, at, 2, 1f, 1f, 0f);
        WriteMeshPosition(payload, at, 3, 0f, 1f, 0f);
        at += 4 * firstStride;

        WriteMeshStream(payload, ref at, secondCount, secondStride, 0x0102, 0xA2);
        WriteMeshPosition(payload, at, 0, 2f, 0f, 0f);
        WriteMeshPosition(payload, at, 1, 2f, 1f, 0f);
        WriteMeshPosition(payload, at, 2, 2f, 2f, 0f);
        at += secondCount * secondStride;

        WriteU32(payload, at, 2);
        at += 4;
        WriteMeshIndexSet(payload, ref at, 6, 0xA3);
        WriteU16(payload, at, 0);
        WriteU16(payload, at + 2, 1);
        WriteU16(payload, at + 4, 2);
        WriteU16(payload, at + 6, 0);
        WriteU16(payload, at + 8, 2);
        WriteU16(payload, at + 10, 3);
        at += 12;
        WriteMeshIndexSet(payload, ref at, 3, 0xA5);
        WriteU16(payload, at, 0);
        WriteU16(payload, at + 2, 1);
        WriteU16(payload, at + 4, 2);
        at += 6;

        WriteU32(payload, at, 0);
        WriteU32(payload, at + 4, 2);
        at += 8;
        WriteMeshGroup(payload, ref at, 4, 0, 2);
        WriteMeshGroup(payload, ref at, 3, 0, 1);
        return payload;
    }

    private static void WriteMeshStream(
        byte[] payload,
        ref int at,
        int count,
        int stride,
        ushort flags,
        ulong hash)
    {
        WriteU32(payload, at, (uint)count);
        WriteU32(payload, at + 4, (uint)stride);
        WriteU16(payload, at + 8, flags);
        WriteU64(payload, at + 12, hash);
        at += 20;
    }

    private static void WriteMeshPosition(
        byte[] payload,
        int at,
        int vertex,
        float x,
        float y,
        float z)
    {
        int position = at + vertex * 32;
        WriteSingle(payload, position, x);
        WriteSingle(payload, position + 4, y);
        WriteSingle(payload, position + 8, z);
    }

    private static void WriteMeshIndexSet(byte[] payload, ref int at, int count, ulong hash)
    {
        WriteU32(payload, at, (uint)count);
        WriteU16(payload, at + 4, 0x0102);
        WriteU16(payload, at + 6, 0);
        WriteU64(payload, at + 8, hash);
        at += 16;
    }

    private static void WriteMeshGroup(
        byte[] payload,
        ref int at,
        int vertices,
        int indexOffset,
        int faces)
    {
        WriteU32(payload, at, 0x00020004);
        WriteU32(payload, at + 8, (uint)vertices);
        WriteU32(payload, at + 12, (uint)indexOffset);
        WriteU32(payload, at + 16, (uint)faces);
        WriteU32(payload, at + 28, 0xFFFF0020);
        at += 40;
    }

    private static byte[] BuildCompactMeshPayload()
    {
        byte[] payload = new byte[4 + 4 * 12 + 4 + 16 + 12 + 72];
        WriteU32(payload, 0, 4);
        float[][] positions = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]];
        for (int i = 0; i < positions.Length; i++)
        {
            WriteSingle(payload, 4 + i * 12, positions[i][0]);
            WriteSingle(payload, 4 + i * 12 + 4, positions[i][1]);
            WriteSingle(payload, 4 + i * 12 + 8, positions[i][2]);
        }

        int at = 4 + 4 * 12;
        WriteU32(payload, at, 1);
        at += 4;
        WriteU32(payload, at, 6);
        WriteU16(payload, at + 4, 0x0102);
        WriteU16(payload, at + 6, 0);
        WriteU64(payload, at + 8, 0xA4);
        at += 16;
        WriteIndex(payload, at, 0);
        WriteIndex(payload, at + 2, 1);
        WriteIndex(payload, at + 4, 2);
        WriteIndex(payload, at + 6, 0);
        WriteIndex(payload, at + 8, 2);
        WriteIndex(payload, at + 10, 3);
        at += 12;
        WriteU32(payload, at, 0);
        WriteU32(payload, at + 4, 1);
        at += 8;
        WriteU32(payload, at, 0x00000004);
        WriteU32(payload, at + 4, 0);
        WriteU32(payload, at + 8, 4);
        WriteU32(payload, at + 12, 0);
        WriteU32(payload, at + 16, 2);
        WriteU32(payload, at + 20, 0);
        WriteU32(payload, at + 24, 0);
        WriteU32(payload, at + 28, 0x24);
        WriteU32(payload, at + 32, 0);
        WriteU32(payload, at + 36, 0);
        at += 40;
        WriteU32(payload, at, 0);
        WriteU32(payload, at + 4, 0);
        WriteU32(payload, at + 8, 0xFFFFFFFF);
        WriteU32(payload, at + 12, 0);
        WriteU32(payload, at + 16, 0);
        WriteU32(payload, at + 20, 0);
        return payload;
    }

    private static byte[] BuildSkinBody()
    {
        const int linkSize = 32;
        const int extraSize = 11;
        const ulong skeletonRoot = 0x1111;
        byte[] raw = BuildSkinPayload();
        byte[] block = new byte[LZ4Codec.MaximumOutputSize(raw.Length)];
        int written = LZ4Codec.Encode(raw, block);
        uint stored = (uint)(written + 8);
        byte[] header = new byte[0x33];
        WriteU64(header, 0, AssetClass.Skin);
        WriteU64(header, 8, SkinName);
        WriteU64(header, 0x10, SkinName);
        WriteU32(header, 0x24, linkSize);
        WriteU32(header, 0x28, (uint)raw.Length);
        WriteU32(header, 0x2C, stored);
        WriteU16(header, 0x30, 11);
        header[0x32] = 2;
        int payloadOffset = 0x33 + linkSize + extraSize;
        byte[] file = new byte[payloadOffset + stored];
        header.CopyTo(file, 0);
        WriteU32(file, 0x33 + 8, 6);
        WriteU32(file, 0x33 + 12, 1);
        WriteU64(file, 0x33 + 16, skeletonRoot);
        WriteU64(file, 0x33 + 24, skeletonRoot);
        WriteU32(file, payloadOffset, (uint)raw.Length);
        WriteU32(file, payloadOffset + 4, stored);
        block.AsSpan(0, written).CopyTo(file.AsSpan(payloadOffset + 8));
        return file;
    }

    private static byte[] BuildSkinPayload()
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        writer.Write(1u);
        writer.Write(0x2222UL);
        writer.Write(1u);
        writer.Write(1u);
        writer.Write(0x1111UL);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(1u);
        writer.Write(4u);
        writer.Write(12u);
        writer.Write(0x00200102u);
        writer.Write(0x2222UL);
        writer.Write(BuildRigid(4));
        writer.Write(new byte[60]);
        writer.Write(1u);
        writer.Write(0x2000UL);
        writer.Write(0);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] BuildRigid(int vertices)
    {
        byte[] data = new byte[vertices * 12];
        for (int v = 0; v < vertices; v++)
        {
            int at = v * 12;
            WriteU32(data, at, 0);
            WriteSingle(data, at + 8, 1f);
        }

        return data;
    }

    private static byte[] BuildSkeletonBody()
    {
        const int linkSize = 0;
        const int extraSize = SkeletonHead.ExtraSize;
        byte[] raw = new byte[4 + SkeletonData.BoneRecordSize];
        WriteU32(raw, 0, 1);
        int bone = 4;
        WriteU64(raw, bone + 0xC4, 0x2000);
        WriteU64(raw, bone + 0xCC, SkeletonName);
        WriteU32(raw, bone + 0x120, 0xFFFFFFFF);
        WriteU32(raw, bone + 0x124, 0xFFFFFFFF);
        WriteSingle(raw, bone + 0xD4, 1f);
        WriteSingle(raw, bone + 0xE8, 1f);
        WriteSingle(raw, bone + 0xFC, 1f);
        WriteSingle(raw, bone + 0x110, 1f);

        byte[] block = new byte[LZ4Codec.MaximumOutputSize(raw.Length)];
        int written = LZ4Codec.Encode(raw, block);
        uint stored = (uint)(written + 8);
        byte[] header = new byte[SkeletonHead.HeaderSize];
        WriteU64(header, 0, SkeletonHead.SkeletonClass);
        WriteU64(header, 8, SkeletonName);
        WriteU32(header, 0x24, linkSize);
        WriteU32(header, 0x28, (uint)raw.Length);
        WriteU32(header, 0x2C, stored);
        WriteU16(header, 0x30, 1);
        header[0x32] = 2;
        int payloadOffset = SkeletonHead.HeaderSize + linkSize + extraSize;
        byte[] file = new byte[payloadOffset + stored];
        header.CopyTo(file, 0);
        WriteU32(file, payloadOffset, (uint)raw.Length);
        WriteU32(file, payloadOffset + 4, stored);
        block.AsSpan(0, written).CopyTo(file.AsSpan(payloadOffset + 8));
        return file;
    }

    private static void WriteIndex(byte[] data, int offset, ushort value) =>
        WriteU16(data, offset, value);

    private static void WriteSingle(byte[] data, int offset, float value) =>
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value);

    private static void WriteU16(byte[] data, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);

    private static void WriteU32(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

    private static void WriteU64(byte[] data, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset), value);
}
