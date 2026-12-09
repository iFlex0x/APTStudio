// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Export;
using AptStudio.Core.Games;
using AptStudio.Core.Links;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;

namespace AptStudio.Cli;

internal static class ModelExportCommand
{
    internal static int Export(
        CliContext context,
        string gameRoot,
        string kindText,
        string hashText,
        string modeText,
        string outputPath,
        bool overwrite,
        bool includeAuxiliary,
        bool exportTextures)
    {
        string kind = kindText.ToLowerInvariant();
        ulong classHash = kind switch
        {
            "mesh" => AssetClass.Mesh,
            "skin" => AssetClass.Skin,
            _ => throw new CliCommandException(1, "export kind must be 'mesh' or 'skin'."),
        };
        ModelExportMode mode = modeText.ToLowerInvariant() switch
        {
            "geometry" => ModelExportMode.GeometryOnly,
            "textured" => ModelExportMode.Textured,
            "rigged" => ModelExportMode.Rigged,
            "rigged-textured" => ModelExportMode.RiggedTextured,
            _ => throw new CliCommandException(
                1, "export mode must be geometry, textured, rigged or rigged-textured."),
        };
        ulong nameHash = CliHash.Require(hashText);
        GameProfile profile = context.RequireGame(gameRoot);
        OutputDestination destination = CliOutput.Require(gameRoot, outputPath, overwrite);
        return CliErrors.Expected(() =>
        {
            AssetCatalog assets = AssetCatalog.Load(profile);
            int catalogFailed = CliCatalogFailures.Report(context, assets.Failures);
            AssetEntry[] matches = assets.Entries
                .Where(entry => entry.ClassHash == classHash && entry.NameHash == nameHash)
                .ToArray();
            if (matches.Length == 0)
            {
                throw catalogFailed > 0
                    ? new CliCommandException(
                        2, CliCatalogFailures.Missing(kind, nameHash, catalogFailed))
                    : new CliCommandException(1, $"{kind} 0x{nameHash:X16} was not found.");
            }

            ModelDependencyResolver? dependencies = null;
            if (mode is ModelExportMode.Textured or ModelExportMode.RiggedTextured
                || classHash == AssetClass.Skin)
            {
                MaterialCatalog materials = MaterialCatalog.Load(profile);
                catalogFailed += CliCatalogFailures.Report(context, materials.Failures);
                dependencies = new ModelDependencyResolver(materials.Entries, assets.Entries);
            }

            ModelAssetExporter exporter = new(
                new MeshBodyResolver(assets.Entries),
                dependencies,
                token => SkinLinkIndex.Load(assets, cancellationToken: token),
                token => SkeletonCatalog.Load(profile, cancellationToken: token));
            ModelAssetExportResult result = exporter.Write(
                matches, mode, destination, policy: new ModelExportPolicy(
                    IncludeAuxiliary: includeAuxiliary,
                    ExportTextures: exportTextures));
            foreach (string diagnostic in result.Diagnostics)
            {
                context.Error.WriteLine(diagnostic);
            }

            bool complete = result.IsComplete && catalogFailed == 0;
            if (result.File is { } file)
            {
                context.Output.WriteLine(
                    $"glb: {Path.GetFileName(destination.FullPath)} mode {file.Mode} "
                    + $"({(complete ? "complete" : "partial")}), "
                    + $"{file.Parts} parts, {file.Draws} draws, "
                    + $"{file.Vertices} vertices, {file.Triangles} triangles, "
                    + $"{file.Materials} materials, {file.Textures} textures, "
                    + $"{file.Joints} joints, {CliFormat.N(file.Bytes)} B"
                    + (result.TextureFiles > 0
                        ? $", {result.TextureFiles} texture files" : ""));
            }

            return complete ? 0 : 2;
        });
    }
}
