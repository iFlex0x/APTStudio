// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class SkinMeshResolverTests
{
    [Fact]
    public async Task SkinPreviewStopsWhenMeshLookupCancelsTheRequest()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, _) = PoseViewTests.CreatePoseFiles(game);
        using CancellationTokenSource cancellation = new();
        CancelingCatalog rows = new(cancellation) { [mesh.NameHash] = mesh };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SkinPreviewReader.ReadAsync(skin, "skin", rows, cancellation.Token));
        Assert.True(rows.Lookups > 0);
    }

    [Fact]
    public void MissingMeshReturnsNull()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"aptstudio-skin-mesh-{Guid.NewGuid():N}",
            "missing.DPC");
        SkinMeshResolver resolver = new(Catalog(0x5000, path));

        Assert.Null(resolver.Resolve(0x5000));
        Assert.Null(resolver.VertexCount(0x5000));
    }

    [Fact]
    public void UnreadableMeshReturnsNull()
    {
        string folder = Path.Combine(
            Path.GetTempPath(), $"aptstudio-skin-mesh-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            SkinMeshResolver resolver = new(Catalog(0x6000, folder));

            Assert.Null(resolver.Resolve(0x6000));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    private static IReadOnlyDictionary<ulong, AssetEntry> Catalog(
        ulong hash,
        string bodyPath)
    {
        DpcEntry row = new(hash, AssetClass.Mesh, 0, 0, 0, 0, 0, 0, 0);
        return new Dictionary<ulong, AssetEntry>
        {
            [hash] = new AssetEntry(bodyPath, bodyPath, false, row, null, null),
        };
    }

    private sealed class CancelingCatalog(CancellationTokenSource cancellation)
        : Dictionary<ulong, AssetEntry>, IReadOnlyDictionary<ulong, AssetEntry>
    {
        public int Lookups { get; private set; }

        bool IReadOnlyDictionary<ulong, AssetEntry>.TryGetValue(
            ulong key, [MaybeNullWhen(false)] out AssetEntry value)
        {
            Lookups++;
            cancellation.Cancel();
            return TryGetValue(key, out value);
        }
    }
}
