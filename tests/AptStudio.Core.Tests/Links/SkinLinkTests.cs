// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;
using AptStudio.Core.Links;
using AptStudio.Core.Skins;
using AptStudio.Core.Tests.IO;
using AptStudio.Core.Tests.Skins;
using AptStudio.Core.Textures;
using K4os.Compression.LZ4;

namespace AptStudio.Core.Tests.Links;

public sealed class SkinLinkTests
{
    private const int BodyOffset = 32;
    private const int LinkBytes = 0x18;
    private const int PayloadAt = BodyOffset + 0x33 + LinkBytes + 11;

    [Fact]
    public void ReadsLinksAndPartCount()
    {
        string path = WriteSkin(
            0x1234,
            new TestPart(2, 12, 0xAA, Array.Empty<ulong>(), SkinTestData.Rigid(2)),
            new TestPart(1, 12, 0xBB, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read);
            SkinLinkData data = SkinLinkReader.Read(
                stream, path, Row(0x1234, 1, RowSize(path)));

            Assert.Equal(2, data.MeshLinks.Count);
            Assert.Equal(0x1000UL, data.MeshLinks[0]);
            Assert.Equal(0x1001UL, data.MeshLinks[1]);
            Assert.Equal(2, data.PartCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsWrongClass()
    {
        string path = WriteSkin(0x1234, new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read);
            DpcEntry row = Row(0x1234, 1, RowSize(path)) with { ClassHash = 0x9999 };
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => SkinLinkReader.Read(stream, path, row));
            Assert.Contains("not Skin_Z", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsPartCountLargerThanMeshes()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12), 2);
        SkinHead head = SkinHead.Parse(SkinTestData.Header(1), "test");
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinLinkReader.ParseBody(head, body, "test"));
        Assert.Contains("part count 2", error.Message);
    }

    [Fact]
    public void RejectsZeroMeshCount()
    {
        byte[] body = new byte[8];
        SkinHead head = SkinHead.Parse(SkinTestData.Header(1), "test");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinLinkReader.ParseBody(head, body, "test"));

