// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Links;
using AptStudio.Core.Materials;
using AptStudio.Core.Textures;

namespace AptStudio.Cli;

internal static class CatalogCommands
{
    internal static int Assets(CliContext context, string gameRoot)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.ExpectedIo(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            AssetCatalog catalog = AssetCatalog.Load(profile);
            watch.Stop();
            foreach (AssetClassCount group in catalog.Classes)
            {
                context.Output.WriteLine($"{group.Name,-20} {CliFormat.N(group.Count),8}");
            }

            int failures = CliCatalogFailures.FailedCount(catalog.Failures);
            context.Output.WriteLine(
                $"assets: {CliFormat.N(catalog.Entries.Count)}, bitmap rows: {CliFormat.N(catalog.BitmapCount)}, previewable rows: {CliFormat.N(catalog.PreviewableCount)}, archives: {CliFormat.N(catalog.Archives.Count)}, files: {CliFormat.N(catalog.FileCount)}, body errors: {CliFormat.N(catalog.BodyErrorCount)}, failed: {CliFormat.N(failures)}, {CliFormat.N(watch.ElapsedMilliseconds)} ms");

            foreach (CatalogFailure failure in catalog.Failures)
            {
                context.Error.WriteLine(failure.Message);
            }

            foreach (AssetEntry entry in catalog.Entries
                .Where(item => item.BodyError is not null)
                .Take(20))
            {
                context.Error.WriteLine(entry.BodyError);
            }

            return failures == 0 && catalog.BodyErrorCount == 0 ? 0 : 2;
        });
    }

    internal static int SkeletonBindings(CliContext context, string gameRoot)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.ExpectedIo(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            AssetCatalog assets = AssetCatalog.Load(profile);
            int assetFailed = CliCatalogFailures.Report(context, assets.Failures);
            SkinSkeletonIndex skins = SkinSkeletonIndex.Load(assets.Entries);
            int skinFailed = CliCatalogFailures.FailedCount(skins.Failures);
            watch.Stop();
            context.Output.WriteLine(
                $"skin skeletons: {CliFormat.N(skins.Entries.Count)} bodies, {CliFormat.N(skins.BoundCount)} bound, {CliFormat.N(skins.NoSkeleton)} none, {CliFormat.N(skins.BySkeleton.Count)} skeletons used, {CliFormat.N(assetFailed + skinFailed)} failed, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
            context.Output.WriteLine(
                "  kinds: "
                + string.Join(", ", skins.Entries
                    .GroupBy(use => use.Kind)
                    .OrderByDescending(group => group.Count())
                    .Select(group => $"{group.Key}->{CliFormat.N(group.Count())}")));
            foreach (KeyValuePair<ulong, IReadOnlyList<SkinSkeletonUse>> pair in skins.BySkeleton
                .OrderByDescending(pair => pair.Value.Count)
                .ThenBy(pair => pair.Key)
                .Take(5))
            {
                context.Output.WriteLine($"  skeleton 0x{pair.Key:X16} skins {CliFormat.N(pair.Value.Count)}");
            }

            foreach (CatalogFailure failure in skins.Failures.Take(10))
            {
                context.Error.WriteLine(failure.Message);
            }

            if (skins.Failures.Count > 10)
            {
                context.Error.WriteLine(
                    $"{skins.Failures.Count - 10} more failures, {skins.Failures.Count} total.");
            }

            return assetFailed == 0 && skinFailed == 0 ? 0 : 2;
        });
    }

    internal static int Links(CliContext context, string gameRoot)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            AssetCatalog assets = AssetCatalog.Load(profile);
            int assetFailed = CliCatalogFailures.Report(context, assets.Failures);
            SkinLinkIndex skins = SkinLinkIndex.Load(assets.Entries);
            int skinFailed = CliCatalogFailures.FailedCount(skins.Failures);
            long skinMs = watch.ElapsedMilliseconds;
            watch.Restart();
            MaterialCatalog materials = MaterialCatalog.Load(profile);
            int materialCatalogFailed = CliCatalogFailures.Report(context, materials.Failures);
            MaterialTextureIndex textures = MaterialTextureIndex.Load(materials);
            int textureFailed = CliCatalogFailures.FailedCount(textures.Failures);
            long materialMs = watch.ElapsedMilliseconds;

            int sharedMeshes = skins.ByMesh.Count(pair => pair.Value.Count > 1);
            int maxSkins = skins.ByMesh.Count == 0 ? 0 : skins.ByMesh.Max(pair => pair.Value.Count);
            int materialEdges = textures.ByTexture.Values.Sum(list => list.Count);
            int maxMaterials = textures.ByTexture.Count == 0
                ? 0
                : textures.ByTexture.Max(pair => pair.Value.Count);
            context.Output.WriteLine(
                $"skins: {CliFormat.N(skins.Entries.Count)} bodies, {CliFormat.N(skins.ByMesh.Count)} meshes, {CliFormat.N(skins.Entries.Sum(entry => entry.Links.MeshLinks.Distinct().Count()))} links, {CliFormat.N(sharedMeshes)} shared, max {CliFormat.N(maxSkins)} skins/mesh, {CliFormat.N(skinFailed + assetFailed)} failed, {CliFormat.N(skinMs)} ms");
            context.Output.WriteLine(
                $"materials: {CliFormat.N(textures.Materials)} bodies, {CliFormat.N(textures.Slots)} slots, {CliFormat.N(textures.ByTexture.Count)} textures, {CliFormat.N(materialEdges)} edges, max {CliFormat.N(maxMaterials)} materials/texture, {CliFormat.N(textureFailed + materialCatalogFailed)} failed, {CliFormat.N(materialMs)} ms");
            foreach (KeyValuePair<ulong, IReadOnlyList<MaterialTextureUse>> pair in textures.ByTexture
                .OrderByDescending(pair => pair.Value.Count)
                .ThenBy(pair => pair.Key)
                .Take(5))
            {
                context.Output.WriteLine($"  texture 0x{pair.Key:X16} materials {CliFormat.N(pair.Value.Count)}");
            }

            List<CatalogFailure> failures = skins.Failures.Concat(textures.Failures).ToList();
            foreach (CatalogFailure failure in failures.Take(10))
            {
                context.Error.WriteLine($"{Path.GetFileName(failure.Path)}: {failure.Message}");
            }

            if (failures.Count > 10)
            {
                context.Error.WriteLine(
                    $"{failures.Count - 10} more failures, {failures.Count} total.");
            }

            return assetFailed == 0
                && materialCatalogFailed == 0
                && skinFailed == 0
                && textureFailed == 0 ? 0 : 2;
        });
    }

}
