// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Tests.Textures;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Assets;

public sealed class AssetCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));
    private readonly string _dataRoot;

    public AssetCatalogTests()
    {
        _dataRoot = Path.Combine(_root, "DATAS");
        Directory.CreateDirectory(_dataRoot);
        Directory.CreateDirectory(Path.Combine(_root, "FONT"));
        Directory.CreateDirectory(Path.Combine(_root, "LEVELS"));
        File.WriteAllBytes(Path.Combine(_root, "Resonance.exe"), []);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void IndexesEveryClass()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(4, catalog.Entries.Count);
        Assert.Equal(4, catalog.Classes.Count);
        Assert.Equal(1, catalog.BitmapCount);
        Assert.Equal(1, catalog.PreviewableCount);
        Assert.Equal(0, catalog.BodyErrorCount);
        Assert.Equal(1, catalog.FileCount);
        Assert.Empty(catalog.Failures);

        AssetArchive archive = Assert.Single(catalog.Archives);
        Assert.False(archive.IsExternal);
        Assert.Equal(4, archive.EntryCount);
        Assert.Equal(1, archive.BitmapCount);

        AssetEntry bitmap = Assert.Single(
            catalog.Entries, entry => entry.ClassHash == AssetClass.Bitmap);
        Assert.Equal("Bitmap_Z", bitmap.ClassName);
        Assert.False(bitmap.IsExternal);
        Assert.NotNull(bitmap.Bitmap);
        Assert.Null(bitmap.BodyError);
        Assert.True(bitmap.IsPreviewable);

        Assert.Single(catalog.Entries, entry => entry.ClassHash == AssetClass.Mesh);
        Assert.Single(catalog.Entries, entry => entry.ClassHash == AssetClass.Skin);
        Assert.Single(catalog.Entries, entry => entry.ClassHash == AssetClass.Animation);
        Assert.All(
            catalog.Entries.Where(entry => entry.ClassHash != AssetClass.Bitmap),
            entry =>
            {
                Assert.Null(entry.Bitmap);
                Assert.False(entry.IsPreviewable);
            });

        Assert.Equal(4, catalog.Classes.Sum(item => item.Count));
        Assert.Contains(catalog.Classes, item => item.Name == "Mesh_Z" && item.Count == 1);
    }

    [Fact]
    public void ExposesReadOnlyCollectionViews()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        AssertReadOnlyView(catalog.Archives);
        AssertReadOnlyView(catalog.Entries);
        AssertReadOnlyView(catalog.Failures);
        AssertReadOnlyView(catalog.Classes);
    }

    [Fact]
    public void CreateBorrowedKeepsCustomReadOnlyListLive()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        CountingEntryList source = new(loaded.Entries.ToArray());
        AssetCatalog catalog = AssetCatalog.CreateBorrowed(
            loaded.Archives, source, loaded.Failures, loaded.Classes, loaded.FileCount);

        Assert.NotSame(source, catalog.Entries);
        Assert.False(catalog.Entries is AssetEntry[]);
        Assert.False(catalog.Entries is List<AssetEntry>);
        _ = catalog.Entries[0];
        Assert.True(source.IndexReads > 0);
    }

    [Fact]
    public void ConstructorCopiesCustomReadOnlyList()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        MutableEntryList source = new([.. loaded.Entries]);
        AssetCatalog catalog = new(
            loaded.Archives, source, loaded.Failures, loaded.Classes, loaded.FileCount);
        AssetEntry first = catalog.Entries[0];

        source.Items.Clear();

        Assert.Equal(4, catalog.Entries.Count);
        Assert.Same(first, catalog.Entries[0]);
        Assert.Equal(1, catalog.BitmapCount);
    }

    [Fact]
    public void CreateSnapshotDetachesAnExplicitBorrowedView()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        MutableEntryList source = new([.. loaded.Entries]);
        AssetCatalog borrowed = AssetCatalog.CreateBorrowed(
            loaded.Archives, source, loaded.Failures, loaded.Classes, loaded.FileCount);
        AssetCatalog snapshot = AssetCatalog.CreateSnapshot(
            borrowed.Archives,
            borrowed.Entries,
            borrowed.Failures,
            borrowed.Classes,
            borrowed.FileCount);
        AssetEntry first = snapshot.Entries[0];

        source.Items.Clear();

        Assert.Equal(4, snapshot.Entries.Count);
        Assert.Same(first, snapshot.Entries[0]);
        Assert.Equal(1, snapshot.BitmapCount);
    }

    [Fact]
    public void WithExpressionReplacingEntriesDetachesAnExplicitBorrowedView()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        MutableEntryList source = new([.. loaded.Entries]);
        AssetCatalog borrowed = AssetCatalog.CreateBorrowed(
            loaded.Archives, source, loaded.Failures, loaded.Classes, loaded.FileCount);
        AssetCatalog changed = borrowed with { Entries = borrowed.Entries };
        AssetEntry first = changed.Entries[0];

        source.Items.Clear();

        Assert.Equal(4, changed.Entries.Count);
        Assert.Same(first, changed.Entries[0]);
        Assert.Equal(1, changed.BitmapCount);
    }

    [Fact]
    public void CreateSnapshotCopiesCustomReadOnlyList()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        MutableEntryList source = new([.. loaded.Entries]);
        AssetCatalog catalog = AssetCatalog.CreateSnapshot(
            loaded.Archives,
            source,
            loaded.Failures,
            loaded.Classes,
            loaded.FileCount);
        AssetEntry first = catalog.Entries[0];

        source.Items.Clear();

        Assert.Equal(4, catalog.Entries.Count);
        Assert.Same(first, catalog.Entries[0]);
        Assert.Equal(1, catalog.BitmapCount);
        Assert.Equal(4, catalog.Classes.Count);
    }

    [Fact]
    public void ConstructorSnapshotsMutableListSources()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        List<AssetArchive> archives = [.. loaded.Archives];
        List<AssetEntry> entries = [.. loaded.Entries];
        List<CatalogFailure> failures = [];
        List<AssetClassCount> classes = [.. loaded.Classes];
        AssetCatalog catalog = new(archives, entries, failures, classes, loaded.FileCount);
        AssetEntry first = catalog.Entries[0];

        entries.Clear();
        archives.Clear();
        failures.Add(new CatalogFailure("changed.dpc", "changed"));
        classes.Clear();

        Assert.Equal(4, catalog.Entries.Count);
        Assert.Same(first, catalog.Entries[0]);
        Assert.Equal(1, catalog.BitmapCount);
        Assert.Single(catalog.Archives);
        Assert.Empty(catalog.Failures);
        Assert.Equal(4, catalog.Classes.Count);
    }

    [Fact]
    public void ConstructorSnapshotsReadOnlyCollectionSources()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        List<AssetArchive> archives = [.. loaded.Archives];
        List<AssetEntry> entries = [.. loaded.Entries];
        List<CatalogFailure> failures = [];
        List<AssetClassCount> classes = [.. loaded.Classes];
        AssetCatalog catalog = new(
            archives.AsReadOnly(),
            entries.AsReadOnly(),
            failures.AsReadOnly(),
            classes.AsReadOnly(),
            loaded.FileCount);
        AssetEntry first = catalog.Entries[0];

        entries.Clear();
        archives.Clear();
        failures.Add(new CatalogFailure("changed.dpc", "changed"));
        classes.Clear();

        Assert.Equal(4, catalog.Entries.Count);
        Assert.Same(first, catalog.Entries[0]);
        Assert.Equal(1, catalog.BitmapCount);
        Assert.Single(catalog.Archives);
        Assert.Empty(catalog.Failures);
        Assert.Equal(4, catalog.Classes.Count);
    }

    [Fact]
    public void ConstructorCopiesCustomNonEntryCollections()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        MutableList<AssetArchive> archives = new([.. loaded.Archives]);
        MutableList<CatalogFailure> failures = new([]);
        MutableList<AssetClassCount> classes = new([.. loaded.Classes]);

        AssetCatalog catalog = new(
            archives,
            loaded.Entries,
            failures,
            classes,
            loaded.FileCount);
        archives.Items.Clear();
        failures.Items.Add(new CatalogFailure("changed.dpc", "changed"));
        classes.Items.Clear();

        Assert.Single(catalog.Archives);
        Assert.Empty(catalog.Failures);
        Assert.Equal(4, catalog.Classes.Count);
        Assert.Equal(1, archives.Enumerations);
        Assert.Equal(1, failures.Enumerations);
        Assert.Equal(1, classes.Enumerations);

        MutableList<AssetArchive> replacement = new(
            [new AssetArchive("replacement.dpc", false, 0, 0)]);
        AssetCatalog changed = catalog with { Archives = replacement };
        replacement.Items.Clear();

        Assert.Single(changed.Archives);
        Assert.Equal(1, replacement.Enumerations);
    }

    [Fact]
    public void ConstructorDerivesClassCountsWhenNotSupplied()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        AssetCatalog catalog = new(
            loaded.Archives,
            loaded.Entries,
            loaded.Failures,
            Array.Empty<AssetClassCount>(),
            loaded.FileCount);

        Assert.Equal(4, catalog.Classes.Count);
        Assert.Equal(4, catalog.Classes.Sum(item => item.Count));
        Assert.Contains(catalog.Classes, item => item.Name == "Mesh_Z" && item.Count == 1);
    }

    [Fact]
    public void ConstructorSnapshotsArraySources()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        AssetArchive[] archives = [.. loaded.Archives];
        AssetEntry[] entries = [.. loaded.Entries];
        CatalogFailure[] failures = [.. loaded.Failures];
        AssetClassCount[] classes = [.. loaded.Classes];
        AssetCatalog catalog = new(archives, entries, failures, classes, loaded.FileCount);
        AssetEntry first = catalog.Entries[0];
        AssetEntry bitmap = Assert.Single(catalog.Entries, entry => entry.IsBitmap);
        AssetEntry nonBitmap = catalog.Entries.First(entry => !entry.IsBitmap);
        int bitmapIndex = Array.IndexOf(entries, bitmap);

        entries[0] = nonBitmap;
        entries[bitmapIndex] = nonBitmap;
        archives[0] = new AssetArchive("changed.dpc", false, 0, 0);
        classes[0] = new AssetClassCount(0, "Changed", 1);

        Assert.Same(first, catalog.Entries[0]);
        Assert.Equal(1, catalog.BitmapCount);
        Assert.Same(loaded.Archives[0], catalog.Archives[0]);
        Assert.Same(loaded.Classes[0], catalog.Classes[0]);
    }

    [Fact]
    public void WithExpressionSnapshotsReplacementList()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        AssetEntry bitmap = Assert.Single(loaded.Entries, entry => entry.IsBitmap);
        List<AssetEntry> replacement = [bitmap];

        AssetCatalog changed = loaded with { Entries = replacement };
        replacement.Clear();

        Assert.Single(changed.Entries);
        Assert.Equal(1, changed.BitmapCount);
    }

    [Fact]
    public void WithExpressionSnapshotsReadOnlyCollectionReplacement()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog loaded = AssetCatalog.Load(Detect());
        AssetEntry bitmap = Assert.Single(loaded.Entries, entry => entry.IsBitmap);
        List<AssetEntry> replacement = [bitmap];

        AssetCatalog changed = loaded with { Entries = replacement.AsReadOnly() };
        replacement.Clear();

        Assert.Single(changed.Entries);
        Assert.Equal(1, changed.BitmapCount);
        AssetClassCount count = Assert.Single(changed.Classes);
        Assert.Equal(AssetClass.Bitmap, count.Hash);
        Assert.Equal(1, count.Count);
    }

    [Fact]
    public void WithExpressionRecomputesCountsAndWrapsEntries()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog catalog = AssetCatalog.Load(Detect());
        Assert.Equal(1, catalog.BitmapCount);
        Assert.Equal(1, catalog.PreviewableCount);

        AssetCatalog empty = catalog with { Entries = [] };

        Assert.Equal(0, empty.BitmapCount);
        Assert.Equal(0, empty.PreviewableCount);
        Assert.Equal(0, empty.BodyErrorCount);
        AssertReadOnlyView(empty.Entries);
    }

    [Fact]
    public void WithExpressionRecomputesBodyErrorCount()
    {
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));
        AssetCatalog catalog = AssetCatalog.Load(Detect());
        Assert.Equal(1, catalog.BodyErrorCount);

        AssetCatalog empty = catalog with { Entries = [] };

        Assert.Equal(0, empty.BodyErrorCount);
    }

    [Fact]
    public void WithExpressionRecomputesClassCounts()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog catalog = AssetCatalog.Load(Detect());
        AssetEntry mesh = Assert.Single(
            catalog.Entries, entry => entry.ClassHash == AssetClass.Mesh);

        AssetCatalog onlyMesh = catalog with { Entries = [mesh] };

        AssetClassCount count = Assert.Single(onlyMesh.Classes);
        Assert.Equal(AssetClass.Mesh, count.Hash);
        Assert.Equal(1, count.Count);
        Assert.Equal(0, onlyMesh.BitmapCount);
    }

    [Fact]
    public void WithExpressionKeepsFileCountAsIndependentScanFact()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        AssetCatalog catalog = AssetCatalog.Load(Detect());

        AssetCatalog empty = catalog with { Entries = [] };

        Assert.Empty(empty.Entries);
        Assert.Equal(1, empty.FileCount);
        Assert.Empty(empty.Classes);
    }

    [Fact]
    public void ResolvesExternalBitmapIntoCommon()
    {
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(2, catalog.Entries.Count);
        Assert.Equal(2, catalog.Archives.Count);
        AssetEntry external = Assert.Single(catalog.Entries, entry => entry.IsExternal);
        Assert.Equal("EXTERNAL.DPC", Path.GetFileName(external.ArchivePath));
        Assert.Equal("COMMON.DPC", Path.GetFileName(external.BodyArchivePath));
        Assert.NotNull(external.Bitmap);
        Assert.Null(external.BodyError);
        Assert.Equal(2, catalog.PreviewableCount);
        Assert.Equal(0, catalog.BodyErrorCount);
    }

    [Fact]
    public void CapturesRevisionForLocalAndCommonBodies()
    {
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        AssetEntry commonRow = Assert.Single(
            catalog.Entries,
            entry => Path.GetFileName(entry.ArchivePath) == "COMMON.DPC");
        AssetEntry[] sharedRows = catalog.Entries
            .Where(entry => Path.GetFileName(entry.ArchivePath) == "SHARED.DPC")
            .ToArray();
        Assert.Equal(4, sharedRows.Length);

        SourceRevision commonRevision = CaptureFileRevision(commonRow.ArchivePath);
        SourceRevision sharedRevision = CaptureFileRevision(sharedRows[0].ArchivePath);
        Assert.NotEqual(commonRevision, sharedRevision);

        Assert.Equal(commonRevision, commonRow.Revision);
        Assert.All(sharedRows, entry => Assert.Equal(sharedRevision, entry.Revision));
        Assert.All(sharedRows, entry => Assert.NotEqual(commonRevision, entry.Revision));
    }

    [Fact]
    public void LocalRowsKeepRevisionWhenCommonIsMissing()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(4, catalog.Entries.Count);
        Assert.Empty(catalog.Failures);
        Assert.All(catalog.Entries, entry =>
        {
            Assert.False(entry.IsExternal);
            Assert.True(entry.BodyAvailable);
        });

        string sharedPath = catalog.Entries[0].ArchivePath;
        SourceRevision sharedRevision = CaptureFileRevision(sharedPath);
        FileInfo shared = new(sharedPath);
        Assert.Equal(shared.Length, sharedRevision.Length);
        Assert.Equal(shared.LastWriteTimeUtc, sharedRevision.LastWriteTimeUtc);

        Assert.All(catalog.Entries, entry =>
        {
            Assert.Equal(sharedPath, entry.ArchivePath);
            Assert.True(entry.Revision.HasValue);
            Assert.Equal(sharedRevision, entry.Revision);
        });
    }

    [Fact]
    public void ExternalRowsCaptureCommonRevisionNotMetadataArchive()
    {
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        AssetEntry external = Assert.Single(catalog.Entries, entry => entry.IsExternal);
        Assert.Equal("COMMON.DPC", Path.GetFileName(external.BodyArchivePath));

        SourceRevision commonRevision = CaptureFileRevision(external.BodyArchivePath);
        SourceRevision metadataRevision = CaptureFileRevision(external.ArchivePath);
        Assert.NotEqual(commonRevision, metadataRevision);
        Assert.Equal(commonRevision, external.Revision);
        Assert.NotEqual(metadataRevision, external.Revision);
    }

    [Fact]
    public void EveryExternalRowCarriesCommonRevision()
    {
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());
        WriteArchive("A.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));
        WriteArchive("B.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        AssetEntry[] externalRows = catalog.Entries
            .Where(entry => entry.IsExternal)
            .ToArray();
        Assert.Equal(2, externalRows.Length);
        Assert.Equal(
            ["A.DPC", "B.DPC"],
            externalRows.Select(entry => Path.GetFileName(entry.ArchivePath)).ToArray());
        Assert.All(externalRows, entry =>
        {
            Assert.Equal("COMMON.DPC", Path.GetFileName(entry.BodyArchivePath));
            Assert.True(entry.BodyAvailable);
        });

        SourceRevision commonRevision =
            CaptureFileRevision(Path.Combine(_dataRoot, "COMMON.DPC"));
        SourceRevision aRevision = CaptureFileRevision(Path.Combine(_dataRoot, "A.DPC"));
        SourceRevision bRevision = CaptureFileRevision(Path.Combine(_dataRoot, "B.DPC"));
        Assert.NotEqual(commonRevision, aRevision);
        Assert.NotEqual(commonRevision, bRevision);

        Assert.All(externalRows, entry => Assert.Equal(commonRevision, entry.Revision));
        Assert.All(externalRows, entry => Assert.NotEqual(aRevision, entry.Revision));
        Assert.All(externalRows, entry => Assert.NotEqual(bRevision, entry.Revision));
    }

    [Fact]
    public void MissingCommonBodyLeavesRevisionNull()
    {
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        AssetEntry external = Assert.Single(catalog.Entries);
        Assert.True(external.IsExternal);
        Assert.NotNull(external.BodyError);
        Assert.Null(external.Revision);
    }

    [Fact]
    public void ReportsMissingCommon()
    {
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        AssetEntry entry = Assert.Single(catalog.Entries);
        Assert.Null(entry.Bitmap);
        Assert.NotNull(entry.BodyError);
        Assert.Contains("COMMON.DPC", entry.BodyError);
        Assert.Equal(1, catalog.BodyErrorCount);
        Assert.Equal(0, catalog.PreviewableCount);
    }

    [Fact]
    public void KeepsLocalArchivesWhenCommonIsMissing()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(5, catalog.Entries.Count);
        Assert.Equal(1, catalog.PreviewableCount);
        Assert.Equal(1, catalog.BodyErrorCount);
        Assert.Empty(catalog.Failures);

        AssetEntry localBitmap = Assert.Single(
            catalog.Entries,
            entry => !entry.IsExternal && entry.ClassHash == AssetClass.Bitmap);
        Assert.True(localBitmap.BodyAvailable);
        Assert.True(localBitmap.IsPreviewable);
        Assert.NotNull(localBitmap.Texture);

        AssetEntry external = Assert.Single(catalog.Entries, entry => entry.IsExternal);
        Assert.False(external.BodyAvailable);
        Assert.NotNull(external.BodyError);
        Assert.Contains("EXTERNAL.DPC", external.BodyError);
        Assert.Contains("COMMON.DPC", external.BodyError);
        Assert.Equal("COMMON.DPC", Path.GetFileName(external.BodyArchivePath));
        Assert.NotEqual(external.ArchivePath, external.BodyArchivePath);
        Assert.False(external.IsPreviewable);
        Assert.Null(external.Texture);
    }

    [Fact]
    public void KeepsLocalArchivesWhenCommonIsLocked()
    {
        string commonPath = Path.Combine(_dataRoot, "COMMON.DPC");
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog;
        using (FileStream locked = new(
            commonPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            catalog = AssetCatalog.Load(Detect());
        }

        Assert.Equal(5, catalog.Entries.Count);
        Assert.Equal(4, catalog.Entries.Count(entry => !entry.IsExternal));
        Assert.Equal(1, catalog.PreviewableCount);
        Assert.Equal(1, catalog.BodyErrorCount);
        CatalogFailure commonFailure = Assert.Single(
            catalog.Failures,
            failure => Path.GetFileName(failure.Path) == "COMMON.DPC");
        Assert.Equal(CatalogFailureKind.Unavailable, commonFailure.Kind);
        Assert.Contains("COMMON.DPC could not be opened", commonFailure.Message);

        AssetEntry external = Assert.Single(catalog.Entries, entry => entry.IsExternal);
        Assert.False(external.BodyAvailable);
        Assert.NotNull(external.BodyError);
        Assert.Contains("COMMON.DPC", external.BodyError);
        Assert.Equal("COMMON.DPC", Path.GetFileName(external.BodyArchivePath));
        Assert.NotEqual(external.ArchivePath, external.BodyArchivePath);
        Assert.False(external.IsPreviewable);
        Assert.Null(external.Texture);

        using FileStream exclusive = new(
            commonPath, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(exclusive.CanRead);
    }

    [Fact]
    public void DisposesCommonHandleAfterLoad()
    {
        string commonPath = Path.Combine(_dataRoot, "COMMON.DPC");
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Single(catalog.Entries);
        using FileStream exclusive = new(
            commonPath, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(exclusive.CanRead);
    }

    [Theory]
    [InlineData(120u, false)]
    [InlineData(131u, false)]
    [InlineData(132u, true)]
    public void ValidatesExternalBitmapBodyLength(uint commonBodyLength, bool valid)
    {
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon(size: commonBodyLength));
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(2, catalog.Entries.Count);
        AssetEntry external = Assert.Single(catalog.Entries, entry => entry.IsExternal);
        Assert.Equal("COMMON.DPC", Path.GetFileName(external.BodyArchivePath));
        Assert.Equal(valid, external.BodyAvailable);

        if (valid)
        {
            Assert.Null(external.BodyError);
            Assert.NotNull(external.Bitmap);
            Assert.True(external.IsPreviewable);
            Assert.NotNull(external.Texture);
            Assert.Equal(2, catalog.PreviewableCount);
        }
        else
        {
            Assert.NotNull(external.BodyError);
            Assert.Contains("EXTERNAL.DPC", external.BodyError);
            Assert.Contains("COMMON.DPC", external.BodyError);
            Assert.Contains("9600+132", external.BodyError);
            Assert.Null(external.Bitmap);
            Assert.False(external.IsPreviewable);
            Assert.Null(external.Texture);
        }
    }

    [Fact]
    public void ExternalNonBitmapRowsWithoutCommonHaveNoBody()
    {
        WriteArchive("MESH.DPC", DpcTestData.Build(
            classHash: AssetClass.Mesh,
            name: 0x2222,
            resourceBlockOffset: 0,
            resourceBlockSize: 0));
        WriteArchive("SKIN.DPC", DpcTestData.Build(
            classHash: AssetClass.Skin,
            name: 0x3333,
            resourceBlockOffset: 0,
            resourceBlockSize: 0));
        WriteArchive("ANIM.DPC", DpcTestData.Build(
            classHash: AssetClass.Animation,
            name: 0x4444,
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(3, catalog.Entries.Count);
        Assert.Equal(3, catalog.BodyErrorCount);
        Assert.Equal(0, catalog.PreviewableCount);
        foreach (AssetEntry entry in catalog.Entries)
        {
            Assert.True(entry.IsExternal);
            Assert.False(entry.BodyAvailable);
            Assert.NotNull(entry.BodyError);
            Assert.Contains("COMMON.DPC", entry.BodyError);
            Assert.Equal("COMMON.DPC", Path.GetFileName(entry.BodyArchivePath));
            Assert.NotEqual(entry.ArchivePath, entry.BodyArchivePath);
            Assert.Null(entry.Bitmap);
            Assert.False(entry.IsPreviewable);
            Assert.Null(entry.Texture);
        }
    }

    [Fact]
    public void ExternalNonBitmapRowsWithCommonHaveBodies()
    {
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());
        WriteArchive("MESH.DPC", DpcTestData.Build(
            classHash: AssetClass.Mesh,
            name: 0x2222,
            resourceBlockOffset: 0,
            resourceBlockSize: 0));
        WriteArchive("SKIN.DPC", DpcTestData.Build(
            classHash: AssetClass.Skin,
            name: 0x3333,
            resourceBlockOffset: 0,
            resourceBlockSize: 0));
        WriteArchive("ANIM.DPC", DpcTestData.Build(
            classHash: AssetClass.Animation,
            name: 0x4444,
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(4, catalog.Entries.Count);
        Assert.Equal(3, catalog.Entries.Count(entry => entry.IsExternal));
        Assert.Equal(0, catalog.BodyErrorCount);
        Assert.Equal(1, catalog.PreviewableCount);
        Assert.Empty(catalog.Failures);
        Assert.Single(
            catalog.Entries,
            entry => entry.IsExternal && entry.ClassHash == AssetClass.Mesh);
        Assert.Single(
            catalog.Entries,
            entry => entry.IsExternal && entry.ClassHash == AssetClass.Skin);
        Assert.Single(
            catalog.Entries,
            entry => entry.IsExternal && entry.ClassHash == AssetClass.Animation);
        foreach (AssetEntry entry in catalog.Entries.Where(entry => entry.IsExternal))
        {
            Assert.True(entry.BodyAvailable);
            Assert.Null(entry.BodyError);
            Assert.Equal("COMMON.DPC", Path.GetFileName(entry.BodyArchivePath));
            Assert.NotEqual(entry.ArchivePath, entry.BodyArchivePath);
            Assert.Null(entry.Bitmap);
            Assert.Null(entry.Texture);
            Assert.False(entry.IsPreviewable);
        }
    }

    [Fact]
    public void ExternalRowOutsideCommonHasBodyError()
    {
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());
        WriteArchive("SKIN.DPC", DpcTestData.Build(
            classHash: AssetClass.Skin,
            name: 0x3333,
            rowSize: uint.MaxValue,
            resourceBlockOffset: 0,
            resourceBlockSize: 0));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        AssetEntry skin = Assert.Single(catalog.Entries, entry => entry.IsExternal);
        Assert.False(skin.BodyAvailable);
        Assert.NotNull(skin.BodyError);
        Assert.Contains("SKIN.DPC", skin.BodyError);
        Assert.Contains("COMMON.DPC", skin.BodyError);
        Assert.Contains("9600+4294967295", skin.BodyError);
        Assert.Equal("COMMON.DPC", Path.GetFileName(skin.BodyArchivePath));
        Assert.Equal(1, catalog.BodyErrorCount);
        Assert.Equal(1, catalog.PreviewableCount);
    }

    [Fact]
    public void ReportsBodyNameMismatch()
    {
        WriteArchive("SHARED.DPC", DpcTestData.Build(bodyName: 0x9999));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        AssetEntry entry = Assert.Single(catalog.Entries);
        Assert.Null(entry.Bitmap);
        Assert.NotNull(entry.BodyError);
        Assert.Contains("body name", entry.BodyError);
        Assert.Equal(1, catalog.BodyErrorCount);
    }

    [Fact]
    public void ExternalBodyNameMismatchIsPerRowAndKeepsValidRows()
    {
        WriteArchive("COMMON.DPC", DpcTestData.BuildTwoBlocks());
        byte[] external = DpcTestData.BuildTwoBlocks();
        int header = DpcHeader.Offset;
        BinaryPrimitives.WriteUInt32LittleEndian(external.AsSpan(header + 9), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(external.AsSpan(header + 13), 0);
        int secondBlockRow = 200 * 32 + 1500;
        BinaryPrimitives.WriteUInt64LittleEndian(
            external.AsSpan(secondBlockRow), 0x9999);
        WriteArchive("EXTERNAL.DPC", external);

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Empty(catalog.Failures);
        AssetEntry bad = Assert.Single(
            catalog.Entries, entry => entry.IsExternal && entry.NameHash == 0x9999);
        Assert.False(bad.BodyAvailable);
        Assert.Contains("body name", bad.BodyError);
        Assert.Equal(1, catalog.BodyErrorCount);
        Assert.Equal(5, catalog.Entries.Count(entry => entry.IsExternal));
        Assert.Equal(4, catalog.Entries.Count(
            entry => entry.IsExternal && entry.BodyAvailable));
        Assert.Contains(
            catalog.Entries,
            entry => entry.IsExternal && entry.NameHash == 0x1111 && entry.BodyAvailable);
        Assert.Contains(
            catalog.Entries,
            entry => entry.IsExternal && entry.NameHash == 0x4444 && entry.BodyAvailable);
    }

    [Fact]
    public void IncludesRtcAndRteRoots()
    {
        Directory.CreateDirectory(Path.Combine(_root, "RTC"));
        Directory.CreateDirectory(Path.Combine(_root, "RTE"));
        File.WriteAllBytes(
            Path.Combine(_root, "RTC", "CUT.DPC"), AssetTestData.BuildMany());
        File.WriteAllBytes(
            Path.Combine(_root, "RTE", "RES.DPC"), DpcTestData.Build(name: 0x5555));

        GameProfile profile = Detect();
        AssetCatalog catalog = AssetCatalog.Load(profile);

        Assert.Equal(["DATAS", "FONT", "LEVELS", "RTC", "RTE"], profile.AssetRoots);
        Assert.Equal(5, catalog.Entries.Count);
        Assert.Equal(2, catalog.FileCount);
        Assert.Equal(2, catalog.BitmapCount);
        Assert.Equal(2, catalog.PreviewableCount);
        Assert.Equal(0, catalog.BodyErrorCount);
    }

    [Fact]
    public void LoadsSecondaryRows()
    {
        WriteArchive("SHARED.DPC", DpcTestData.Build(
            secondaryCount: 1,
            secondaryName: 0x2222,
            secondaryOffset: 310));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(2, catalog.Entries.Count);
        Assert.Equal(2, catalog.BitmapCount);
        Assert.Equal(2, catalog.PreviewableCount);
        Assert.Equal(0, catalog.BodyErrorCount);
        Assert.Contains(catalog.Entries, entry => entry.NameHash == 0x2222);
    }

    [Fact]
    public void DeletingCommonAfterEnumerationMatchesOptionalMissingBody()
    {
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            resourceBlockOffset: 0,
            resourceBlockSize: 0));
        string commonPath = Path.Combine(_dataRoot, "COMMON.DPC");

        AssetCatalog catalog = AssetCatalog.Load(
            Detect(),
            progress: null,
            cancellationToken: default,
            beforeCommonOpen: path =>
            {
                Assert.Equal(commonPath, path);
                File.Delete(path);
            });

        Assert.Equal(5, catalog.Entries.Count);
        Assert.Equal(1, catalog.PreviewableCount);
        Assert.Equal(1, catalog.BodyErrorCount);
        Assert.DoesNotContain(
            catalog.Failures,
            failure => Path.GetFileName(failure.Path) == "COMMON.DPC");

        AssetEntry external = Assert.Single(catalog.Entries, entry => entry.IsExternal);
        Assert.False(external.BodyAvailable);
        Assert.Contains("COMMON.DPC was not found", external.BodyError);

        AssetEntry local = Assert.Single(
            catalog.Entries, entry => !entry.IsExternal && entry.IsPreviewable);
        Assert.True(local.BodyAvailable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TruncatingCommonAfterOpenIsVisibleAsBodyError(bool nonBitmap)
    {
        WriteArchive("COMMON.DPC", AssetTestData.BuildCommon());
        WriteArchive("EXTERNAL.DPC", DpcTestData.Build(
            classHash: nonBitmap ? AssetClass.Skin : AssetClass.Bitmap,
            name: nonBitmap ? 0x3333UL : 0x1111UL,
            resourceBlockOffset: 0,
            resourceBlockSize: 0));
        string commonPath = Path.Combine(_dataRoot, "COMMON.DPC");

        AssetCatalog catalog = AssetCatalog.Load(
            Detect(),
            new CommonTruncatingProgress("EXTERNAL.DPC", commonPath, 9600),
            default);

        AssetEntry external = Assert.Single(catalog.Entries, entry => entry.IsExternal);
        Assert.False(external.BodyAvailable);
        Assert.NotNull(external.BodyError);
        Assert.Contains("COMMON.DPC is 9600 bytes", external.BodyError);
        Assert.Contains("9600+132", external.BodyError);
        Assert.Equal(1, catalog.BodyErrorCount);
    }

    [Fact]
    public void KeepsGoodArchivesWhenOneFails()
    {
        WriteArchive("BAD.DPC", new byte[16]);
        WriteArchive("GOOD.DPC", AssetTestData.BuildMany());

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Single(catalog.Failures);
        Assert.Equal("BAD.DPC", Path.GetFileName(catalog.Failures[0].Path));
        Assert.Equal(4, catalog.Entries.Count);
        Assert.Equal(2, catalog.FileCount);
    }

    [Fact]
    public void KeepsEarlierArchivesWhenALaterArchiveDisappearsBeforeOpen()
    {
        WriteArchive("A.DPC", AssetTestData.BuildMany());
        string later = Path.Combine(_dataRoot, "Z.DPC");
        WriteArchive("Z.DPC", AssetTestData.BuildMany());

        AssetCatalog catalog = AssetCatalog.Load(
            Detect(), new ArchiveDeletingProgress(later, 2));

        Assert.Equal(4, catalog.Entries.Count);
        Assert.Single(catalog.Archives);
        Assert.Single(catalog.Failures);
        Assert.Equal("Z.DPC", Path.GetFileName(catalog.Failures[0].Path));
        Assert.Equal(2, catalog.FileCount);
    }

    [Fact]
    public void PropagatesCancellationRaisedByProgress()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        using CancellationTokenSource cancel = new();

        Assert.Throws<OperationCanceledException>(() => AssetCatalog.Load(
            Detect(), new CancellingProgress(cancel), cancel.Token));
    }

    [Fact]
    public void CancelsInsideHugeArchiveRowBatch()
    {
        // More than two chunks are required to distinguish the per-chunk check
        // from the post-loop check: without the check at row 4096 the seam would
        // also observe 8192 before the final ThrowIfCancellationRequested.
        WriteArchive("HUGE.DPC", AssetTestData.BuildMeshRows(8193));
        using CancellationTokenSource cancel = new();
        List<int> chunks = [];

        Assert.Throws<OperationCanceledException>(() => AssetCatalog.Load(
            Detect(),
            progress: null,
            cancellationToken: cancel.Token,
            beforeCommonOpen: null,
            rowChunkEntering: index =>
            {
                chunks.Add(index);
                if (index == 4096)
                {
                    cancel.Cancel();
                }
            }));

        Assert.Equal([0, 4096], chunks);
    }

    [Fact]
    public void ThrowsWhenCancelled()
    {
        WriteArchive("SHARED.DPC", AssetTestData.BuildMany());
        using CancellationTokenSource cancel = new();
        cancel.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            AssetCatalog.Load(Detect(), cancellationToken: cancel.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ValidatesEachBitmapRowReference(bool badSizeFirst)
    {
        (ulong, uint, uint) bad = (0x1111UL, 300u, 133u);
        (ulong, uint, uint) valid = (0x1111UL, 300u, 132u);
        WriteArchive("SHARED.DPC", BuildSharedBody(
            0x1111, badSizeFirst ? [bad, valid] : [valid, bad]));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(2, catalog.Entries.Count);
        Assert.Equal(1, catalog.BodyErrorCount);
        Assert.Equal(1, catalog.PreviewableCount);
        Assert.Contains(catalog.Entries, entry => entry.BodyError is not null);
        Assert.Single(catalog.Entries, entry => entry.Bitmap is not null && entry.BodyError is null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ValidatesEachBitmapRowName(bool wrongNameFirst)
    {
        (ulong, uint, uint) wrong = (0x1111UL, 300u, 132u);
        (ulong, uint, uint) valid = (0x2222UL, 300u, 132u);
        WriteArchive("SHARED.DPC", BuildSharedBody(
            0x2222, wrongNameFirst ? [wrong, valid] : [valid, wrong]));

        AssetCatalog catalog = AssetCatalog.Load(Detect());

        Assert.Equal(2, catalog.Entries.Count);
        Assert.Equal(1, catalog.BodyErrorCount);
        Assert.Equal(1, catalog.PreviewableCount);
    }

    private static void AssertReadOnlyView<T>(IReadOnlyList<T> items)
    {
        IList<T> list = Assert.IsAssignableFrom<IList<T>>(items);
        Assert.True(list.IsReadOnly);
        Assert.False(items is T[]);
        Assert.False(items is List<T>);
        if (items.Count > 0)
        {
            Assert.Throws<NotSupportedException>(() => list[0] = items[0]);
        }

        Assert.Throws<NotSupportedException>(() => list.Clear());
    }

    private static SourceRevision CaptureFileRevision(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        Assert.Equal(stream.Length, revision.Length);
        Assert.Equal(File.GetLastWriteTimeUtc(path), revision.LastWriteTimeUtc);
        Assert.True(revision.Matches(path));
        return revision;
    }

    private GameProfile Detect()
    {
        Assert.True(GameProfile.TryDetect(_root, out GameProfile? profile, out string? error), error);
        return Assert.IsType<GameProfile>(profile);
    }

    private void WriteArchive(string name, byte[] bytes) =>
        File.WriteAllBytes(Path.Combine(_dataRoot, name), bytes);

    private sealed class CancellingProgress : IProgress<CatalogProgress>
    {
        private readonly CancellationTokenSource _cancellation;

        public CancellingProgress(CancellationTokenSource cancellation) =>
            _cancellation = cancellation;

        public void Report(CatalogProgress value) => _cancellation.Cancel();
    }

    private sealed class ArchiveDeletingProgress(string path, int index)
        : IProgress<CatalogProgress>
    {
        public void Report(CatalogProgress value)
        {
            if (value.Index == index)
            {
                File.Delete(path);
            }
        }
    }

    private sealed class CommonTruncatingProgress(string archive, string commonPath, long length)
        : IProgress<CatalogProgress>
    {
        public void Report(CatalogProgress value)
        {
            if (!string.Equals(
                Path.GetFileName(value.ArchivePath),
                archive,
                StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            using FileStream stream = new(
                commonPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            stream.SetLength(length);
        }
    }

    private static byte[] BuildSharedBody(
        ulong bodyName,
        params (ulong Name, uint Offset, uint Size)[] rows)
    {
        byte[] data = new byte[AssetTestData.FileLength];
        byte[] banner = Encoding.ASCII.GetBytes("v2.128.58.19 - test");
        Array.Copy(banner, data, banner.Length);

        int header = DpcHeader.Offset;
        data[header] = 1;
        WriteU32(data, header + 1, 2);
        WriteU32(data, header + 5, 100);
        WriteU32(data, header + 9, 64);
        WriteU32(data, header + 13, 300);
        WriteU32(data, header + 17, 0);
        WriteU32(data, header + 21, 0);

        WriteU32(data, 100 * 32, 1);
        WriteU32(data, 100 * 32 + 4 + 24, 128);

        int map = 128 * 32;
        WriteU32(data, map, 0);
        int countAt = map + 40 + 52 * 28;
        WriteU32(data, countAt, (uint)rows.Length);
        int cursor = countAt + 4;
        foreach ((ulong name, uint offset, uint size) in rows)
        {
            WriteU64(data, cursor, name);
            WriteU64(data, cursor + 8, AssetClass.Bitmap);
            WriteU64(data, cursor + 16, 0x9999);
            WriteU32(data, cursor + 24, offset);
            WriteU32(data, cursor + 28, size);
            WriteU32(data, cursor + 32, 0);
            WriteU32(data, cursor + 36, size);
            WriteU16(data, cursor + 40, 0);
            WriteU16(data, cursor + 42, 0);
            cursor += DpcArchive.NormalEntrySize;
        }

        WriteU64(data, cursor, 0);
        WriteU32(data, cursor + 8, 0);
        WriteU32(data, cursor + 12, 0);
        WriteU32(data, cursor + 16, 0);

        byte[] bitmap = BitmapTestData.Header(4, 4, 1, 8, 0x1B, name: bodyName);
        Array.Copy(bitmap, 0, data, 300 * 32, bitmap.Length);
        for (int i = 0; i < 12; i++)
        {
            data[300 * 32 + bitmap.Length + i] = 0xAA;
        }

        return data;
    }

    private static void WriteU16(byte[] data, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);

    private static void WriteU32(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

    private static void WriteU64(byte[] data, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset), value);

    private sealed class MutableList<T>(List<T> items) : IReadOnlyList<T>
    {
        public List<T> Items => items;

        public int Enumerations { get; private set; }

        public T this[int index] => items[index];

        public int Count => items.Count;

        public IEnumerator<T> GetEnumerator()
        {
            Enumerations++;
            return items.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }

    private sealed class MutableEntryList(List<AssetEntry> entries) : IReadOnlyList<AssetEntry>
    {
        public List<AssetEntry> Items => entries;

        public AssetEntry this[int index] => entries[index];

        public int Count => entries.Count;

        public IEnumerator<AssetEntry> GetEnumerator() => entries.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }

    private sealed class CountingEntryList(IReadOnlyList<AssetEntry> entries)
        : IReadOnlyList<AssetEntry>
    {
        public int IndexReads { get; private set; }

        public AssetEntry this[int index]
        {
            get
            {
                IndexReads++;
                return entries[index];
            }
        }

        public int Count => entries.Count;

        public IEnumerator<AssetEntry> GetEnumerator() => entries.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }
}