        Assert.Contains("mesh count 0", error.Message);
    }

    [Fact]
    public void RejectsZeroPartCount()
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(body, 1);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(4), 0x1000);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12), 0);
        SkinHead head = SkinHead.Parse(SkinTestData.Header(1), "test");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinLinkReader.ParseBody(head, body, "test"));

        Assert.Contains("part count 0", error.Message);
    }

    [Fact]
    public void IndexSharesMeshAcrossSkins()
    {
        string first = WriteSkin(0x100, new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        string second = WriteSkin(0x200, new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        try
        {
            AssetEntry one = Entry(first, 0x100);
            AssetEntry two = Entry(second, 0x200);
            SkinLinkIndex index = SkinLinkIndex.Build([one, two]);

            Assert.Empty(index.Failures);
            Assert.Equal(2, index.Entries.Count);
            Assert.Single(index.ByMesh);
            Assert.Equal(2, index.ByMesh[0x1000].Count);
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
        }
    }

    [Fact]
    public void RejectsShortStoredSize()
    {
        byte[] body = SkinTestData.Body(
            new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        byte[] header = SkinTestData.Header(
            0x1234, linkSize: LinkBytes, bodySize: (uint)body.Length, storedSize: 4);
        byte[] file = new byte[PayloadAt + 8];
        header.CopyTo(file, BodyOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(PayloadAt), (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(PayloadAt + 4), 4);
        string path = TempPath();
        File.WriteAllBytes(path, file);
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read);
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => SkinLinkReader.Read(
                    stream, path, Row(0x1234, 1, (uint)(file.Length - BodyOffset))));
            Assert.Contains("body sizes", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AcceptsBodyAtSkinCapThroughPolicy()
    {
        const uint stored = 200_000;
        SkinHead head = new(
            SkinHead.SkinClass,
            0x1234,
            0x1234,
            LinkBytes,
            ResourceLimits.SkinBodyBytes,
            stored,
            11,
            SkinStorage.Lz4);
        byte[] bytes = new byte[(int)head.TotalSize];
        TrackingStream stream = new(bytes);
        DpcEntry row = SkinFixture.Row(0x1234, 0, (uint)head.TotalSize);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinLinkReader.ReadWithHead(stream, "test.DPC", row, head));

        Assert.Contains("LZ4 prefix", error.Message);
        Assert.NotEmpty(stream.Reads);
    }

    [Fact]
    public void RejectsBodyAboveSkinCapBeforePayloadRead()
    {
        const uint stored = 200_000;
        SkinHead head = new(
            SkinHead.SkinClass,
            0x1234,
            0x1234,
            LinkBytes,
            ResourceLimits.SkinBodyBytes + 1,
            stored,
            11,
            SkinStorage.Lz4);
        byte[] bytes = new byte[(int)head.TotalSize];
        TrackingStream stream = new(bytes);
        DpcEntry row = SkinFixture.Row(0x1234, 0, (uint)head.TotalSize);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinLinkReader.ReadWithHead(stream, "test.DPC", row, head));

        Assert.Contains("cap", error.Message);
        Assert.Empty(stream.Reads);
    }

    [Fact]
    public void RejectsLz4OutputBeyondBlockBound()
    {
        const uint declared = 1_000_000;
        const uint stored = 16;
        byte[] file = new byte[PayloadAt + (int)stored];
        SkinTestData.Header(
            0x1234, linkSize: LinkBytes, bodySize: declared, storedSize: stored)
            .CopyTo(file, BodyOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(PayloadAt), declared);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(PayloadAt + 4), stored);
        using MemoryStream stream = new(file, writable: false);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => SkinLinkReader.Read(
                stream, "test.DPC", Row(0x1234, 1, (uint)(file.Length - BodyOffset))));

        Assert.Contains("block bound", error.Message);
        Assert.Contains("1000000", error.Message);
    }

    [Fact]
    public void RejectsShortHeaderRow()
    {
        string path = WriteSkin(
            0x1234, new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        try
        {
            byte[] file = File.ReadAllBytes(path);
            GuardedRowStream stream = new(file[BodyOffset..], BodyOffset, 50);

            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => SkinLinkReader.Read(stream, path, Row(0x1234, 1, 50)));

            Assert.Contains("row", error.Message);
            Assert.Equal(0, stream.Violations);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsPayloadPastRow()
    {
        string path = WriteSkin(
            0x1234, new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        try
        {
            byte[] file = File.ReadAllBytes(path);
            MemoryStream stream = new(file, writable: false);

            Assert.Throws<InvalidDataException>(
                () => SkinLinkReader.Read(
                    stream,
                    path,
                    Row(0x1234, 1, (uint)(file.Length - BodyOffset - 1))));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsWrappedLink()
    {
        string path = WriteSkin(
            0x1234,
            0x8000_0000,
            [new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1))]);
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read);
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => SkinLinkReader.Read(stream, path, Row(0x1234, 1, RowSize(path))));
            Assert.Contains("row", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void GuardCrossRowRead()
    {
        string path = WriteSkin(
            0x1234, new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        try
        {
            byte[] file = File.ReadAllBytes(path);
            byte[] row = file[BodyOffset..];
            byte[] poisoned = new byte[row.Length];
            Array.Fill(poisoned, (byte)0xAA);
            GuardedRowStream stream = new([.. row, .. poisoned], BodyOffset, row.Length - 1);

            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => SkinLinkReader.Read(
                    stream, path, Row(0x1234, 1, (uint)(row.Length - 1))));

            Assert.Contains("row", error.Message);
            Assert.Equal(0, stream.Violations);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void UnavailableOnlySkippedBeforeOpen()
    {
        string sentinel = TempPath();
        File.WriteAllBytes(sentinel, new byte[4]);
        using FileStream hold = new(sentinel, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            AssetEntry entry = new(
                "A.DPC",
                sentinel,
                false,
                Row(0x1234, 1, 4),
                null,
                "body is unavailable for this test");

            SkinLinkIndex index = SkinLinkIndex.Load([entry]);

            Assert.Empty(index.Entries);
            Assert.Empty(index.ByMesh);
            CatalogFailure failure = Assert.Single(index.Failures);
            Assert.Equal(CatalogFailureKind.Unavailable, failure.Kind);
            Assert.Contains("body is unavailable for this test", failure.Message);
            Assert.Contains("0x0000000000001234", failure.Message);
            Assert.DoesNotContain(
                "another process", failure.Message, StringComparison.OrdinalIgnoreCase);

            SkinLinkIndex built = SkinLinkIndex.Build([entry]);
            Assert.Empty(built.Entries);
            Assert.Empty(built.ByMesh);
            CatalogFailure builtFailure = Assert.Single(built.Failures);
            Assert.Equal(CatalogFailureKind.Unavailable, builtFailure.Kind);
            Assert.Contains("body is unavailable for this test", builtFailure.Message);
            Assert.Contains("0x0000000000001234", builtFailure.Message);
        }
        finally
        {
            hold.Dispose();
            File.Delete(sentinel);
        }
    }

    [Fact]
    public void AvailableDuplicateWins_UnavailableFirst()
    {
        string body = WriteSkin(
            0x1234, new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        try
        {
            uint size = RowSize(body);
            AssetEntry unavailable = new(
                "A.DPC", body, false, Row(0x1234, 1, size), null, "body is unavailable");
            AssetEntry available = new(
                "B.DPC", body, false, Row(0x1234, 1, size), null, null);

            SkinLinkIndex index = SkinLinkIndex.Load([unavailable, available]);

            Assert.Empty(index.Failures);
            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("B.DPC", entry.Row.ArchivePath);
            Assert.Equal("B.DPC", Assert.Single(entry.Occurrences).ArchivePath);
            Assert.Equal("B.DPC", Assert.Single(index.ByMesh[0x1000]).Row.ArchivePath);

            SkinLinkIndex built = SkinLinkIndex.Build([unavailable, available]);
            Assert.Empty(built.Failures);
            SkinLinkEntry builtEntry = Assert.Single(built.Entries);
            Assert.Equal("B.DPC", builtEntry.Row.ArchivePath);
            Assert.Equal("B.DPC", Assert.Single(builtEntry.Occurrences).ArchivePath);
            Assert.Equal("B.DPC", Assert.Single(built.ByMesh[0x1000]).Row.ArchivePath);
        }
        finally
        {
            File.Delete(body);
        }
    }

    [Fact]
    public void AvailableDuplicateWins_AvailableFirst()
    {
        string body = WriteSkin(
            0x1234, new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        try
        {
            uint size = RowSize(body);
            AssetEntry available = new(
                "A.DPC", body, false, Row(0x1234, 1, size), null, null);
            AssetEntry unavailable = new(
                "B.DPC", body, false, Row(0x1234, 1, size), null, "body is unavailable");

            SkinLinkIndex index = SkinLinkIndex.Load([available, unavailable]);

            Assert.Empty(index.Failures);
            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", entry.Row.ArchivePath);
            Assert.Equal("A.DPC", Assert.Single(entry.Occurrences).ArchivePath);
            Assert.Equal("A.DPC", Assert.Single(index.ByMesh[0x1000]).Row.ArchivePath);

            SkinLinkIndex built = SkinLinkIndex.Build([available, unavailable]);
            Assert.Empty(built.Failures);
            SkinLinkEntry builtEntry = Assert.Single(built.Entries);
            Assert.Equal("A.DPC", builtEntry.Row.ArchivePath);
            Assert.Equal("A.DPC", Assert.Single(builtEntry.Occurrences).ArchivePath);
            Assert.Equal("A.DPC", Assert.Single(built.ByMesh[0x1000]).Row.ArchivePath);
        }
        finally
        {
            File.Delete(body);
        }
    }

    [Fact]
    public void BuildKeepsValidSibling()
    {
        string valid = WriteSkin(
            0x1234, new TestPart(1, 12, 0, Array.Empty<ulong>(), SkinTestData.Rigid(1)));
        string missing = TempPath();
        try
        {
            AssetEntry unavailable = new(
                "BAD.DPC",
                missing,
                false,
                Row(0x9999, 1, 4),
                null,
                "missing body for this test");
            AssetEntry available = Entry(valid, 0x1234, "GOOD.DPC");

            SkinLinkIndex index = SkinLinkIndex.Build([unavailable, available]);

            Assert.Single(index.Entries);
            Assert.Equal("GOOD.DPC", index.Entries[0].Row.ArchivePath);
            CatalogFailure failure = Assert.Single(index.Failures);
            Assert.Equal(CatalogFailureKind.Unavailable, failure.Kind);
            Assert.Contains("missing body for this test", failure.Message);

            SkinLinkIndex loaded = SkinLinkIndex.Load([unavailable, available]);
            Assert.Single(loaded.Entries);
            Assert.Equal("GOOD.DPC", loaded.Entries[0].Row.ArchivePath);
            CatalogFailure loadedFailure = Assert.Single(loaded.Failures);
            Assert.Equal(CatalogFailureKind.Unavailable, loadedFailure.Kind);
            Assert.Contains("missing body for this test", loadedFailure.Message);
        }
        finally
        {
            File.Delete(valid);
        }
    }

    [Fact]
    public void OneDiagnosticPerUnavailableIdentity()
    {
        string missing = TempPath();
        AssetEntry first = new(
            "A.DPC", missing, false, Row(0x1234, 1, 4), null, "duplicate unavailable");
        AssetEntry second = first with { ArchivePath = "B.DPC" };
        AssetEntry third = first with { ArchivePath = "C.DPC" };

        SkinLinkIndex loaded = SkinLinkIndex.Load([first, second, third]);
        Assert.Empty(loaded.Entries);
        CatalogFailure loadedFailure = Assert.Single(loaded.Failures);
        AssertDiagnostic.Matches(
            loadedFailure,
            CatalogFailureKind.Unavailable,
            "A.DPC",
            0x1234,
            Path.GetFullPath(missing),
            32,
            "duplicate unavailable",
            "3 logical references");

        SkinLinkIndex built = SkinLinkIndex.Build([first, second, third]);
        Assert.Empty(built.Entries);
        CatalogFailure failure = Assert.Single(built.Failures);
        AssertDiagnostic.Matches(
            failure,
            CatalogFailureKind.Unavailable,
            "A.DPC",
            0x1234,
            Path.GetFullPath(missing),
            32,
            "duplicate unavailable",
            "3 logical references");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShorterDeclaredExtentDoesNotHideValidAlias(bool longerFirst)
    {
        const int padding = 40;
        SkinBody exact = SkinFixture.LinkFile(0x1234, [0x1000]);
        SkinBody padded = SkinFixture.LinkFile(0x1234, [0x1000], padding);
        Assert.Equal(exact.RequiredExtent, padded.RequiredExtent);
        Assert.Equal(exact.RequiredExtent + padding, padded.FullExtent);
        string path = TempPath();
        File.WriteAllBytes(path, padded.Bytes);
        try
        {
            uint shortSize = (uint)(exact.RequiredExtent - 1);
            AssetEntry shortFirst = SkinFixture.Entry("SHORT1.DPC", path, 0x1234, 0, shortSize);
            AssetEntry shortSecond = SkinFixture.Entry("SHORT2.DPC", path, 0x1234, 0, shortSize);
            AssetEntry longer = SkinFixture.Entry("LONG.DPC", path, 0x1234, 0, (uint)padded.FullExtent);
            AssetEntry[] rows = longerFirst
                ? [longer, shortFirst, shortSecond]
                : [shortFirst, shortSecond, longer];

            SkinLinkIndex index = SkinLinkIndex.Build(rows);

            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("LONG.DPC", entry.Row.ArchivePath);
            CatalogFailure failure = Assert.Single(index.Failures);
            AssertDiagnostic.Matches(
                failure,
                CatalogFailureKind.Conflict,
                rows[0].ArchivePath,
                0x1234,
                Path.GetFullPath(path),
                0,
                $"row extent {shortSize} < required {exact.RequiredExtent}",
                "SHORT1.DPC",
                "SHORT2.DPC");
            Assert.DoesNotContain(index.Failures, item => item.Kind == CatalogFailureKind.Read);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WrongNameDoesNotHideValidAlias(bool validFirst)
    {
        const int bodyOffset = 32;
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, SkinFixture.BodyAt(bodyOffset, body));
        try
        {
            uint size = (uint)body.RequiredExtent;
            AssetEntry wrongFirst = SkinFixture.Entry("WRONG1.DPC", path, 0x5678, 1, size);
            AssetEntry wrongSecond = SkinFixture.Entry("WRONG2.DPC", path, 0x5678, 1, size);
            AssetEntry valid = SkinFixture.Entry("VALID.DPC", path, 0x1234, 1, size);
            AssetEntry[] rows = validFirst
                ? [valid, wrongFirst, wrongSecond]
                : [wrongFirst, wrongSecond, valid];

            SkinLinkIndex index = SkinLinkIndex.Build(rows);

            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("VALID.DPC", entry.Row.ArchivePath);
            CatalogFailure failure = Assert.Single(index.Failures);
            AssertDiagnostic.Matches(
                failure,
                CatalogFailureKind.Conflict,
                rows[0].ArchivePath,
                0x1234,
                Path.GetFullPath(path),
                32,
                "0x0000000000005678",
                "WRONG1.DPC",
                "WRONG2.DPC");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("exact-beats-larger")]
    [InlineData("larger-beats-smaller")]
    [InlineData("exact-archive-then-ordinal")]
    public void RepresentativeOrdering(string scenario)
    {
        const int padding = 64;
        SkinBody exact = SkinFixture.LinkFile(0x1234, [0x1000]);
        SkinBody padded = SkinFixture.LinkFile(0x1234, [0x1000], padding);
        string path = TempPath();
        AssetEntry[] rows;
        string expectedArchive;
        uint expectedSize;
        switch (scenario)
        {
            case "exact-beats-larger":
                File.WriteAllBytes(path, padded.Bytes);
                rows =
                [
                    SkinFixture.Entry("A.DPC", path, 0x1234, 0, (uint)padded.FullExtent),
                    SkinFixture.Entry("B.DPC", path, 0x1234, 0, (uint)exact.RequiredExtent),
                ];
                expectedArchive = "B.DPC";
                expectedSize = (uint)exact.RequiredExtent;
                break;
            case "larger-beats-smaller":
                File.WriteAllBytes(path, padded.Bytes);
                rows =
                [
                    SkinFixture.Entry("A.DPC", path, 0x1234, 0, (uint)(exact.RequiredExtent + 1)),
                    SkinFixture.Entry("B.DPC", path, 0x1234, 0, (uint)padded.FullExtent),
                ];
                expectedArchive = "B.DPC";
                expectedSize = (uint)padded.FullExtent;
                break;
            case "exact-archive-then-ordinal":
                File.WriteAllBytes(path, exact.Bytes);
                rows =
                [
                    SkinFixture.Entry("b.DPC", path, 0x1234, 0, (uint)exact.RequiredExtent),
                    SkinFixture.Entry("A.DPC", path, 0x1234, 0, (uint)exact.RequiredExtent),
                    SkinFixture.Entry("a.dpc", path, 0x1234, 0, (uint)exact.RequiredExtent),
                ];
                expectedArchive = "A.DPC";
                expectedSize = (uint)exact.RequiredExtent;
                break;
            default:
                throw new InvalidOperationException($"Unknown scenario '{scenario}'.");
        }

        try
        {
            SkinLinkIndex index = SkinLinkIndex.Build(rows);

            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal(expectedArchive, entry.Row.ArchivePath);
            Assert.Equal(expectedSize, entry.Row.Row.CompressedSize);
            Assert.Empty(index.Failures);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EquivalentPathSpellingsPublishOneBody()
    {
        string root = Path.Combine(Path.GetTempPath(), "aptstudio-i2", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "body.dpc");
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            string full = Path.GetFullPath(path);
            string dot = Path.Combine(root, ".", "body.dpc");
            string slash = full.Replace('\\', '/');
            uint size = (uint)body.RequiredExtent;
            AssetEntry[] rows =
            [
                SkinFixture.Entry("A.DPC", full, 0x1234, 0, size),
                SkinFixture.Entry("B.DPC", dot, 0x1234, 0, size),
                SkinFixture.Entry("C.DPC", slash, 0x1234, 0, size),
            ];

            SkinLinkIndex index = SkinLinkIndex.Load(rows);

            Assert.Empty(index.Failures);
            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", entry.Row.ArchivePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CaseSensitiveDirectoryDistinguishesCaseVariantFiles()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Per-directory case sensitivity is only available on Windows.");
        }

        string root = Path.Combine(Path.GetTempPath(), "aptstudio-i2", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string command = CaseSensitiveDirectory.Enable(root);
            SkinBody lower = SkinFixture.LinkFile(0x1234, [0x2000]);
            SkinBody upper = SkinFixture.LinkFile(0x1234, [0x3000]);
            int length = Math.Max(lower.FullExtent, upper.FullExtent) + 16;
            byte[] lowerBytes = new byte[length];
            lower.Bytes.CopyTo(lowerBytes, 0);
            byte[] upperBytes = new byte[length];
            upper.Bytes.CopyTo(upperBytes, 0);
            string lowerPath = Path.Combine(root, "body.dpc");
            string upperPath = Path.Combine(root, "BODY.DPC");
            File.WriteAllBytes(lowerPath, lowerBytes);
            File.WriteAllBytes(upperPath, upperBytes);

            if (!File.Exists(lowerPath)
                || !File.Exists(upperPath)
                || new FileInfo(lowerPath).Length != length
                || new FileInfo(upperPath).Length != length
                || File.ReadAllBytes(lowerPath).AsSpan().SequenceEqual(File.ReadAllBytes(upperPath)))
            {
                throw new PlatformNotSupportedException(
                    $"{command} exited 0 but case-variant files were not distinct at '{root}'.");
            }

            SkinLinkIndex index = SkinLinkIndex.Load(
            [
                SkinFixture.Entry("A.DPC", lowerPath, 0x1234, 0, (uint)length),
                SkinFixture.Entry("B.DPC", upperPath, 0x1234, 0, (uint)length),
            ]);

            Assert.Empty(index.Failures);
            Assert.Equal(2, index.Entries.Count);
            Assert.Contains(0x2000UL, index.ByMesh.Keys);
            Assert.Contains(0x3000UL, index.ByMesh.Keys);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CancellationBeforeMaterializationStopsEnumeration()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        AssetEntry entry = SkinFixture.Entry(
            "A.DPC",
            Path.Combine(Path.GetTempPath(), "aptstudio-i2", "body.dpc"),
            0x1234,
            0,
            0x100);
        CountingEnumerable<AssetEntry> rows = new([entry]);
        CountingBodyOpener opener = new(_ => new MemoryStream(new byte[1], writable: false));

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinLinkIndex.LoadWithBodyOpener(
                rows, opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(0, rows.MoveNextCount);
        Assert.Equal(0, opener.Opens);
    }

    [Fact]
    public void CancellationDuringMaterializationStopsBeforeFullEnumeration()
    {
        using CancellationTokenSource cancellation = new();
        AssetEntry[] material = Enumerable.Range(0, 1000)
            .Select(index => SkinFixture.Entry(
                $"A{index}.DPC",
                Path.Combine(Path.GetTempPath(), "aptstudio-i2", $"body{index}.dpc"),
                0x1000 + (ulong)index,
                0,
                0x100))
            .ToArray();
        CountingEnumerable<AssetEntry> rows = new(
            material,
            move =>
            {
                if (move == 256)
                {
                    cancellation.Cancel();
                }
            });
        CountingBodyOpener opener = new(_ => new MemoryStream(new byte[1], writable: false));

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinLinkIndex.LoadWithBodyOpener(
                rows, opener.Factory, cancellationToken: cancellation.Token));

        Assert.InRange(rows.MoveNextCount, 256, 999);
        Assert.Equal(0, opener.Opens);
    }

    [Fact]
    public void CancellationBeforeBucketStopsAllUnavailableBucket()
    {
        using CancellationTokenSource cancellation = new();
        AssetEntry entry = SkinFixture.Entry(
            "A.DPC",
            Path.Combine(Path.GetTempPath(), "aptstudio-i2", "missing.dpc"),
            0x1234,
            0,
            4,
            bodyError: "body is unavailable");
        CountingEnumerable<AssetEntry> rows = new(
            [entry],
            move =>
            {
                if (move == 2)
                {
                    cancellation.Cancel();
                }
            });

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinLinkIndex.Load(rows, cancellationToken: cancellation.Token));

        Assert.Equal(2, rows.MoveNextCount);
    }

    [Fact]
    public void LoadAndBuildReturnSameIdentityResult()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            AssetEntry validFirst = SkinFixture.Entry("A.DPC", path, 0x1234, 0, size);
            AssetEntry validSecond = SkinFixture.Entry("B.DPC", path, 0x1234, 0, size);
            AssetEntry unavailable = SkinFixture.Entry(
                "C.DPC", path, 0x1234, 0, size, bodyError: "body is unavailable");
            AssetEntry wrongName = SkinFixture.Entry("D.DPC", path, 0x5678, 0, size);
            AssetEntry nonSkin = SkinFixture.Entry("E.DPC", path, 0x2222, 0, size, classHash: 0x9999);
            AssetEntry[] all = [validFirst, validSecond, unavailable, wrongName, nonSkin];
            AssetEntry[] skinOnly = [validFirst, validSecond, unavailable, wrongName];

            SkinLinkIndex loaded = SkinLinkIndex.Load(all);
            SkinLinkIndex built = SkinLinkIndex.Build(skinOnly);

            Assert.Equal(ProjectEntries(loaded), ProjectEntries(built));
            Assert.Equal(ProjectFailures(loaded), ProjectFailures(built));
            Assert.Equal(ProjectMesh(loaded), ProjectMesh(built));

            SkinLinkIndex builtAll = SkinLinkIndex.Build(all);
            CatalogFailure unsupported = Assert.Single(
                builtAll.Failures,
                failure => failure.Kind == CatalogFailureKind.Unsupported);
            Assert.Equal("E.DPC", unsupported.Path);
            Assert.Equal(built.Failures.Count + 1, builtAll.Failures.Count);
            Assert.Equal(ProjectEntries(built), ProjectEntries(builtAll));
            Assert.Equal(ProjectMesh(built), ProjectMesh(builtAll));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NonSkinRowIsUnsupportedWithoutOpen()
    {
        string sentinel = TempPath();
        File.WriteAllBytes(sentinel, new byte[4]);
        using FileStream hold = new(sentinel, FileMode.Open, FileAccess.Read, FileShare.None);
        string skinPath = TempPath();
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        File.WriteAllBytes(skinPath, body.Bytes);
        try
        {
            AssetEntry nonSkin = SkinFixture.Entry("BAD.DPC", sentinel, 0x2222, 0, 4, classHash: 0x9999);
            AssetEntry skin = SkinFixture.Entry(
                "GOOD.DPC", skinPath, 0x1234, 0, (uint)body.RequiredExtent);

            SkinLinkIndex index = SkinLinkIndex.Build([nonSkin, skin]);

            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("GOOD.DPC", entry.Row.ArchivePath);
            CatalogFailure failure = Assert.Single(index.Failures);
            Assert.Equal(CatalogFailureKind.Unsupported, failure.Kind);
            Assert.Equal("BAD.DPC", failure.Path);
            Assert.DoesNotContain(
                "another process", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(
                "sharing violation", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(index.Failures, item => item.Kind == CatalogFailureKind.Read);
        }
        finally
        {
            hold.Dispose();
            File.Delete(sentinel);
            File.Delete(skinPath);
        }
    }

    [Fact]
    public void StaleBeforeOpenSkipsOpen()
    {
        string sentinel = TempPath();
        File.WriteAllBytes(sentinel, new byte[4]);
        using FileStream hold = new(sentinel, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            SourceRevision stale = new(999, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            AssetEntry row = SkinFixture.Entry(
                "A.DPC", sentinel, 0x1234, 0, 4, revision: stale);

            SkinLinkIndex index = SkinLinkIndex.Build([row]);

            Assert.Empty(index.Entries);
            CatalogFailure failure = Assert.Single(index.Failures);
            Assert.Equal(CatalogFailureKind.Stale, failure.Kind);
            Assert.DoesNotContain(
                "another process", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(
                "sharing violation", failure.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            hold.Dispose();
            File.Delete(sentinel);
        }
    }

    [Fact]
    public void ConflictingRevisionsAreStale()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            SourceRevision matching = CaptureRevision(path);
            SourceRevision conflicting = matching with { Length = matching.Length + 1 };
            uint size = (uint)body.RequiredExtent;
            AssetEntry first = SkinFixture.Entry("A.DPC", path, 0x1234, 0, size, revision: matching);
            AssetEntry second = SkinFixture.Entry("B.DPC", path, 0x1234, 0, size, revision: conflicting);

            SkinLinkIndex index = SkinLinkIndex.Build([first, second]);

            Assert.Empty(index.Entries);
            CatalogFailure failure = Assert.Single(index.Failures);
            Assert.Equal(CatalogFailureKind.Stale, failure.Kind);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MixedNullRevisionIsAllowed()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            SourceRevision matching = CaptureRevision(path);
            uint size = (uint)body.RequiredExtent;
            SkinLinkIndex index = SkinLinkIndex.Load(
            [
                SkinFixture.Entry("A.DPC", path, 0x1234, 0, size),
                SkinFixture.Entry("B.DPC", path, 0x1234, 0, size, revision: matching),
            ]);

            Assert.Empty(index.Failures);
            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", entry.Row.ArchivePath);
            Assert.Equal(2, entry.Occurrences.Count);
            Assert.Equal(
                ["A.DPC", "B.DPC"],
                entry.Occurrences.Select(item => item.ArchivePath).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReturnedCollectionsAreFrozen()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            SkinLinkIndex index = SkinLinkIndex.Build(
            [
                SkinFixture.Entry("A.DPC", path, 0x1234, 0, size),
                SkinFixture.Entry("B.DPC", path, 0x5678, 0, size),
            ]);

            SkinLinkEntry entry = Assert.Single(index.Entries);
            CatalogFailure failure = Assert.Single(index.Failures);
            IList<SkinLinkEntry> entries = Assert.IsAssignableFrom<IList<SkinLinkEntry>>(
                index.Entries);
            Assert.True(entries.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => entries.Add(entry));
            IList<CatalogFailure> failures = Assert.IsAssignableFrom<IList<CatalogFailure>>(
                index.Failures);
            Assert.True(failures.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => failures.Add(failure));
            IDictionary<ulong, IReadOnlyList<SkinLinkEntry>> mesh =
                Assert.IsAssignableFrom<IDictionary<ulong, IReadOnlyList<SkinLinkEntry>>>(
                    index.ByMesh);
            Assert.True(mesh.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => mesh.Add(0xFFFF, new[] { entry }));
            IList<SkinLinkEntry> inner = Assert.IsAssignableFrom<IList<SkinLinkEntry>>(
                index.ByMesh[0x1000]);
            Assert.True(inner.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => inner.Add(entry));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadWithHeadUsesPassedHead()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        SkinHead head = SkinHead.Parse(
            body.Bytes.AsSpan(0, SkinFixture.HeaderSize), "test");
        Array.Clear(body.Bytes, 0, SkinFixture.HeaderSize);
        DpcEntry row = SkinFixture.Row(0x1234, 0, (uint)body.RequiredExtent);

        SkinLinkData data = SkinLinkReader.ReadWithHead(
            new MemoryStream(body.Bytes, writable: false), "test", row, head);

        Assert.Equal(head, data.Head);
        Assert.Equal(1, data.PartCount);
        Assert.Equal([0x1000UL], data.MeshLinks);

        using MemoryStream zeroHeader = new(body.Bytes, writable: false);
        Assert.Throws<InvalidDataException>(
            () => SkinLinkReader.Read(zeroHeader, "test", row));
    }

    [Fact]
    public void ValidAliasesAreRetainedAsOccurrences()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            string[] archives = ["b.DPC", "A.DPC", "a.dpc"];
            AssetEntry[] rows = archives
                .Select(archive => SkinFixture.Entry(archive, path, 0x1234, 0, size))
                .ToArray();

            SkinLinkIndex index = SkinLinkIndex.Build(rows);

            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", entry.Row.ArchivePath);
            Assert.Equal(
                ["A.DPC", "a.dpc", "b.DPC"],
                entry.Occurrences.Select(item => item.ArchivePath).ToArray());
            Assert.Single(index.ByMesh[0x1000]);
            Assert.Empty(index.Failures);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OccurrencesAreFrozen()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            SkinLinkIndex index = SkinLinkIndex.Build(
            [
                SkinFixture.Entry("A.DPC", path, 0x1234, 0, size),
                SkinFixture.Entry("B.DPC", path, 0x1234, 0, size),
            ]);

            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal(2, entry.Occurrences.Count);
            IList<AssetEntry> occurrences = Assert.IsAssignableFrom<IList<AssetEntry>>(
                entry.Occurrences);
            Assert.True(occurrences.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => occurrences.Add(occurrences[0]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EquivalentPathSpellingsOpenOnce()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string root = Path.Combine(Path.GetTempPath(), "aptstudio-i2", "spellings");
        string full = Path.Combine(root, "body.dpc");
        string dot = Path.Combine(root, ".", "body.dpc");
        string slash = full.Replace('\\', '/');
        CountingBodyOpener opener = new(_ => new MemoryStream(body.Bytes, writable: false));
        uint size = (uint)body.RequiredExtent;
        AssetEntry[] rows =
        [
            SkinFixture.Entry("A.DPC", full, 0x1234, 0, size),
            SkinFixture.Entry("B.DPC", dot, 0x1234, 0, size),
            SkinFixture.Entry("C.DPC", slash, 0x1234, 0, size),
        ];

        SkinLinkIndex index = SkinLinkIndex.LoadWithBodyOpener(rows, opener.Factory);

        Assert.Equal(1, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
        SkinLinkEntry entry = Assert.Single(index.Entries);
        Assert.Equal(3, entry.Occurrences.Count);
        Assert.Empty(index.Failures);
    }

    [Fact]
    public void CaseVariantPathsAreDistinctPhysicalBodies()
    {
        SkinBody lower = SkinFixture.LinkFile(0x1234, [0x2000]);
        SkinBody upper = SkinFixture.LinkFile(0x1234, [0x3000]);
        string root = Path.Combine(Path.GetTempPath(), "aptstudio-i2", Guid.NewGuid().ToString("N"));
        string lowerPath = Path.Combine(root, "body.dpc");
        string upperPath = Path.Combine(root, "BODY.DPC");
        CountingBodyOpener opener = new(path =>
        {
            byte[] bytes = StringComparer.Ordinal.Equals(path, lowerPath)
                ? lower.Bytes
                : StringComparer.Ordinal.Equals(path, upperPath)
                    ? upper.Bytes
                    : throw new InvalidOperationException($"Unexpected path '{path}'.");
            return new MemoryStream(bytes, writable: false);
        });
        AssetEntry[] rows =
        [
            SkinFixture.Entry("A.DPC", lowerPath, 0x1234, 0, (uint)lower.RequiredExtent),
            SkinFixture.Entry("B.DPC", upperPath, 0x1234, 0, (uint)upper.RequiredExtent),
        ];

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Equal(2, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
        Assert.Equal(2, index.Entries.Count);
        Assert.Contains(0x2000UL, index.ByMesh.Keys);
        Assert.Contains(0x3000UL, index.ByMesh.Keys);
        Assert.All(index.Entries, entry => Assert.Single(entry.Occurrences));
        Assert.Empty(index.Failures);
    }

    [Fact]
    public void OneProbeAndOneDecodePerBody()
    {
        const int bodyOffset = 32;
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        byte[] bytes = SkinFixture.BodyAt(bodyOffset, body);
        RecordingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new RecordingStream(
                bytes, bodyOffset, bodyOffset + SkinFixture.PayloadOffset, linkAt: -1);
            return recorded;
        });
        string path = TempPath();
        AssetEntry[] rows =
        [
            SkinFixture.Entry("A.DPC", path, 0x1234, 1, (uint)body.RequiredExtent),
            SkinFixture.Entry("B.DPC", path, 0x1234, 1, (uint)body.RequiredExtent),
        ];

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Single(index.Entries);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        RecordingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.Equal(1, stream.HeaderReads);
        Assert.Equal(1, stream.PayloadBlockReads);
        Assert.Equal(2, stream.PayloadReads);
    }

    [Fact]
    public void MultiOffsetSamePathReusesOneStream()
    {
        SkinBody first = SkinFixture.LinkFile(0x1234, [0x1000]);
        SkinBody second = SkinFixture.LinkFile(0x1234, [0x2000]);
        byte[] bytes = SkinFixture.Compose((0, first), (128, second));
        string path = Path.Combine(Path.GetTempPath(), "aptstudio-i2", "multi-offset.dpc");
        TrackingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new TrackingStream(bytes);
            return recorded;
        });
        AssetEntry[] rows =
        [
            SkinFixture.Entry("A.DPC", path, 0x1234, 0, (uint)first.RequiredExtent),
            SkinFixture.Entry("B.DPC", path, 0x1234, 4, (uint)second.RequiredExtent),
        ];

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Equal(2, index.Entries.Count);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.Single(stream.Reads, read =>
            read.Position == 0 && read.Count == SkinFixture.HeaderSize);
        Assert.Single(stream.Reads, read =>
            read.Position == 128 && read.Count == SkinFixture.HeaderSize);
        Assert.Single(stream.Reads, read => read.Position == SkinFixture.PayloadOffset);
        Assert.Single(stream.Reads, read => read.Position == 128 + SkinFixture.PayloadOffset);
        Assert.Single(stream.Reads, read => read.Position == SkinFixture.PayloadOffset + 8);
        Assert.Single(stream.Reads, read => read.Position == 128 + SkinFixture.PayloadOffset + 8);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(10000)]
    public void PeakOpenHandlesStayAtOne(int count)
    {
        Dictionary<string, byte[]> files = new(StringComparer.Ordinal);
        AssetEntry[] rows = new AssetEntry[count];
        for (int position = 0; position < count; position++)
        {
            ulong name = 0x1000 + (ulong)position;
            SkinBody body = SkinFixture.LinkFile(name, [0x100000 + (ulong)position]);
            string path = Path.Combine(
                Path.GetTempPath(), "aptstudio-i2", "peak", $"{position}.dpc");
            files.Add(path, body.Bytes);
            rows[position] = SkinFixture.Entry(
                $"A{position}.DPC", path, name, 0, (uint)body.RequiredExtent);
        }

        CountingBodyOpener opener = new(path =>
            new MemoryStream(files[path], writable: false));
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(rows, opener.Factory);
        watch.Stop();

        Assert.True(
            index.Entries.Count == count,
            $"Expected {count} entries, got {index.Entries.Count} after "
            + $"{watch.ElapsedMilliseconds} ms.");
        Assert.Equal(count, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
    }

    [Fact]
    public void CancellationAfterProbeDisposesHandle()
    {
        const int bodyOffset = 32;
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        byte[] bytes = SkinFixture.BodyAt(bodyOffset, body);
        using CancellationTokenSource cancellation = new();
        TrackingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new CancelOnReadStream(
                bytes, bodyOffset + SkinFixture.HeaderSize, cancellation);
            return recorded;
        });
        AssetEntry row = SkinFixture.Entry(
            "A.DPC", TempPath(), 0x1234, 1, (uint)body.RequiredExtent);

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinLinkIndex.BuildWithBodyOpener(
                [row], opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.Single(stream.Reads, read =>
            read.Position == bodyOffset && read.Count == SkinFixture.HeaderSize);
        Assert.DoesNotContain(stream.Reads, read =>
            read.Position >= bodyOffset + SkinFixture.PayloadOffset);
    }

    [Fact]
    public void CancellationAfterDecodePublishesNothing()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        int stored = body.RequiredExtent - SkinFixture.PayloadOffset;
        long payloadAt = SkinFixture.PayloadOffset;
        using CancellationTokenSource cancellation = new();
        TrackingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new CancelOnReadStream(body.Bytes, payloadAt + stored, cancellation);
            return recorded;
        });
        AssetEntry row = SkinFixture.Entry(
            "A.DPC", TempPath(), 0x1234, 0, (uint)body.RequiredExtent);

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinLinkIndex.BuildWithBodyOpener(
                [row], opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.Single(stream.Reads, read => read.Position == payloadAt + 8);
    }

    [Fact]
    public void UnexpectedReadExceptionDisposesHandle()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        InvalidOperationException boom = new("boom");
        ThrowingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new ThrowingStream(body.Bytes, 2, boom);
            return recorded;
        });
        AssetEntry row = SkinFixture.Entry(
            "A.DPC", TempPath(), 0x1234, 0, (uint)body.RequiredExtent);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(
            () => SkinLinkIndex.BuildWithBodyOpener([row], opener.Factory));

        Assert.Same(boom, thrown);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public void LoadAndBuildReturnSameOccurrenceOrder()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            AssetEntry[] rows =
            [
                SkinFixture.Entry("b.DPC", path, 0x1234, 0, size),
                SkinFixture.Entry("A.DPC", path, 0x1234, 0, size),
                SkinFixture.Entry("a.dpc", path, 0x1234, 0, size),
                SkinFixture.Entry("D.DPC", path, 0x1234, 0, size, bodyError: "body is unavailable"),
                SkinFixture.Entry("E.DPC", path, 0x5678, 0, size),
            ];

            SkinLinkIndex loaded = SkinLinkIndex.Load(rows);
            SkinLinkIndex built = SkinLinkIndex.Build(rows);

            Assert.Equal(ProjectOccurrences(loaded), ProjectOccurrences(built));
            Assert.Equal(ProjectMeshOccurrences(loaded), ProjectMeshOccurrences(built));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PostDecodeStaleDiscardsEntry()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string revisionPath = TempPath();
        File.WriteAllBytes(revisionPath, new byte[16]);
        try
        {
            SourceRevision revision = CaptureRevision(revisionPath);
            DateTime changed = revision.LastWriteTimeUtc.AddMinutes(1);
            MutatingStream? recorded = null;
            CountingBodyOpener opener = new(_ =>
            {
                recorded = new MutatingStream(
                    body.Bytes,
                    3,
                    () => File.SetLastWriteTimeUtc(revisionPath, changed));
                return recorded;
            });
            AssetEntry row = SkinFixture.Entry(
                "A.DPC",
                revisionPath,
                0x1234,
                0,
                (uint)body.RequiredExtent,
                revision: revision);

            SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener([row], opener.Factory);

            Assert.Empty(index.Entries);
            CatalogFailure failure = Assert.Single(index.Failures);
            Assert.Equal(CatalogFailureKind.Stale, failure.Kind);
            Assert.Equal(1, opener.Opens);
            Assert.Equal(0, opener.Active);
            Assert.False(revision.Matches(revisionPath));
            TrackingStream stream = recorded ?? throw new InvalidOperationException(
                "The body opener was not called.");
            Assert.True(stream.IsDisposed);
        }
        finally
        {
            File.Delete(revisionPath);
        }
    }

    [Fact]
    public void UnavailableAliasRevisionDoesNotSuppressValidBody()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            SourceRevision stale = new(
                size + 123, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            AssetEntry available = SkinFixture.Entry("A.DPC", path, 0x1234, 0, size);
            AssetEntry unavailable = SkinFixture.Entry(
                "B.DPC",
                path,
                0x1234,
                0,
                size,
                bodyError: "body is unavailable",
                revision: stale);

            SkinLinkIndex index = SkinLinkIndex.Build([available, unavailable]);

            Assert.Empty(index.Failures);
            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", entry.Row.ArchivePath);
            Assert.Equal("A.DPC", Assert.Single(entry.Occurrences).ArchivePath);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void UnavailableAliasRevisionDoesNotStaleAfterRead()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            SourceRevision revision = CaptureRevision(path);
            DateTime changed = revision.LastWriteTimeUtc.AddMinutes(1);
            MutatingStream? recorded = null;
            CountingBodyOpener opener = new(_ =>
            {
                recorded = new MutatingStream(
                    body.Bytes,
                    3,
                    () => File.SetLastWriteTimeUtc(path, changed));
                return recorded;
            });
            AssetEntry available = SkinFixture.Entry(
                "A.DPC", path, 0x1234, 0, (uint)body.RequiredExtent);
            AssetEntry unavailable = SkinFixture.Entry(
                "B.DPC",
                path,
                0x1234,
                0,
                (uint)body.RequiredExtent,
                bodyError: "body is unavailable",
                revision: revision);

            SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(
                [available, unavailable], opener.Factory);

            Assert.Empty(index.Failures);
            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", entry.Row.ArchivePath);
            Assert.Equal(1, opener.Opens);
            Assert.Equal(0, opener.Active);
            Assert.False(revision.Matches(path));
            TrackingStream stream = recorded ?? throw new InvalidOperationException(
                "The body opener was not called.");
            Assert.True(stream.IsDisposed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ConflictKeepsSamePathStreamOpen()
    {
        SkinBody first = SkinFixture.LinkFile(0x1234, [0x1000]);
        SkinBody second = SkinFixture.LinkFile(0x1234, [0x2000]);
        byte[] bytes = SkinFixture.Compose((0, first), (128, second));
        string path = Path.Combine(
            Path.GetTempPath(), "aptstudio-i2", "conflict-same-path.dpc");
        TrackingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new TrackingStream(bytes);
            return recorded;
        });
        AssetEntry[] rows =
        [
            SkinFixture.Entry("A.DPC", path, 0x1234, 0, (uint)first.RequiredExtent),
            SkinFixture.Entry("CONFLICT.DPC", path, 0x5678, 0, (uint)first.RequiredExtent),
            SkinFixture.Entry("B.DPC", path, 0x1234, 4, (uint)second.RequiredExtent),
        ];

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Equal(2, index.Entries.Count);
        CatalogFailure failure = Assert.Single(index.Failures);
        Assert.Equal(CatalogFailureKind.Conflict, failure.Kind);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
        _ = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
    }

    [Fact]
    public void ThrowingDisposeDoesNotReplacePrimaryException()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        InvalidOperationException boom = new("boom");
        IOException disposeFailure = new("dispose failed");
        ThrowingDisposeStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new ThrowingDisposeStream(body.Bytes, 2, boom, disposeFailure);
            return recorded;
        });
        AssetEntry row = SkinFixture.Entry(
            "A.DPC", TempPath(), 0x1234, 0, (uint)body.RequiredExtent);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(
            () => SkinLinkIndex.BuildWithBodyOpener([row], opener.Factory));

        Assert.Same(boom, thrown);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public void InvalidBodyPathIsUnsupportedWithoutOpen()
    {
        AssetEntry row = SkinFixture.Entry(
            "A.DPC", "relative\\body.dpc", 0x1234, 0, 0x100);
        CountingBodyOpener opener = new(
            _ => throw new InvalidOperationException("A body with an invalid key must not open."));

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener([row], opener.Factory);

        Assert.Empty(index.Entries);
        Assert.Equal(0, opener.Opens);
        CatalogFailure failure = Assert.Single(index.Failures);
        Assert.Equal(CatalogFailureKind.Unsupported, failure.Kind);
        Assert.Contains("not fully qualified", failure.Message);
    }

    [Fact]
    public void EntriesFollowFirstInputOrdinal()
    {
        SkinBody bodyA = SkinFixture.LinkFile(0x1234, [0x1000]);
        SkinBody bodyB = SkinFixture.LinkFile(0x1234, [0x2000]);
        string root = Path.Combine(Path.GetTempPath(), "aptstudio-i2", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string pathA = Path.Combine(root, "a.dpc");
        string pathB = Path.Combine(root, "b.dpc");
        File.WriteAllBytes(pathA, bodyA.Bytes);
        File.WriteAllBytes(pathB, bodyB.Bytes);
        try
        {
            uint sizeA = (uint)bodyA.RequiredExtent;
            uint sizeB = (uint)bodyB.RequiredExtent;
            AssetEntry[] rows =
            [
                SkinFixture.Entry("B1.DPC", pathB, 0x1234, 0, sizeB),
                SkinFixture.Entry("A1.DPC", pathA, 0x1234, 0, sizeA),
                SkinFixture.Entry("B2.DPC", pathB, 0x1234, 0, sizeB),
                SkinFixture.Entry("A2.DPC", pathA, 0x1234, 0, sizeA),
            ];

            SkinLinkIndex index = SkinLinkIndex.Build(rows);

            Assert.Equal(
                ["B1.DPC", "A1.DPC"],
                index.Entries.Select(entry => entry.Row.ArchivePath).ToArray());
            Assert.Equal(
                ["B1.DPC", "B2.DPC"],
                index.Entries[0].Occurrences.Select(item => item.ArchivePath).ToArray());
            Assert.Equal(
                ["A1.DPC", "A2.DPC"],
                index.Entries[1].Occurrences.Select(item => item.ArchivePath).ToArray());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OversizedAliasIsExcludedFromOccurrences(bool paddedValid, bool validFirst)
    {
        const int padding = 40;
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000], paddedValid ? padding : 0);
        Assert.Equal(
            paddedValid ? body.RequiredExtent + padding : body.RequiredExtent,
            body.FullExtent);
        uint streamLength = (uint)body.FullExtent;
        uint validSize = (uint)body.FullExtent;
        uint oversizedSize = (uint)(body.FullExtent + 40);
        string path = TempPath();
        AssetEntry valid = SkinFixture.Entry("VALID.DPC", path, 0x1234, 0, validSize);
        AssetEntry oversized = SkinFixture.Entry(
            "OVERSIZED.DPC", path, 0x1234, 0, oversizedSize);
        AssetEntry[] rows = validFirst ? [valid, oversized] : [oversized, valid];
        CountingBodyOpener opener = new(_ => new MemoryStream(body.Bytes, writable: false));

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(rows, opener.Factory);

        SkinLinkEntry entry = Assert.Single(index.Entries);
        Assert.Equal("VALID.DPC", entry.Row.ArchivePath);
        Assert.Equal(validSize, entry.Row.Row.CompressedSize);
        Assert.Equal([0x1000UL], entry.Links.MeshLinks);
        Assert.Single(entry.Occurrences);
        Assert.Equal("VALID.DPC", entry.Occurrences[0].ArchivePath);
        CatalogFailure failure = Assert.Single(index.Failures);
        AssertDiagnostic.Matches(
            failure,
            CatalogFailureKind.Conflict,
            rows[0].ArchivePath,
            0x1234,
            Path.GetFullPath(path),
            0,
            "OVERSIZED.DPC",
            $"{oversizedSize}",
            $"{streamLength}");
        Assert.DoesNotContain($"row extent {oversizedSize} < required", failure.Message);
        Assert.DoesNotContain(index.Failures, item => item.Kind == CatalogFailureKind.Read);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OversizedAliasAtNonzeroBodyOffsetIsExcluded(bool validFirst)
    {
        const int bodyOffset = 32;
        const uint offsetUnits = 1;
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        byte[] bytes = SkinFixture.BodyAt(bodyOffset, body);
        Assert.Equal(bodyOffset + body.RequiredExtent, bytes.Length);
        uint validSize = (uint)body.RequiredExtent;
        uint oversizedSize = validSize + 1;
        Assert.Equal(bytes.Length + 1, bodyOffset + (int)oversizedSize);
        string path = TempPath();
        AssetEntry valid = SkinFixture.Entry("VALID.DPC", path, 0x1234, offsetUnits, validSize);
        AssetEntry oversized = SkinFixture.Entry(
            "OVERSIZED.DPC", path, 0x1234, offsetUnits, oversizedSize);
        AssetEntry[] rows = validFirst ? [valid, oversized] : [oversized, valid];
        CountingBodyOpener opener = new(_ => new MemoryStream(bytes, writable: false));

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(rows, opener.Factory);

        SkinLinkEntry entry = Assert.Single(index.Entries);
        Assert.Equal("VALID.DPC", entry.Row.ArchivePath);
        Assert.Equal(validSize, entry.Row.Row.CompressedSize);
        Assert.Equal([0x1000UL], entry.Links.MeshLinks);
        Assert.Single(entry.Occurrences);
        Assert.Equal("VALID.DPC", entry.Occurrences[0].ArchivePath);
        CatalogFailure failure = Assert.Single(index.Failures);
        AssertDiagnostic.Matches(
            failure,
            CatalogFailureKind.Conflict,
            rows[0].ArchivePath,
            0x1234,
            Path.GetFullPath(path),
            bodyOffset,
            "OVERSIZED.DPC",
            $"{oversizedSize}",
            $"{bytes.Length}");
        Assert.DoesNotContain($"row extent {oversizedSize} < required", failure.Message);
        Assert.DoesNotContain(index.Failures, item => item.Kind == CatalogFailureKind.Read);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
    }

    [Fact]
    public void AllOversizedCandidatesConflictWithoutRead()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        uint firstSize = (uint)(body.FullExtent + 40);
        uint secondSize = (uint)(body.FullExtent + 64);
        string path = TempPath();
        TrackingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new TrackingStream(body.Bytes);
            return recorded;
        });
        AssetEntry[] rows =
        [
            SkinFixture.Entry("BIG1.DPC", path, 0x1234, 0, firstSize),
            SkinFixture.Entry("BIG2.DPC", path, 0x1234, 0, secondSize),
        ];

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Empty(index.Entries);
        CatalogFailure failure = Assert.Single(index.Failures);
        AssertDiagnostic.Matches(
            failure,
            CatalogFailureKind.Conflict,
            rows[0].ArchivePath,
            0x1234,
            Path.GetFullPath(path),
            0,
            "BIG1.DPC",
            "BIG2.DPC",
            $"{firstSize}",
            $"{secondSize}",
            $"{body.Bytes.Length}");
        Assert.DoesNotContain($"row extent {firstSize} < required", failure.Message);
        Assert.DoesNotContain($"row extent {secondSize} < required", failure.Message);
        Assert.DoesNotContain(index.Failures, item => item.Kind == CatalogFailureKind.Read);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.DoesNotContain(stream.Reads, read => read.Position >= SkinFixture.PayloadOffset);
    }

    [Fact]
    public void ExactRowEndingAtStreamLengthIsValid()
    {
        const int bodyOffset = 32;
        const uint offsetUnits = 1;
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        byte[] bytes = SkinFixture.BodyAt(bodyOffset, body);
        Assert.Equal(bodyOffset + body.RequiredExtent, bytes.Length);
        CountingBodyOpener opener = new(_ => new MemoryStream(bytes, writable: false));
        string path = TempPath();
        AssetEntry row = SkinFixture.Entry(
            "EXACT.DPC", path, 0x1234, offsetUnits, (uint)body.RequiredExtent);

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener([row], opener.Factory);

        SkinLinkEntry entry = Assert.Single(index.Entries);
        Assert.Equal("EXACT.DPC", entry.Row.ArchivePath);
        Assert.Equal([0x1000UL], entry.Links.MeshLinks);
        Assert.Single(entry.Occurrences);
        Assert.Empty(index.Failures);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
    }

    [Fact]
    public void NullRevisionDoesNotBypassPhysicalExtent()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string revisionPath = TempPath();
        File.WriteAllBytes(revisionPath, new byte[body.FullExtent + 200]);
        try
        {
            SourceRevision revision = CaptureRevision(revisionPath);
            uint validSize = (uint)body.RequiredExtent;
            uint oversizedSize = (uint)(body.FullExtent + 40);
            AssetEntry valid = SkinFixture.Entry(
                "VALID.DPC", revisionPath, 0x1234, 0, validSize, revision: revision);
            AssetEntry oversized = SkinFixture.Entry(
                "OVERSIZED.DPC", revisionPath, 0x1234, 0, oversizedSize);
            CountingBodyOpener opener = new(_ => new MemoryStream(body.Bytes, writable: false));

            SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(
                [valid, oversized], opener.Factory);

            SkinLinkEntry entry = Assert.Single(index.Entries);
            Assert.Equal("VALID.DPC", entry.Row.ArchivePath);
            Assert.Equal([0x1000UL], entry.Links.MeshLinks);
            Assert.Single(entry.Occurrences);
            CatalogFailure failure = Assert.Single(index.Failures);
            AssertDiagnostic.Matches(
                failure,
                CatalogFailureKind.Conflict,
                valid.ArchivePath,
                0x1234,
                Path.GetFullPath(revisionPath),
                0,
                "OVERSIZED.DPC",
                $"{oversizedSize}",
                $"{body.Bytes.Length}");
            Assert.DoesNotContain($"row extent {oversizedSize} < required", failure.Message);
            Assert.DoesNotContain(index.Failures, item => item.Kind == CatalogFailureKind.Read);
            Assert.Equal(1, opener.Opens);
            Assert.Equal(0, opener.Active);
        }
        finally
        {
            File.Delete(revisionPath);
        }
    }

    [Fact]
    public void RequiredMinimumConflictIsStillReported()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        uint firstSize = (uint)(body.RequiredExtent - 1);
        uint secondSize = (uint)(body.RequiredExtent - 2);
        string path = TempPath();
        AssetEntry[] rows =
        [
            SkinFixture.Entry("SHORT1.DPC", path, 0x1234, 0, firstSize),
            SkinFixture.Entry("SHORT2.DPC", path, 0x1234, 0, secondSize),
        ];
        CountingBodyOpener opener = new(_ => new MemoryStream(body.Bytes, writable: false));

        SkinLinkIndex index = SkinLinkIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Empty(index.Entries);
        CatalogFailure failure = Assert.Single(index.Failures);
        AssertDiagnostic.Matches(
            failure,
            CatalogFailureKind.Conflict,
            rows[0].ArchivePath,
            0x1234,
            Path.GetFullPath(path),
            0,
            $"row extent {firstSize} < required {body.RequiredExtent}",
            $"row extent {secondSize} < required {body.RequiredExtent}");
        Assert.DoesNotContain(index.Failures, item => item.Kind == CatalogFailureKind.Read);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
    }

    [Fact]
    public void ProgressCancellationOnFinalUnavailableBucketPublishesNothing()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        string root = Path.Combine(Path.GetTempPath(), "aptstudio-i2", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string aPath = Path.GetFullPath(Path.Combine(root, "a.dpc"));
        string bPath = Path.GetFullPath(Path.Combine(root, "b.dpc"));
        try
        {
            Assert.True(StringComparer.Ordinal.Compare(aPath, bPath) < 0);
            using CancellationTokenSource cancellation = new();
            CountingBodyOpener opener = new(path =>
            {
                if (!StringComparer.Ordinal.Equals(path, aPath))
                {
                    throw new InvalidOperationException($"Unexpected path '{path}'.");
                }

                return new MemoryStream(body.Bytes, writable: false);
            });
            AssetEntry[] rows =
            [
                SkinFixture.Entry("A.DPC", aPath, 0x1234, 0, (uint)body.RequiredExtent),
                SkinFixture.Entry(
                    "B.DPC", bPath, 0x1234, 0, 4, bodyError: "body is unavailable"),
            ];
            FinalBucketProgress progress = new(cancellation);

            Assert.ThrowsAny<OperationCanceledException>(
                () => SkinLinkIndex.BuildWithBodyOpener(
                    rows, opener.Factory, progress, cancellation.Token));

            Assert.Equal(1, opener.Opens);
            Assert.Equal(0, opener.Active);
            Assert.Equal([aPath], opener.Paths.ToArray());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CancellationAfterCaughtOpenFailurePublishesNothing()
    {
        using CancellationTokenSource cancellation = new();
        CountingBodyOpener opener = new(_ =>
        {
            cancellation.Cancel();
            throw new IOException("open cancelled then failed");
        });
        AssetEntry row = SkinFixture.Entry("A.DPC", TempPath(), 0x1234, 0, 0x100);

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinLinkIndex.BuildWithBodyOpener(
                [row], opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        Assert.Single(opener.Paths);
    }

    [Fact]
    public void CancellationOnFinalEnumeratedMovePublishesNothing()
    {
        const int count = 300;
        using CancellationTokenSource cancellation = new();
        AssetEntry[] material = Enumerable.Range(0, count)
            .Select(index => SkinFixture.Entry(
                $"A{index}.DPC",
                Path.Combine(Path.GetTempPath(), "aptstudio-i2", $"non-skin-{index}.dpc"),
                0x1000 + (ulong)index,
                0,
                0x100,
                classHash: 0x9999))
            .ToArray();
        CountingEnumerable<AssetEntry> rows = new(
            material,
            move =>
            {
                if (move == count + 1)
                {
                    cancellation.Cancel();
                }
            });
        CountingBodyOpener opener = new(
            _ => throw new InvalidOperationException("A non-skin row must not open."));

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinLinkIndex.BuildWithBodyOpener(
                rows, opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(count + 1, rows.MoveNextCount);
        Assert.Equal(0, opener.Opens);
    }

    [Fact]
    public void CancellationAfterLastBodyDisposalPublishesNothing()
    {
        SkinBody body = SkinFixture.LinkFile(0x1234, [0x1000]);
        using CancellationTokenSource cancellation = new();
        TrackingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new CancelOnDisposeStream(body.Bytes, cancellation);
            return recorded;
        });
        AssetEntry row = SkinFixture.Entry(
            "A.DPC", TempPath(), 0x1234, 0, (uint)body.RequiredExtent);

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinLinkIndex.BuildWithBodyOpener(
                [row], opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.True(stream.IsDisposed);
    }

    private static (string Archive, string Occurrences)[] ProjectOccurrences(
        SkinLinkIndex index) =>
        index.Entries
            .Select(entry => (
                entry.Row.ArchivePath,
                string.Join(',', entry.Occurrences.Select(item => item.ArchivePath))))
            .ToArray();

    private static (ulong Key, string Occurrences)[] ProjectMeshOccurrences(
        SkinLinkIndex index) =>
        index.ByMesh
            .OrderBy(pair => pair.Key)
            .Select(pair => (
                pair.Key,
                string.Join(';', pair.Value.Select(entry =>
                    string.Join(',', entry.Occurrences.Select(item => item.ArchivePath))))))
            .ToArray();

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }

    private static (string Archive, ulong Name, uint Size, int Parts, string Links)[] ProjectEntries(
        SkinLinkIndex index) =>
        index.Entries
            .Select(entry => (
                entry.Row.ArchivePath,
                entry.Row.NameHash,
                entry.Row.Row.CompressedSize,
                entry.Links.PartCount,
                string.Join(',', entry.Links.MeshLinks)))
            .ToArray();

    private static (string Path, CatalogFailureKind Kind, string Message)[] ProjectFailures(
        SkinLinkIndex index) =>
        index.Failures
            .Select(failure => (failure.Path, failure.Kind, failure.Message))
            .ToArray();

    private static (ulong Key, string Entries)[] ProjectMesh(SkinLinkIndex index) =>
        index.ByMesh
            .OrderBy(pair => pair.Key)
            .Select(pair => (
                pair.Key,
                string.Join(',', pair.Value.Select(entry => entry.Row.ArchivePath))))
            .ToArray();

    private static DpcEntry Row(ulong name, uint offset, uint compressedSize) => new(
        name, SkinHead.SkinClass, name, offset, compressedSize, 0, 0, 0, 0);

    private static AssetEntry Entry(
        string path, ulong name, string? archive = null, string? bodyError = null) =>
        new(
            archive ?? path,
            path,
            false,
            Row(name, 1, RowSize(path)),
            null,
            bodyError);

    private static uint RowSize(string path) =>
        (uint)(new FileInfo(path).Length - BodyOffset);

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), $"aptstudio-skin-{Guid.NewGuid():N}.bin");

    private static string WriteSkin(ulong name, params TestPart[] parts) =>
        WriteSkin(name, LinkBytes, parts);

    private static string WriteSkin(ulong name, uint headerLink, TestPart[] parts)
    {
        byte[] body = SkinTestData.Body(parts);
        byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
        int written = LZ4Codec.Encode(body, block);
        uint stored = (uint)(written + 8);
        byte[] header = SkinTestData.Header(
            name, linkSize: headerLink, bodySize: (uint)body.Length, storedSize: stored);
        byte[] file = new byte[PayloadAt + (int)stored];
        header.CopyTo(file, BodyOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(PayloadAt), (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(PayloadAt + 4), stored);
        block.AsSpan(0, written).CopyTo(file.AsSpan(PayloadAt + 8));
        string path = TempPath();
        File.WriteAllBytes(path, file);
        return path;
    }

    private sealed class FinalBucketProgress : IProgress<CatalogProgress>
    {
        private readonly CancellationTokenSource _cancellation;

        public FinalBucketProgress(CancellationTokenSource cancellation) =>
            _cancellation = cancellation;

        public void Report(CatalogProgress value)
        {
            if (value.Index == value.Total)
            {
                _cancellation.Cancel();
            }
        }
    }

    private sealed class CancelOnDisposeStream : TrackingStream
    {
        private readonly CancellationTokenSource _cancellation;

        public CancelOnDisposeStream(byte[] bytes, CancellationTokenSource cancellation)
            : base(bytes) => _cancellation = cancellation;

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _cancellation.Cancel();
            }
        }
    }
}
