// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Export;
using AptStudio.Core.Games;
using AptStudio.Core.Links;
using AptStudio.Core.Materials;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal sealed record ModelExportItem(
    AssetEntry Entry, string? Path, GlbExportResult? File, bool Complete,
    IReadOnlyList<string> Diagnostics);

internal sealed record ModelExportSummary(
    IReadOnlyList<ModelExportItem> Items, IReadOnlyList<string> CatalogDiagnostics, bool Cancelled, int Total);

internal sealed class ModelExportJob(
    GameSession session, MaterialCatalog? materials, SkinLinkIndex? links, SkeletonCatalog? skeletons)
{
    internal ModelExportSummary Run(
        IReadOnlyList<AssetEntry> rows,
        ModelExportMode mode,
        string path,
        bool overwrite,
        bool includeAuxiliary,
        bool exportTextures,
        Action<int, ModelExportProgress>? progress,
        CancellationToken cancellationToken,
        ModelExportAuthority authority)
    {
        if (!session.TryAcquireLease(out GameSessionLease? lease) || lease is null)
        {
            return new ModelExportSummary([], [], true, rows.Count);
        }

        using (lease)
        using (CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            lease.Token, cancellationToken))
        {
            return RunCore(
                rows, mode, path, overwrite, includeAuxiliary, exportTextures,
                progress, cancellation.Token, authority);
        }
    }

    internal static string FileName(AssetEntry row) =>
        $"{Path.GetFileNameWithoutExtension(row.ArchivePath)}_{row.NameHash:X16}.{AssetClass.Name(row.ClassHash)}.glb";

    private ModelExportSummary RunCore(
        IReadOnlyList<AssetEntry> rows,
        ModelExportMode mode,
        string path,
        bool overwrite,
        bool includeAuxiliary,
        bool exportTextures,
        Action<int, ModelExportProgress>? progress,
        CancellationToken token,
        ModelExportAuthority authority)
    {
        List<ModelExportItem> items = new(rows.Count);
        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);
        ModelDependencyResolver? dependencies = materials is not null
            ? new ModelDependencyResolver(materials.Entries, session.Assets, session.BitmapBodies) : null;
        ModelAssetExporter exporter = new(session.MeshBodies, dependencies, _ => links, _ => skeletons);
        string[] catalogDiagnostics = session.Catalog.Failures.Concat(
                materials is not null ? materials.Failures : [])
            .Where(failure => failure.Kind != CatalogFailureKind.Skipped)
            .Select(failure => failure.Message).Distinct(StringComparer.Ordinal).ToArray();
        if (materials is null && mode is ModelExportMode.Textured or ModelExportMode.RiggedTextured)
        {
            catalogDiagnostics = [.. catalogDiagnostics, "Material catalog is unavailable."];
        }

        try
        {
            foreach (AssetEntry row in rows)
            {
                token.ThrowIfCancellationRequested();
                int index = items.Count + 1;
                IProgress<ModelExportProgress>? itemProgress = progress is null ? null
                    : new ExportProgress(state => progress(index, state));
                ModelAssetExportResult? result = null;
                string? attemptedPath = null;
                try
                {
                    string selectedPath = rows.Count == 1
                        ? WriteSingle()
                        : BatchExport.Write(session.Profile.Root, path, row.ArchivePath, row.NameHash,
                            used, Write, token, $".{AssetClass.Name(row.ClassHash)}.glb");
                    ModelAssetExportResult written = result!;
                    items.Add(new ModelExportItem(row, selectedPath,
                        written.File, written.IsComplete && catalogDiagnostics.Length == 0,
                        written.Diagnostics));
                }
                catch (Exception error) when (error is IOException or InvalidDataException
                    or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    items.Add(new ModelExportItem(row, attemptedPath, null, false, [error.Message]));
                }

                string WriteSingle()
                {
                    attemptedPath = path;
                    OutputDestination destination = OutputDestination.Create(
                        session.Profile.Root, path, overwrite);
                    Write(destination);
                    return destination.FullPath;
                }

                void Write(OutputDestination destination)
                {
                    attemptedPath = destination.FullPath;
                    result = exporter.Write(
                        [row], mode, destination, itemProgress, token,
                        () => authority.BeginMove(session, token),
                        new ModelExportPolicy(includeAuxiliary, exportTextures));
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || session.IsDisposed)
        {
            return new ModelExportSummary(items, catalogDiagnostics, items.Count < rows.Count, rows.Count);
        }

        return new ModelExportSummary(items, catalogDiagnostics, false, rows.Count);
    }

    private sealed class ExportProgress(Action<ModelExportProgress> report) : IProgress<ModelExportProgress>
    {
        public void Report(ModelExportProgress value) => report(value);
    }
}
