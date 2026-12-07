// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Materials;
using AptStudio.Core.Textures;

namespace AptStudio.Cli;

internal static class MaterialCommands
{
    internal static int Materials(CliContext context, string gameRoot, bool rebuild)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.ExpectedIo(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            MaterialCatalog materials = MaterialCatalog.Load(profile, rebuild);
            AssetCatalog assets = AssetCatalog.Load(profile);
            int assetFailed = CliCatalogFailures.Report(context, assets.Failures);

            BitmapBodyResolver bitmaps = new(assets.Entries);
            Dictionary<ulong, BodyOccurrenceResolution> bitmapResolutions = new();
            long slots = 0;
            long resolved = 0;
            long ambiguous = 0;
            int failed = 0;
            bool partialDependency = false;
            int dependencyIssues = 0;
            Dictionary<string, int> codes = new();
            Dictionary<ulong, int> classes = new();
            List<string> failures = new();
            HashSet<ulong> reportedAmbiguous = new();
            HashSet<ulong> reportedDiagnostics = new();
            BodyOccurrenceResolution ResolveBitmap(ulong hash)
            {
                if (!bitmapResolutions.TryGetValue(hash, out BodyOccurrenceResolution? resolution))
                {
                    resolution = bitmaps.Resolve(hash);
                    bitmapResolutions.Add(hash, resolution);
                }

                return resolution;
            }

            foreach (IGrouping<string, MaterialEntry> group in materials.Entries.GroupBy(
                entry => entry.ArchivePath))
            {
                try
                {
                    using FileStream stream = new(
                        group.Key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    foreach (MaterialEntry entry in group)
                    {
                        try
                        {
                            MaterialData material = MaterialDecoder.Read(stream, entry);
                            classes[material.Head.ClassHash] = classes.GetValueOrDefault(material.Head.ClassHash) + 1;
                            codes[material.Code] = codes.GetValueOrDefault(material.Code) + 1;
                            foreach (MaterialSlot slot in material.Slots)
                            {
                                slots++;
                                BodyOccurrenceResolution bitmap = ResolveBitmap(slot.TextureHash);
                                if (bitmap.IsResolved)
                                {
                                    resolved++;
                                    if (bitmap.Diagnostics.Count > 0)
                                    {
                                        // Rejected candidates count even after the diagnostic limit.
                                        partialDependency = true;
                                        if (reportedDiagnostics.Add(slot.TextureHash))
                                        {
                                            dependencyIssues++;
                                            if (failures.Count < 10)
                                            {
                                                failures.Add(
                                                    $"texture 0x{slot.TextureHash:X16}: "
                                                    + string.Join(" ", bitmap.Diagnostics));
                                            }
                                        }
                                    }

                                    continue;
                                }

                                if (bitmap.Kind == BodyOccurrenceKind.Ambiguous)
                                {
                                    ambiguous++;
                                    if (reportedAmbiguous.Add(slot.TextureHash)
                                        && failures.Count < 10)
                                    {
                                        failures.Add(
                                            $"texture 0x{slot.TextureHash:X16} is ambiguous. "
                                            + string.Join(" ", bitmap.Diagnostics));
                                    }
                                }
                            }
                        }
                        catch (InvalidDataException ex)
                        {
                            failed++;
                            if (failures.Count < 10)
                            {
                                failures.Add(ex.Message);
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed += group.Count();
                    if (failures.Count < 10)
                    {
                        failures.Add(ex.Message);
                    }
                }
            }

            watch.Stop();
            int animation = classes.GetValueOrDefault(MaterialHead.AnimClass);
            int countedAssetFailures = slots > 0 ? assetFailed : 0;
            context.Output.WriteLine(
                $"materials: {CliFormat.N(materials.Entries.Count)} (Material_Z {CliFormat.N(materials.Entries.Count - animation)}, MaterialAnim_Z {CliFormat.N(animation)}), archives: {CliFormat.N(materials.Archives.Count)}, slots: {CliFormat.N(slots)}, resolved: {CliFormat.N(resolved)}, ambiguous: {CliFormat.N(ambiguous)}, unresolved: {CliFormat.N(slots - resolved)}, failed: {CliFormat.N(failed + countedAssetFailures)}, dependency issues: {CliFormat.N(dependencyIssues)}, scanned: {CliFormat.N(materials.Scanned)}, cached: {CliFormat.N(materials.Cached)}, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
            foreach ((string code, int count) in codes.OrderByDescending(pair => pair.Value).Take(12))
            {
                context.Output.WriteLine($"  {code,-32} {CliFormat.N(count),8}");
            }

            foreach (CatalogFailure failure in materials.Failures)
            {
                context.Error.WriteLine(failure.Message);
            }

            foreach (string failure in failures)
            {
                context.Error.WriteLine(failure);
            }

            return failed == 0
                && ambiguous == 0
                && !partialDependency
                && CliCatalogFailures.FailedCount(materials.Failures) == 0
                && resolved == slots
                && countedAssetFailures == 0 ? 0 : 2;
        });
    }

    internal static int Material(CliContext context, string gameRoot, string hashText)
    {
        ulong nameHash = CliHash.Require(hashText);
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            MaterialCatalog materials = MaterialCatalog.Load(profile);
            int materialFailed = CliCatalogFailures.Report(context, materials.Failures);
            AssetCatalog assets = AssetCatalog.Load(profile);
            int assetFailed = CliCatalogFailures.Report(context, assets.Failures);
            BitmapBodyResolver bitmaps = new(assets.Entries);
            Dictionary<ulong, BodyOccurrenceResolution> bitmapResolutions = new();
            bool partial = materialFailed > 0 || assetFailed > 0;
            HashSet<ulong> reportedDiagnostics = new();
            BodyOccurrenceResolution ResolveBitmap(ulong hash)
            {
                if (!bitmapResolutions.TryGetValue(hash, out BodyOccurrenceResolution? resolution))
                {
                    resolution = bitmaps.Resolve(hash);
                    bitmapResolutions.Add(hash, resolution);
                }

                return resolution;
            }

            List<MaterialEntry> matches = materials.Entries
                .Where(entry => entry.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                int catalogFailed = materialFailed + assetFailed;
                throw new CliCommandException(
                    partial ? 2 : 1,
                    CliCatalogFailures.Missing("Material_Z row", nameHash, catalogFailed));
            }

            foreach (IGrouping<string, MaterialEntry> group in matches.GroupBy(
                entry => entry.ArchivePath))
            {
                try
                {
                    using FileStream stream = new(
                        group.Key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    foreach (MaterialEntry entry in group)
                    {
                         MaterialData material = MaterialDecoder.Read(stream, entry);
                        context.Output.WriteLine(
                            $"{Path.GetFileName(entry.ArchivePath)} 0x{entry.NameHash:X16} offset {entry.Offset}");
                        context.Output.WriteLine(
                            $"  {(material.IsAnimation ? "MaterialAnim_Z" : "Material_Z")}, version {material.Version}, {material.Code}, {material.Slots.Count} slots, mask 0x{material.Mask:X16}");
                        foreach (MaterialSlot slot in material.Slots)
                        {
                            BodyOccurrenceResolution bitmap = ResolveBitmap(slot.TextureHash);
                            if (bitmap.IsResolved
                                && bitmap.Diagnostics.Count > 0
                                && reportedDiagnostics.Add(slot.TextureHash))
                            {
                                context.Error.WriteLine(
                                    $"texture 0x{slot.TextureHash:X16}: "
                                    + string.Join(" ", bitmap.Diagnostics));
                                partial = true;
                            }

                            string texture = bitmap.IsResolved
                                && bitmap.RepresentativeRow is { } row
                                    ? $"{Path.GetFileName(row.ArchivePath)} 0x{slot.TextureHash:X16}"
                                    : bitmap.Kind switch
                                    {
                                        BodyOccurrenceKind.Ambiguous =>
                                            $"ambiguous 0x{slot.TextureHash:X16} "
                                            + $"({bitmap.Occurrences.Count} bodies)",
                                        BodyOccurrenceKind.Unavailable =>
                                            $"unavailable 0x{slot.TextureHash:X16}",
                                        _ => $"missing 0x{slot.TextureHash:X16}",
                                    };
                            if (!bitmap.IsResolved)
                            {
                                // Empty slots have no row, so every unresolved row is a dependency failure.
                                partial = true;
                            }

                            context.Output.WriteLine(
                                $"  {slot.Index,2} {slot.Role.Authoring,-28} {slot.Role.Binding,-22} {texture}");
                        }
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException
                    or UnauthorizedAccessException)
                {
                    partial = true;
                    context.Error.WriteLine(
                        $"{Path.GetFileName(group.Key)}: {ex.Message}");
                }
            }

            return partial ? 2 : 0;
        });
    }

}
