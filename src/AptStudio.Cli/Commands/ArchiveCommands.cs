// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Cli;

internal static class ArchiveCommands
{
    internal static int Scan(CliContext context, string gameRoot)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        List<CatalogFailure> discoveryFailures = new();
        string[] files = CliGameFiles.FindDpcs(profile, discoveryFailures);

        // Build detection is advisory: an unrecognized build may still contain supported archives.
        context.Output.WriteLine($"build: {DescribeBuild(profile.Build)}");

        Stopwatch watch = Stopwatch.StartNew();
        List<(string Path, DpcArchive Archive)> parsed = new();
        List<string> failures = new();
        int failed = CliCatalogFailures.Report(context, discoveryFailures);
        foreach (string file in files)
        {
            try
            {
                DpcArchive archive = DpcArchive.Open(file);
                parsed.Add((file, archive));
                context.Output.WriteLine(
                    $"{Path.GetFileName(file),-28} {archive.Header.Kind,-7} {CliFormat.N(archive.Entries.Count),7} + {CliFormat.N(archive.SecondaryEntries.Count),6} rows  {archive.BodyLocation,-8} {CliFormat.N(archive.Length),14} B");
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                failed++;
                failures.Add(ex.Message);
                context.Output.WriteLine($"{Path.GetFileName(file),-28} ERROR");
            }
        }

        if (parsed.Exists(item => item.Archive.BodyLocation == BodyLocation.External))
        {
            try
            {
                // External rows address the raw common file, independently of its row table.
                using FileStream common = new(
                    profile.CommonArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                long length = common.Length;
                int external = 0;
                int outside = 0;
                foreach ((string path, DpcArchive archive) in parsed)
                {
                    if (archive.BodyLocation != BodyLocation.External)
                    {
                        continue;
                    }

                    foreach (DpcEntry entry in archive.Entries.Concat(archive.SecondaryEntries))
                    {
                        external++;
                        if (entry.BodyOffset + entry.CompressedSize > length)
                        {
                            outside++;
                            failed++;
                            failures.Add($"{Path.GetFileName(path)}: row name 0x{entry.NameHash:X16} is outside COMMON.");
                        }
                    }
                }

                context.Output.WriteLine(
                    $"external extents checked against COMMON: {CliFormat.N(external)}, outside: {CliFormat.N(outside)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
                failures.Add($"DATAS/COMMON.DPC: external extents were not checked: {ex.Message}");
            }
        }

        watch.Stop();
        context.Output.WriteLine(
            $"files: {CliFormat.N(files.Length)}, parsed: {CliFormat.N(parsed.Count)}, failed: {CliFormat.N(failed)}, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
        foreach (string failure in failures)
        {
            context.Error.WriteLine(failure);
        }

        return failed == 0 ? 0 : 2;
    }

    private static string DescribeBuild(GameBuildInfo build)
    {
        string status = build.Status.ToString().ToLowerInvariant();
        return build.DisplayVersion is { } version ? $"{status} {version}" : status;
    }

    internal static int List(CliContext context, string gameRoot, bool rebuildCache)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.ExpectedIo(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            TextureCatalog catalog = TextureCatalog.Load(profile, rebuildCache);
            Dictionary<string, int> byFormat = new(StringComparer.Ordinal);
            int volumes = 0;
            int unknownCodec = 0;
            foreach (CatalogArchive archive in catalog.Archives)
            {
                string name = Path.GetFileName(archive.Path);
                if (archive.IsExternal)
                {
                    if (archive.ExternalBitmapReferences > 0)
                    {
                        context.Output.WriteLine(
                            $"{name,-28} {CliFormat.N(archive.ExternalBitmapReferences),7} bitmap refs in another archive (not listed)");
                    }

                    continue;
                }

                foreach (TextureEntry texture in archive.Textures)
                {
                    BitmapHead head = texture.Head;
                    string format = head.Format.DisplayName;
                    byFormat[format] = byFormat.GetValueOrDefault(format) + 1;
                    if (head.Kind == BitmapKind.Volume)
                    {
                        volumes++;
                    }

                    if (head.Format.Codec == TextureCodec.Unknown)
                    {
                        unknownCodec++;
                    }

                    string dimensions = head.Kind == BitmapKind.Volume
                        ? $"volume w={head.Width}"
                        : $"{head.Width}x{head.Height}";
                    context.Output.WriteLine(
                        $"{name,-28} 0x{head.NameHash:X16} {format,-16} {dimensions,-14} {head.MipCount,2} mips {head.Surfaces} surfaces {(head.Storage == BitmapStorage.Raw ? "raw" : "lz4")}");
                }
            }

            watch.Stop();
            context.Output.WriteLine();
            foreach (CatalogArchive archive in catalog.Archives
                .Where(item => !item.IsExternal && item.TextureCount > 0)
                .OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
            {
                context.Output.WriteLine(
                    $"{Path.GetFileName(archive.Path),-28} {CliFormat.N(archive.TextureCount),7} textures {(archive.FromCache ? "cached" : "scanned")}");
            }

            context.Output.WriteLine("formats:");
            foreach ((string format, int count) in byFormat.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal))
            {
                context.Output.WriteLine($"  {format,-18} {CliFormat.N(count),7}");
            }

            int cachedArchives = catalog.Archives.Count(
                item => !item.IsExternal && item.TextureCount > 0 && item.FromCache);
            int scannedArchives = catalog.Archives.Count(
                item => !item.IsExternal && item.TextureCount > 0 && !item.FromCache);
            int externalArchives = catalog.Archives.Count(item => item.IsExternal);
            int externalReferences = catalog.Archives.Sum(item => item.ExternalBitmapReferences);
            int failures = CliCatalogFailures.FailedCount(catalog.Failures);
            context.Output.WriteLine(
                $"textures: {CliFormat.N(catalog.Textures.Count)}, previewable: {CliFormat.N(catalog.PreviewableCount)}, volumes: {CliFormat.N(volumes)}, unknown codec: {CliFormat.N(unknownCodec)}, external archives: {CliFormat.N(externalArchives)}, external bitmap refs: {CliFormat.N(externalReferences)}, cached: {CliFormat.N(cachedArchives)}, scanned: {CliFormat.N(scannedArchives)}, files: {CliFormat.N(catalog.FileCount)}, failed: {CliFormat.N(failures)}, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
            foreach (CatalogFailure failure in catalog.Failures)
            {
                context.Error.WriteLine(failure.Message);
            }

            return failures == 0 ? 0 : 2;
        });
    }
}
