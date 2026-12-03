// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Skeletons;
using AptStudio.Core.Tests.Assets;
using AptStudio.Core.Tests.Textures;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Skeletons;

public sealed class SkeletonCatalogTests
{
    [Fact]
    public void ConstructorSnapshotsCollectionsAndDerivesUniqueCount()
    {
        SkeletonEntry entry = new(
            "A.DPC",
            new SkeletonHit(0, 0xAA, 0xBB, 0x10, 0x10, 0x10, 1, 0x20));
        SkeletonEntry sameName = new(
            "B.DPC",
            new SkeletonHit(100, 0xAA, 0xCC, 0x10, 0x10, 0x10, 1, 0x20));
        SkeletonEntry distinctName = new(
            "C.DPC",
            new SkeletonHit(200, 0xCC, 0xDD, 0x10, 0x10, 0x10, 1, 0x20));
        List<SkeletonEntry> entries = [entry, distinctName];
        List<SkeletonArchive> archives = [new SkeletonArchive("A.DPC", 2)];
        List<CatalogFailure> failures = [new CatalogFailure("B.DPC", "bad")];
        SkeletonCatalog catalog = new(
            Entries: entries,
            Archives: archives,
            Failures: failures,
            Scanned: 2,
            Cached: 3);

        entries.Clear();
        archives.Clear();
        failures.Clear();

        Assert.Equal(2, catalog.Entries.Count);
        Assert.Same(entry, catalog.Entries[0]);
        Assert.Same(distinctName, catalog.Entries[1]);
        Assert.Single(catalog.Archives);
        Assert.Single(catalog.Failures);
        Assert.Equal(2, catalog.UniqueNameCount);
        Assert.Equal(2, catalog.Scanned);
        Assert.Equal(3, catalog.Cached);
        Assert.True(
            Assert.IsAssignableFrom<IList<SkeletonEntry>>(catalog.Entries).IsReadOnly);
        Assert.True(
            Assert.IsAssignableFrom<IList<SkeletonArchive>>(catalog.Archives).IsReadOnly);
        Assert.True(
            Assert.IsAssignableFrom<IList<CatalogFailure>>(catalog.Failures).IsReadOnly);

        SkeletonCatalog changed = catalog with { Entries = [entry, sameName] };

        Assert.Equal(1, changed.UniqueNameCount);
        Assert.Equal(2, changed.Scanned);
        Assert.Equal(3, changed.Cached);
    }

    [Fact]
    public void LoadSkipsReparsePointSubdirectories()
    {
        using CatalogEnumerationTestGame game = new();
        game.WriteArchive(@"DATAS\VISIBLE.DPC", DpcTestData.Build());
        string outside = Path.Combine(game.Root, "OUTSIDE");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "HIDDEN.DPC"), DpcTestData.Build(name: 0x9999));
        string link = game.CreateJunction(Path.Combine(game.DataRoot, "link"), outside);

        SkeletonCatalog catalog = SkeletonCatalog.Load(game.Profile);

        Assert.Equal(1, catalog.Scanned + catalog.Cached);
        Assert.DoesNotContain(
            catalog.Failures,
            failure => Path.GetFileName(failure.Path)
                .Equals("VISIBLE.DPC", StringComparison.OrdinalIgnoreCase));
        CatalogFailure skipped = Assert.Single(
            catalog.Failures, failure => failure.Kind == CatalogFailureKind.Skipped);
        Assert.Equal(link, skipped.Path, ignoreCase: true);
    }

    [Fact]
    public void LoadCancelsDuringEnumeration()
    {
        using CatalogEnumerationTestGame game = new();
        game.WriteArchive(@"DATAS\VISIBLE.DPC", DpcTestData.Build());
        using CancellationTokenSource cancel = new();

        Assert.Throws<OperationCanceledException>(() => SkeletonCatalog.Load(
            game.Profile,
            rebuild: false,
            progress: null,
            cancellationToken: cancel.Token,
            directoryEntered: _ => cancel.Cancel()));
    }
}
