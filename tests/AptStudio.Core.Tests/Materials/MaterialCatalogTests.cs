// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Materials;
using AptStudio.Core.Tests.Assets;
using AptStudio.Core.Tests.Textures;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Materials;

public sealed class MaterialCatalogTests
{
    [Fact]
    public void ConstructorSnapshotsCollectionsAndWithKeepsScanFacts()
    {
        MaterialEntry entry = new(
            "A.DPC",
            new MaterialHit(0, 0xAA, 0xBB, MaterialHead.MaterialClass, 100));
        List<MaterialEntry> entries = [entry];
        List<MaterialArchive> archives = [new MaterialArchive("A.DPC", 1)];
        List<CatalogFailure> failures = [new CatalogFailure("B.DPC", "bad")];
        MaterialCatalog catalog = new(
            Entries: entries,
            Archives: archives,
            Failures: failures,
            Scanned: 2,
            Cached: 3);

        entries.Clear();
        archives.Clear();
        failures.Clear();

        Assert.Same(entry, Assert.Single(catalog.Entries));
        Assert.Single(catalog.Archives);
        Assert.Single(catalog.Failures);
        Assert.Equal(2, catalog.Scanned);
        Assert.Equal(3, catalog.Cached);
        Assert.True(
            Assert.IsAssignableFrom<IList<MaterialEntry>>(catalog.Entries).IsReadOnly);
        Assert.True(
            Assert.IsAssignableFrom<IList<MaterialArchive>>(catalog.Archives).IsReadOnly);
        Assert.True(
            Assert.IsAssignableFrom<IList<CatalogFailure>>(catalog.Failures).IsReadOnly);

        MaterialCatalog changed = catalog with { Entries = [] };

        Assert.Empty(changed.Entries);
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

        MaterialCatalog catalog = MaterialCatalog.Load(game.Profile);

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

        Assert.Throws<OperationCanceledException>(() => MaterialCatalog.Load(
            game.Profile,
            rebuild: false,
            progress: null,
            cancellationToken: cancel.Token,
            directoryEntered: _ => cancel.Cancel()));
    }
}
