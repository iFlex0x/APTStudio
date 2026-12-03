// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Links;
using AptStudio.Core.Skins;
using AptStudio.Core.Tests.Skins;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Links;

public sealed class SkinSkeletonIndexTests
{
    [Fact]
    public void BuildsSkeletonIndex()
    {
        string path = SkinObject(0xAA);
        try
        {
            SkinSkeletonIndex index = SkinSkeletonIndex.Build([Entry(path, "A.DPC")]);

            Assert.Single(index.Entries);
            Assert.Equal(1, index.BoundCount);
            Assert.Equal(0, index.NoSkeleton);
            Assert.Equal(6u, index.Entries[0].Kind);
            Assert.Single(index.BySkeleton[0xAA]);
            Assert.Empty(index.Failures);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CountsMeshOnlyBodies()
    {
        string path = SkinObject(0);
        try
        {
            SkinSkeletonIndex index = SkinSkeletonIndex.Build([Entry(path, "A.DPC")]);

            Assert.Single(index.Entries);
            Assert.Equal(0, index.BoundCount);
            Assert.Equal(1, index.NoSkeleton);
            Assert.Empty(index.BySkeleton);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DedupesByBody()
    {
        string path = SkinObject(0xAA);
        try
        {
            SkinSkeletonIndex index = SkinSkeletonIndex.Load(
                [Entry(path, "A.DPC"), Entry(path, "B.DPC")]);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", use.Row.ArchivePath);
            Assert.Equal(
                ["A.DPC", "B.DPC"],
                use.Occurrences.Select(item => item.ArchivePath).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RecordsFailure()
    {
        string path = TempPath();
        File.WriteAllBytes(path, new byte[0x80]);
        try
        {
            SkinSkeletonIndex index = SkinSkeletonIndex.Build([Entry(path, "A.DPC")]);

            Assert.Empty(index.Entries);
            Assert.Single(index.Failures);
            Assert.Equal(CatalogFailureKind.Read, index.Failures[0].Kind);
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
            SkinSkeletonIndex index = SkinSkeletonIndex.Load(
                [Entry(sentinel, "A.DPC", 0x1234, "body is unavailable for this test")]);

            Assert.Empty(index.Entries);
            Assert.Empty(index.BySkeleton);
            Assert.Equal(0, index.NoSkeleton);
            CatalogFailure failure = Assert.Single(index.Failures);
            Assert.Equal(CatalogFailureKind.Unavailable, failure.Kind);
            Assert.Contains("body is unavailable for this test", failure.Message);
            Assert.Contains("0x0000000000001234", failure.Message);
            Assert.DoesNotContain(
                "another process", failure.Message, StringComparison.OrdinalIgnoreCase);

            SkinSkeletonIndex built = SkinSkeletonIndex.Build(
                [Entry(sentinel, "A.DPC", 0x1234, "body is unavailable for this test")]);
            Assert.Empty(built.Entries);
            Assert.Empty(built.BySkeleton);
            Assert.Equal(0, built.NoSkeleton);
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
        string body = SkinObject(0xAA);
        try
        {
            AssetEntry unavailable = Entry(
                body, "A.DPC", 0x1234, "body is unavailable");
            AssetEntry available = Entry(body, "B.DPC");

            SkinSkeletonIndex index = SkinSkeletonIndex.Load([unavailable, available]);

            Assert.Empty(index.Failures);
            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("B.DPC", use.Row.ArchivePath);
            Assert.Equal("B.DPC", Assert.Single(use.Occurrences).ArchivePath);
            Assert.Equal("B.DPC", Assert.Single(index.BySkeleton[0xAA]).Row.ArchivePath);
            Assert.Equal(0, index.NoSkeleton);

            SkinSkeletonIndex built = SkinSkeletonIndex.Build([unavailable, available]);
            Assert.Empty(built.Failures);
            SkinSkeletonUse builtUse = Assert.Single(built.Entries);
            Assert.Equal("B.DPC", builtUse.Row.ArchivePath);
            Assert.Equal("B.DPC", Assert.Single(builtUse.Occurrences).ArchivePath);
            Assert.Equal("B.DPC", Assert.Single(built.BySkeleton[0xAA]).Row.ArchivePath);
            Assert.Equal(0, built.NoSkeleton);
        }
        finally
        {
            File.Delete(body);
        }
    }

    [Fact]
    public void AvailableDuplicateWins_AvailableFirst()
    {
        string body = SkinObject(0xAA);
        try
        {
            AssetEntry available = Entry(body, "A.DPC");
            AssetEntry unavailable = Entry(
                body, "B.DPC", 0x1234, "body is unavailable");

            SkinSkeletonIndex index = SkinSkeletonIndex.Load([available, unavailable]);

            Assert.Empty(index.Failures);
            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", use.Row.ArchivePath);
            Assert.Equal("A.DPC", Assert.Single(use.Occurrences).ArchivePath);
            Assert.Equal("A.DPC", Assert.Single(index.BySkeleton[0xAA]).Row.ArchivePath);
            Assert.Equal(0, index.NoSkeleton);

            SkinSkeletonIndex built = SkinSkeletonIndex.Build([available, unavailable]);
            Assert.Empty(built.Failures);
            SkinSkeletonUse builtUse = Assert.Single(built.Entries);
            Assert.Equal("A.DPC", builtUse.Row.ArchivePath);
            Assert.Equal("A.DPC", Assert.Single(builtUse.Occurrences).ArchivePath);
            Assert.Equal("A.DPC", Assert.Single(built.BySkeleton[0xAA]).Row.ArchivePath);
            Assert.Equal(0, built.NoSkeleton);
        }
        finally
        {
            File.Delete(body);
        }
    }

    [Fact]
    public void BuildKeepsValidSibling()
    {
        string valid = SkinObject(0xAA);
        string missing = TempPath();
        try
        {
            AssetEntry unavailable = Entry(
                missing, "BAD.DPC", 0x9999, "missing body for this test");
            AssetEntry available = Entry(valid, "GOOD.DPC");

            SkinSkeletonIndex index = SkinSkeletonIndex.Build([unavailable, available]);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("GOOD.DPC", use.Row.ArchivePath);
            Assert.Single(index.BySkeleton[0xAA]);
            Assert.Equal(0, index.NoSkeleton);
            CatalogFailure failure = Assert.Single(index.Failures);
            Assert.Equal(CatalogFailureKind.Unavailable, failure.Kind);
            Assert.Contains("missing body for this test", failure.Message);

            SkinSkeletonIndex loaded = SkinSkeletonIndex.Load([unavailable, available]);
            Assert.Single(loaded.Entries);
            Assert.Equal("GOOD.DPC", loaded.Entries[0].Row.ArchivePath);
            Assert.Single(loaded.BySkeleton[0xAA]);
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
            "A.DPC",
            missing,
            false,
            Row(0x1234, 4),
            null,
            "duplicate unavailable");
        AssetEntry second = first with { ArchivePath = "B.DPC" };
        AssetEntry third = first with { ArchivePath = "C.DPC" };

        SkinSkeletonIndex loaded = SkinSkeletonIndex.Load([first, second, third]);
        Assert.Empty(loaded.Entries);
        Assert.Empty(loaded.BySkeleton);
        Assert.Equal(0, loaded.NoSkeleton);
        CatalogFailure loadedFailure = Assert.Single(loaded.Failures);
        AssertDiagnostic.Matches(
            loadedFailure,
            CatalogFailureKind.Unavailable,
            "A.DPC",
            0x1234,
            Path.GetFullPath(missing),
            0,
            "duplicate unavailable",
            "3 logical references");

        SkinSkeletonIndex built = SkinSkeletonIndex.Build([first, second, third]);
        Assert.Empty(built.Entries);
        Assert.Empty(built.BySkeleton);
        Assert.Equal(0, built.NoSkeleton);
        CatalogFailure failure = Assert.Single(built.Failures);
        AssertDiagnostic.Matches(
            failure,
            CatalogFailureKind.Unavailable,
            "A.DPC",
            0x1234,
            Path.GetFullPath(missing),
            0,
            "duplicate unavailable",
            "3 logical references");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShorterDeclaredExtentDoesNotHideValidBinding(bool longerFirst)
    {
        const int padding = 40;
        SkinBody exact = SkinFixture.SkeletonFile(0xAA);
        SkinBody padded = SkinFixture.SkeletonFile(0xAA, padding);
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

            SkinSkeletonIndex index = SkinSkeletonIndex.Build(rows);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("LONG.DPC", use.Row.ArchivePath);
            Assert.Equal(0xAAUL, use.SkeletonRoot);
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
    public void WrongNameDoesNotHideValidBinding(bool validFirst)
    {
        const int bodyOffset = 64;
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        string path = TempPath();
        File.WriteAllBytes(path, SkinFixture.BodyAt(bodyOffset, body));
        try
        {
            uint size = (uint)body.RequiredExtent;
            AssetEntry wrongFirst = SkinFixture.Entry("WRONG1.DPC", path, 0x5678, 2, size);
            AssetEntry wrongSecond = SkinFixture.Entry("WRONG2.DPC", path, 0x5678, 2, size);
            AssetEntry valid = SkinFixture.Entry("VALID.DPC", path, 0x1234, 2, size);
            AssetEntry[] rows = validFirst
                ? [valid, wrongFirst, wrongSecond]
                : [wrongFirst, wrongSecond, valid];

            SkinSkeletonIndex index = SkinSkeletonIndex.Build(rows);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("VALID.DPC", use.Row.ArchivePath);
            CatalogFailure failure = Assert.Single(index.Failures);
            AssertDiagnostic.Matches(
                failure,
                CatalogFailureKind.Conflict,
                rows[0].ArchivePath,
                0x1234,
                Path.GetFullPath(path),
                64,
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
    [InlineData("exact-beats-padded")]
    [InlineData("larger-beats-smaller")]
    [InlineData("exact-archive-then-ordinal")]
    public void RepresentativeUsesHeaderPlusLinkExtent(string scenario)
    {
        const int padding = 64;
        SkinBody exact = SkinFixture.SkeletonFile(0xAA);
        SkinBody padded = SkinFixture.SkeletonFile(0xAA, padding);
        string path = TempPath();
        AssetEntry[] rows;
        string expectedArchive;
        uint expectedSize;
        switch (scenario)
        {
            case "exact-beats-padded":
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
            SkinSkeletonIndex index = SkinSkeletonIndex.Build(rows);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal(expectedArchive, use.Row.ArchivePath);
            Assert.Equal(expectedSize, use.Row.Row.CompressedSize);
            Assert.Empty(index.Failures);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EquivalentPathSpellingsPublishOneBinding()
    {
        string root = Path.Combine(Path.GetTempPath(), "aptstudio-i2", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "body.dpc");
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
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

            SkinSkeletonIndex index = SkinSkeletonIndex.Load(rows);

            Assert.Empty(index.Failures);
            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", use.Row.ArchivePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CaseSensitiveDirectoryDistinguishesCaseVariantBindings()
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
            SkinBody lower = SkinFixture.SkeletonFile(0xAA);
            SkinBody upper = SkinFixture.SkeletonFile(0xBB);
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

            SkinSkeletonIndex index = SkinSkeletonIndex.Load(
            [
                SkinFixture.Entry("A.DPC", lowerPath, 0x1234, 0, (uint)length),
                SkinFixture.Entry("B.DPC", upperPath, 0x1234, 0, (uint)length),
            ]);

            Assert.Empty(index.Failures);
            Assert.Equal(2, index.Entries.Count);
            Assert.Contains(0xAAUL, index.BySkeleton.Keys);
            Assert.Contains(0xBBUL, index.BySkeleton.Keys);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(256)]
    public void CancellationDuringMaterializationStopsEnumeration(int cancelAt)
    {
        using CancellationTokenSource cancellation = new();
        if (cancelAt == 0)
        {
            cancellation.Cancel();
        }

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
                if (move == cancelAt)
                {
                    cancellation.Cancel();
                }
            });
        CountingBodyOpener opener = new(_ => new MemoryStream(new byte[1], writable: false));

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinSkeletonIndex.LoadWithBodyOpener(
                rows, opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(0, opener.Opens);
        if (cancelAt == 0)
        {
            Assert.Equal(0, rows.MoveNextCount);
        }
        else
        {
            Assert.InRange(rows.MoveNextCount, 256, 999);
        }
    }

    [Fact]
    public void LoadAndBuildReturnSameIdentityResult()
    {
        SkinBody skeleton = SkinFixture.SkeletonFile(0xAA);
        SkinBody meshOnly = SkinFixture.SkeletonFile(0);
        string skeletonPath = TempPath();
        string meshOnlyPath = TempPath();
        File.WriteAllBytes(skeletonPath, skeleton.Bytes);
        File.WriteAllBytes(meshOnlyPath, meshOnly.Bytes);
        try
        {
            uint skeletonSize = (uint)skeleton.RequiredExtent;
            uint meshOnlySize = (uint)meshOnly.RequiredExtent;
            AssetEntry validFirst = SkinFixture.Entry("A.DPC", skeletonPath, 0x1234, 0, skeletonSize);
            AssetEntry validSecond = SkinFixture.Entry("B.DPC", skeletonPath, 0x1234, 0, skeletonSize);
            AssetEntry unavailable = SkinFixture.Entry(
                "C.DPC", skeletonPath, 0x1234, 0, skeletonSize, bodyError: "body is unavailable");
            AssetEntry wrongName = SkinFixture.Entry("D.DPC", skeletonPath, 0x5678, 0, skeletonSize);
            AssetEntry meshFirst = SkinFixture.Entry("F.DPC", meshOnlyPath, 0x1234, 0, meshOnlySize);
            AssetEntry meshSecond = SkinFixture.Entry("G.DPC", meshOnlyPath, 0x1234, 0, meshOnlySize);
            AssetEntry nonSkin = SkinFixture.Entry(
                "E.DPC", skeletonPath, 0x2222, 0, skeletonSize, classHash: 0x9999);
            AssetEntry[] all =
                [validFirst, validSecond, unavailable, wrongName, meshFirst, meshSecond, nonSkin];
            AssetEntry[] skinOnly =
                [validFirst, validSecond, unavailable, wrongName, meshFirst, meshSecond];

            SkinSkeletonIndex loaded = SkinSkeletonIndex.Load(all);
            SkinSkeletonIndex built = SkinSkeletonIndex.Build(skinOnly);

            Assert.Equal(ProjectEntries(loaded), ProjectEntries(built));
            Assert.Equal(ProjectFailures(loaded), ProjectFailures(built));
            Assert.Equal(ProjectBySkeleton(loaded), ProjectBySkeleton(built));
            Assert.Equal(loaded.NoSkeleton, built.NoSkeleton);
            Assert.Equal(loaded.BoundCount, built.BoundCount);

            SkinSkeletonIndex builtAll = SkinSkeletonIndex.Build(all);
            CatalogFailure unsupported = Assert.Single(
                builtAll.Failures,
                failure => failure.Kind == CatalogFailureKind.Unsupported);
            Assert.Equal("E.DPC", unsupported.Path);
            Assert.Equal(built.Failures.Count + 1, builtAll.Failures.Count);
            Assert.Equal(ProjectEntries(built), ProjectEntries(builtAll));
            Assert.Equal(ProjectBySkeleton(built), ProjectBySkeleton(builtAll));
            Assert.Equal(built.NoSkeleton, builtAll.NoSkeleton);
            Assert.Equal(built.BoundCount, builtAll.BoundCount);
        }
        finally
        {
            File.Delete(skeletonPath);
            File.Delete(meshOnlyPath);
        }
    }

    [Fact]
    public void NonSkinRowIsUnsupportedWithoutOpen()
    {
        string sentinel = TempPath();
        File.WriteAllBytes(sentinel, new byte[4]);
        using FileStream hold = new(sentinel, FileMode.Open, FileAccess.Read, FileShare.None);
        string skinPath = TempPath();
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        File.WriteAllBytes(skinPath, body.Bytes);
        try
        {
            AssetEntry nonSkin = SkinFixture.Entry("BAD.DPC", sentinel, 0x2222, 0, 4, classHash: 0x9999);
            AssetEntry skin = SkinFixture.Entry(
                "GOOD.DPC", skinPath, 0x1234, 0, (uint)body.RequiredExtent);

            SkinSkeletonIndex index = SkinSkeletonIndex.Build([nonSkin, skin]);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("GOOD.DPC", use.Row.ArchivePath);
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

            SkinSkeletonIndex index = SkinSkeletonIndex.Build([row]);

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
    public void ReturnedCollectionsAreFrozen()
    {
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            SkinSkeletonIndex index = SkinSkeletonIndex.Build(
            [
                SkinFixture.Entry("A.DPC", path, 0x1234, 0, size),
                SkinFixture.Entry("B.DPC", path, 0x5678, 0, size),
            ]);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            CatalogFailure failure = Assert.Single(index.Failures);
            IList<SkinSkeletonUse> entries = Assert.IsAssignableFrom<IList<SkinSkeletonUse>>(
                index.Entries);
            Assert.True(entries.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => entries.Add(use));
            IList<CatalogFailure> failures = Assert.IsAssignableFrom<IList<CatalogFailure>>(
                index.Failures);
            Assert.True(failures.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => failures.Add(failure));
            IDictionary<ulong, IReadOnlyList<SkinSkeletonUse>> bySkeleton =
                Assert.IsAssignableFrom<IDictionary<ulong, IReadOnlyList<SkinSkeletonUse>>>(
                    index.BySkeleton);
            Assert.True(bySkeleton.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => bySkeleton.Add(0xFFFF, new[] { use }));
            IList<SkinSkeletonUse> inner = Assert.IsAssignableFrom<IList<SkinSkeletonUse>>(
                index.BySkeleton[0xAA]);
            Assert.True(inner.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => inner.Add(use));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NoSkeletonCountsBodiesNotAliases()
    {
        SkinBody body = SkinFixture.SkeletonFile(0);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            SkinSkeletonIndex index = SkinSkeletonIndex.Build(
            [
                SkinFixture.Entry("A.DPC", path, 0x1234, 0, size),
                SkinFixture.Entry("B.DPC", path, 0x1234, 0, size),
            ]);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal(0UL, use.SkeletonRoot);
            Assert.Equal(1, index.NoSkeleton);
            Assert.Equal(0, index.BoundCount);
            Assert.Empty(index.BySkeleton);
            Assert.Empty(index.Failures);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ValidAliasesAreRetainedAsOccurrences()
    {
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            string[] archives = ["b.DPC", "A.DPC", "a.dpc"];
            AssetEntry[] rows = archives
                .Select(archive => SkinFixture.Entry(archive, path, 0x1234, 0, size))
                .ToArray();

            SkinSkeletonIndex index = SkinSkeletonIndex.Build(rows);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("A.DPC", use.Row.ArchivePath);
            Assert.Equal(
                ["A.DPC", "a.dpc", "b.DPC"],
                use.Occurrences.Select(item => item.ArchivePath).ToArray());
            Assert.Single(index.BySkeleton[0xAA]);
            Assert.Equal(0, index.NoSkeleton);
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
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        string path = TempPath();
        File.WriteAllBytes(path, body.Bytes);
        try
        {
            uint size = (uint)body.RequiredExtent;
            SkinSkeletonIndex index = SkinSkeletonIndex.Build(
            [
                SkinFixture.Entry("A.DPC", path, 0x1234, 0, size),
                SkinFixture.Entry("B.DPC", path, 0x1234, 0, size),
            ]);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal(2, use.Occurrences.Count);
            IList<AssetEntry> occurrences = Assert.IsAssignableFrom<IList<AssetEntry>>(
                use.Occurrences);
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
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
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

        SkinSkeletonIndex index = SkinSkeletonIndex.LoadWithBodyOpener(rows, opener.Factory);

        Assert.Equal(1, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
        SkinSkeletonUse use = Assert.Single(index.Entries);
        Assert.Equal(3, use.Occurrences.Count);
        Assert.Empty(index.Failures);
    }

    [Fact]
    public void CaseVariantPathsAreDistinctPhysicalBindings()
    {
        SkinBody lower = SkinFixture.SkeletonFile(0xAA);
        SkinBody upper = SkinFixture.SkeletonFile(0xBB);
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

        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Equal(2, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
        Assert.Equal(2, index.Entries.Count);
        Assert.Contains(0xAAUL, index.BySkeleton.Keys);
        Assert.Contains(0xBBUL, index.BySkeleton.Keys);
        Assert.All(index.Entries, use => Assert.Single(use.Occurrences));
        Assert.Empty(index.Failures);
    }

    [Fact]
    public void OneProbeAndOneBindingReadPerBody()
    {
        const int bodyOffset = 32;
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        byte[] bytes = SkinFixture.BodyAt(bodyOffset, body);
        RecordingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new RecordingStream(
                bytes, bodyOffset, long.MaxValue, bodyOffset + SkinFixture.HeaderSize);
            return recorded;
        });
        string path = TempPath();
        AssetEntry[] rows =
        [
            SkinFixture.Entry("A.DPC", path, 0x1234, 1, (uint)body.RequiredExtent),
            SkinFixture.Entry("B.DPC", path, 0x1234, 1, (uint)body.RequiredExtent),
        ];

        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Single(index.Entries);
        Assert.Equal(1, opener.Opens);
        RecordingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.Equal(1, stream.HeaderReads);
        Assert.Equal(1, stream.LinkReads);
        Assert.Equal(0, stream.PayloadReads);
    }

    [Fact]
    public void MultiOffsetSamePathReusesOneStream()
    {
        SkinBody first = SkinFixture.SkeletonFile(0xAA);
        SkinBody second = SkinFixture.SkeletonFile(0xBB);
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

        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(rows, opener.Factory);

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
        Assert.Single(stream.Reads, read => read.Position == SkinFixture.HeaderSize);
        Assert.Single(stream.Reads, read => read.Position == 128 + SkinFixture.HeaderSize);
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
            ulong root = 0x1000 + (ulong)position;
            SkinBody body = SkinFixture.SkeletonFile(root);
            string path = Path.Combine(
                Path.GetTempPath(), "aptstudio-i2", "peak", $"{position}.dpc");
            files.Add(path, body.Bytes);
            rows[position] = SkinFixture.Entry(
                $"A{position}.DPC", path, 0x1234, 0, (uint)body.RequiredExtent);
        }

        CountingBodyOpener opener = new(path =>
            new MemoryStream(files[path], writable: false));
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(rows, opener.Factory);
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
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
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
            () => SkinSkeletonIndex.BuildWithBodyOpener(
                [row], opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.Single(stream.Reads, read =>
            read.Position == bodyOffset && read.Count == SkinFixture.HeaderSize);
        Assert.DoesNotContain(stream.Reads, read =>
            read.Position == bodyOffset + SkinFixture.HeaderSize);
    }

    [Fact]
    public void CancellationAfterDecodePublishesNothing()
    {
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        long linkAt = SkinFixture.HeaderSize;
        int linkSize = body.RequiredExtent - SkinFixture.HeaderSize;
        using CancellationTokenSource cancellation = new();
        TrackingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new CancelOnReadStream(body.Bytes, linkAt + linkSize, cancellation);
            return recorded;
        });
        AssetEntry row = SkinFixture.Entry(
            "A.DPC", TempPath(), 0x1234, 0, (uint)body.RequiredExtent);

        Assert.ThrowsAny<OperationCanceledException>(
            () => SkinSkeletonIndex.BuildWithBodyOpener(
                [row], opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.Single(stream.Reads, read => read.Position == linkAt);
    }

    [Fact]
    public void UnexpectedReadExceptionDisposesHandle()
    {
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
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
            () => SkinSkeletonIndex.BuildWithBodyOpener([row], opener.Factory));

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
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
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

            SkinSkeletonIndex loaded = SkinSkeletonIndex.Load(rows);
            SkinSkeletonIndex built = SkinSkeletonIndex.Build(rows);

            Assert.Equal(ProjectOccurrences(loaded), ProjectOccurrences(built));
            Assert.Equal(ProjectSkeletonOccurrences(loaded), ProjectSkeletonOccurrences(built));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PostDecodeStaleDiscardsEntry()
    {
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        string revisionPath = TempPath();
        File.WriteAllBytes(revisionPath, new byte[16]);
        try
        {
            FileStream captured = new(
                revisionPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using (captured)
            {
                Assert.True(SourceRevision.TryCapture(
                    captured, revisionPath, out SourceRevision revision));
                DateTime changed = revision.LastWriteTimeUtc.AddMinutes(1);
                MutatingStream? recorded = null;
                CountingBodyOpener opener = new(_ =>
                {
                    recorded = new MutatingStream(
                        body.Bytes,
                        2,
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

                SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(
                    [row], opener.Factory);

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
        }
        finally
        {
            File.Delete(revisionPath);
        }
    }

    [Fact]
    public void UnavailableBucketKeepsSamePathStreamOpen()
    {
        SkinBody first = SkinFixture.SkeletonFile(0xAA);
        SkinBody second = SkinFixture.SkeletonFile(0xBB);
        byte[] bytes = SkinFixture.Compose((0, first), (128, second));
        string path = Path.Combine(
            Path.GetTempPath(), "aptstudio-i2", "unavailable-same-path.dpc");
        TrackingStream? recorded = null;
        CountingBodyOpener opener = new(_ =>
        {
            recorded = new TrackingStream(bytes);
            return recorded;
        });
        AssetEntry[] rows =
        [
            SkinFixture.Entry("A.DPC", path, 0x1234, 0, (uint)first.RequiredExtent),
            SkinFixture.Entry("U.DPC", path, 0x1234, 2, 4, bodyError: "body is unavailable"),
            SkinFixture.Entry("B.DPC", path, 0x1234, 4, (uint)second.RequiredExtent),
        ];

        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Equal(2, index.Entries.Count);
        CatalogFailure failure = Assert.Single(index.Failures);
        Assert.Equal(CatalogFailureKind.Unavailable, failure.Kind);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(1, opener.Peak);
        Assert.Equal(0, opener.Active);
        Assert.Equal(0, index.NoSkeleton);
        _ = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
    }

    [Fact]
    public void EntriesFollowFirstInputOrdinal()
    {
        SkinBody bodyA = SkinFixture.SkeletonFile(0xAA);
        SkinBody bodyB = SkinFixture.SkeletonFile(0xBB);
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

            SkinSkeletonIndex index = SkinSkeletonIndex.Build(rows);

            Assert.Equal(
                ["B1.DPC", "A1.DPC"],
                index.Entries.Select(use => use.Row.ArchivePath).ToArray());
            Assert.Equal(
                ["B1.DPC", "B2.DPC"],
                index.Entries[0].Occurrences.Select(item => item.ArchivePath).ToArray());
            Assert.Equal(
                ["A1.DPC", "A2.DPC"],
                index.Entries[1].Occurrences.Select(item => item.ArchivePath).ToArray());
            Assert.Equal(0xBBUL, index.Entries[0].SkeletonRoot);
            Assert.Equal(0xAAUL, index.Entries[1].SkeletonRoot);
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
        SkinBody body = SkinFixture.SkeletonFile(0xAA, paddedValid ? padding : 0);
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

        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(rows, opener.Factory);

        SkinSkeletonUse use = Assert.Single(index.Entries);
        Assert.Equal("VALID.DPC", use.Row.ArchivePath);
        Assert.Equal(0xAAUL, use.SkeletonRoot);
        Assert.Equal(6u, use.Kind);
        Assert.Equal(validSize, use.Row.Row.CompressedSize);
        Assert.Single(use.Occurrences);
        Assert.Equal("VALID.DPC", use.Occurrences[0].ArchivePath);
        Assert.Single(index.BySkeleton[0xAA]);
        Assert.Equal(0, index.NoSkeleton);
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
        const int bodyOffset = 64;
        const uint offsetUnits = 2;
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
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

        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(rows, opener.Factory);

        SkinSkeletonUse use = Assert.Single(index.Entries);
        Assert.Equal("VALID.DPC", use.Row.ArchivePath);
        Assert.Equal(0xAAUL, use.SkeletonRoot);
        Assert.Equal(6u, use.Kind);
        Assert.Equal(validSize, use.Row.Row.CompressedSize);
        Assert.Single(use.Occurrences);
        Assert.Equal("VALID.DPC", use.Occurrences[0].ArchivePath);
        Assert.Single(index.BySkeleton[0xAA]);
        Assert.Equal(0, index.NoSkeleton);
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
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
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

        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Empty(index.Entries);
        Assert.Empty(index.BySkeleton);
        Assert.Equal(0, index.NoSkeleton);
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
        Assert.DoesNotContain(stream.Reads, read => read.Position >= SkinFixture.HeaderSize);
    }

    [Fact]
    public void ExactBindingEndingAtStreamLengthIsValid()
    {
        const int bodyOffset = 64;
        const uint offsetUnits = 2;
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        byte[] bytes = SkinFixture.BodyAt(bodyOffset, body);
        Assert.Equal(bodyOffset + body.RequiredExtent, bytes.Length);
        CountingBodyOpener opener = new(_ => new MemoryStream(bytes, writable: false));
        string path = TempPath();
        AssetEntry row = SkinFixture.Entry(
            "EXACT.DPC", path, 0x1234, offsetUnits, (uint)body.RequiredExtent);

        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener([row], opener.Factory);

        SkinSkeletonUse use = Assert.Single(index.Entries);
        Assert.Equal("EXACT.DPC", use.Row.ArchivePath);
        Assert.Equal(0xAAUL, use.SkeletonRoot);
        Assert.Equal(6u, use.Kind);
        Assert.Single(use.Occurrences);
        Assert.Equal(0, index.NoSkeleton);
        Assert.Empty(index.Failures);
        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
    }

    [Fact]
    public void NullRevisionDoesNotBypassPhysicalExtent()
    {
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        string revisionPath = TempPath();
        File.WriteAllBytes(revisionPath, new byte[body.FullExtent + 200]);
        try
        {
            SourceRevision revision;
            using (FileStream stream = new(
                revisionPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Assert.True(SourceRevision.TryCapture(stream, revisionPath, out revision));
            }

            uint validSize = (uint)body.RequiredExtent;
            uint oversizedSize = (uint)(body.FullExtent + 40);
            AssetEntry valid = SkinFixture.Entry(
                "VALID.DPC", revisionPath, 0x1234, 0, validSize, revision: revision);
            AssetEntry oversized = SkinFixture.Entry(
                "OVERSIZED.DPC", revisionPath, 0x1234, 0, oversizedSize);
            CountingBodyOpener opener = new(_ => new MemoryStream(body.Bytes, writable: false));

            SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(
                [valid, oversized], opener.Factory);

            SkinSkeletonUse use = Assert.Single(index.Entries);
            Assert.Equal("VALID.DPC", use.Row.ArchivePath);
            Assert.Equal(0xAAUL, use.SkeletonRoot);
            Assert.Equal(6u, use.Kind);
            Assert.Single(use.Occurrences);
            Assert.Single(index.BySkeleton[0xAA]);
            Assert.Equal(0, index.NoSkeleton);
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
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
        uint firstSize = (uint)(body.RequiredExtent - 1);
        uint secondSize = (uint)(body.RequiredExtent - 2);
        string path = TempPath();
        AssetEntry[] rows =
        [
            SkinFixture.Entry("SHORT1.DPC", path, 0x1234, 0, firstSize),
            SkinFixture.Entry("SHORT2.DPC", path, 0x1234, 0, secondSize),
        ];
        CountingBodyOpener opener = new(_ => new MemoryStream(body.Bytes, writable: false));

        SkinSkeletonIndex index = SkinSkeletonIndex.BuildWithBodyOpener(rows, opener.Factory);

        Assert.Empty(index.Entries);
        Assert.Empty(index.BySkeleton);
        Assert.Equal(0, index.NoSkeleton);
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
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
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
                () => SkinSkeletonIndex.BuildWithBodyOpener(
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
            () => SkinSkeletonIndex.BuildWithBodyOpener(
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
            () => SkinSkeletonIndex.BuildWithBodyOpener(
                rows, opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(count + 1, rows.MoveNextCount);
        Assert.Equal(0, opener.Opens);
    }

    [Fact]
    public void CancellationAfterLastBodyDisposalPublishesNothing()
    {
        SkinBody body = SkinFixture.SkeletonFile(0xAA);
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
            () => SkinSkeletonIndex.BuildWithBodyOpener(
                [row], opener.Factory, cancellationToken: cancellation.Token));

        Assert.Equal(1, opener.Opens);
        Assert.Equal(0, opener.Active);
        TrackingStream stream = recorded ?? throw new InvalidOperationException(
            "The body opener was not called.");
        Assert.True(stream.IsDisposed);
    }

    private static (string Archive, string Occurrences)[] ProjectOccurrences(
        SkinSkeletonIndex index) =>
        index.Entries
            .Select(use => (
                use.Row.ArchivePath,
                string.Join(',', use.Occurrences.Select(item => item.ArchivePath))))
            .ToArray();

    private static (ulong Key, string Occurrences)[] ProjectSkeletonOccurrences(
        SkinSkeletonIndex index) =>
        index.BySkeleton
            .OrderBy(pair => pair.Key)
            .Select(pair => (
                pair.Key,
                string.Join(';', pair.Value.Select(use =>
                    string.Join(',', use.Occurrences.Select(item => item.ArchivePath))))))
            .ToArray();

    private static (string Archive, ulong Name, uint Size, ulong Root, uint Kind)[] ProjectEntries(
        SkinSkeletonIndex index) =>
        index.Entries
            .Select(use => (
                use.Row.ArchivePath,
                use.Row.NameHash,
                use.Row.Row.CompressedSize,
                use.SkeletonRoot,
                use.Kind))
            .ToArray();

    private static (string Path, CatalogFailureKind Kind, string Message)[] ProjectFailures(
        SkinSkeletonIndex index) =>
        index.Failures
            .Select(failure => (failure.Path, failure.Kind, failure.Message))
            .ToArray();

    private static (ulong Key, string Entries)[] ProjectBySkeleton(SkinSkeletonIndex index) =>
        index.BySkeleton
            .OrderBy(pair => pair.Key)
            .Select(pair => (
                pair.Key,
                string.Join(',', pair.Value.Select(use => use.Row.ArchivePath))))
            .ToArray();

    private static AssetEntry Entry(
        string bodyPath,
        string archive,
        ulong name = 0x1234,
        string? bodyError = null)
    {
        uint size = File.Exists(bodyPath) ? (uint)new FileInfo(bodyPath).Length : 0;
        return new AssetEntry(
            archive, bodyPath, false, Row(name, size), null, bodyError);
    }

    private static DpcEntry Row(ulong name, uint size) => new(
        name, SkinHead.SkinClass, 0, 0, size, 0, 0, 0, 0);

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), $"aptstudio-skin-{Guid.NewGuid():N}.bin");

    private static string SkinObject(ulong root)
    {
        byte[] block = Block(root);
        byte[] head = SkinTestData.Header(0x1234, linkSize: (uint)block.Length);
        byte[] bytes = new byte[head.Length + block.Length];
        head.CopyTo(bytes, 0);
        block.CopyTo(bytes, head.Length);
        string path = TempPath();
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Block(ulong root)
    {
        ulong[] entries = root != 0 ? [root, 0xBB] : [0xBB];
        int linkSize = 0x10 + entries.Length * 8 + 8;
        byte[] block = new byte[linkSize];
        BinaryPrimitives.WriteUInt64LittleEndian(block, 0x9999);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(8), 6);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0x0C), (uint)entries.Length);
        for (int index = 0; index < entries.Length; index++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(
                block.AsSpan(0x10 + index * 8), entries[index]);
        }

        BinaryPrimitives.WriteUInt64LittleEndian(
            block.AsSpan(0x10 + entries.Length * 8), root);
        return block;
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
