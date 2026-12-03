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

            Dictionary<ulong, AssetEntry> bitmaps = BitmapByName(assets);
            long slots = 0;
            long resolved = 0;
            int failed = 0;
            Dictionary<string, int> codes = new();
            Dictionary<ulong, int> classes = new();
            List<string> failures = new();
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
                            MaterialData material = MaterialDecoder.Read(stream, entry.ArchivePath, entry.Hit);
                            classes[material.Head.ClassHash] = classes.GetValueOrDefault(material.Head.ClassHash) + 1;
                            codes[material.Code] = codes.GetValueOrDefault(material.Code) + 1;
                            slots += material.Slots.Count;
                            resolved += material.Slots.Count(slot => bitmaps.ContainsKey(slot.TextureHash));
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
            context.Output.WriteLine(
                $"materials: {CliFormat.N(materials.Entries.Count)} (Material_Z {CliFormat.N(materials.Entries.Count - animation)}, MaterialAnim_Z {CliFormat.N(animation)}), archives: {CliFormat.N(materials.Archives.Count)}, slots: {CliFormat.N(slots)}, resolved: {CliFormat.N(resolved)}, failed: {CliFormat.N(failed)}, scanned: {CliFormat.N(materials.Scanned)}, cached: {CliFormat.N(materials.Cached)}, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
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
                && CliCatalogFailures.FailedCount(materials.Failures) == 0
                && resolved == slots ? 0 : 2;
        });
    }

    internal static int Material(CliContext context, string gameRoot, string hashText)
    {
        ulong nameHash = CliHash.Require(hashText);
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            MaterialCatalog materials = MaterialCatalog.Load(profile);
            AssetCatalog assets = AssetCatalog.Load(profile);
            Dictionary<ulong, AssetEntry> bitmaps = BitmapByName(assets);
            List<MaterialEntry> matches = materials.Entries
                .Where(entry => entry.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(1, $"no Material_Z row named 0x{nameHash:X16}.");
            }

            foreach (IGrouping<string, MaterialEntry> group in matches.GroupBy(
                entry => entry.ArchivePath))
            {
                using FileStream stream = new(
                    group.Key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                foreach (MaterialEntry entry in group)
                {
                    MaterialData material = MaterialDecoder.Read(stream, entry.ArchivePath, entry.Hit);
                    context.Output.WriteLine(
                        $"{Path.GetFileName(entry.ArchivePath)} 0x{entry.NameHash:X16} offset {entry.Offset}");
                    context.Output.WriteLine(
                        $"  {material.Head.ClassHash switch { MaterialHead.MaterialClass => "Material_Z", _ => "MaterialAnim_Z" }}, version {material.Version}, {material.Code}, {material.Slots.Count} slots, mask 0x{material.Mask:X16}");
                    foreach (MaterialSlot slot in material.Slots)
                    {
                        string texture = bitmaps.TryGetValue(slot.TextureHash, out AssetEntry? bitmap)
                            ? $"{Path.GetFileName(bitmap.ArchivePath)} 0x{slot.TextureHash:X16}"
                            : $"missing 0x{slot.TextureHash:X16}";
                        context.Output.WriteLine(
                            $"  {slot.Index,2} {slot.Role.Authoring,-28} {slot.Role.Binding,-22} {texture}");
                    }
                }
            }

            return 0;
        });
    }

    private static Dictionary<ulong, AssetEntry> BitmapByName(AssetCatalog catalog) =>
        catalog.Entries
            .Where(entry => entry.IsBitmap)
            .GroupBy(entry => entry.NameHash)
            .ToDictionary(group => group.Key, group => group.First());
}
