// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;

namespace AptStudio.Cli;

internal static class GeometryCommands
{
    internal static int Mesh(CliContext context, string gameRoot, string hashText)
    {
        ulong nameHash = CliHash.Require(hashText);
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.ExpectedIo(1, () =>
        {
            AssetCatalog catalog = AssetCatalog.Load(profile);
            List<AssetEntry> matches = catalog.Entries
                .Where(entry => entry.ClassHash == AssetClass.Mesh && entry.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(1, $"no Mesh_Z row named 0x{nameHash:X16}.");
            }

            int failed = 0;
            int unavailable = CliBodies.ReportUnavailableBodies(context, matches);
            foreach (AssetEntry entry in matches.Where(entry => entry.BodyAvailable))
            {
                try
                {
                    using FileStream stream = new(
                        entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    MeshData mesh = MeshDecoder.Read(stream, entry.BodyArchivePath, entry.Row);
                    context.Output.WriteLine(
                        $"{Path.GetFileName(entry.ArchivePath)} 0x{entry.NameHash:X16} offset {entry.Row.Offset}{(entry.IsExternal ? " body COMMON.DPC" : "")}");
                    int groupCount = 0;
                    foreach (MeshIndexSet item in mesh.IndexSets)
                    {
                        groupCount += item.Groups.Count;
                    }

                    context.Output.WriteLine(
                        $"  version {mesh.Head.Version}, {mesh.Head.Storage}, body {CliFormat.N(mesh.Head.BodySize)}, streams {mesh.Streams.Count}, index sets {mesh.IndexSets.Count}, groups {groupCount}");
                    for (int index = 0; index < mesh.Streams.Count; index++)
                    {
                        MeshStream item = mesh.Streams[index];
                        context.Output.WriteLine(
                            $"  stream {index}: {CliFormat.N(item.VertexCount)} vertices, stride {item.Stride}, flags 0x{item.Flags:X4}");
                    }

                    for (int index = 0; index < mesh.IndexSets.Count; index++)
                    {
                        MeshIndexSet item = mesh.IndexSets[index];
                        context.Output.WriteLine(
                            $"  indices {index}: {CliFormat.N(item.IndexCount)} ({CliFormat.N(item.IndexCount / 3)} triangles), u{item.IndexSize * 8}, flags 0x{item.Flags:X4}");
                    }

                    for (int setIndex = 0; setIndex < mesh.IndexSets.Count; setIndex++)
                    {
                        for (int groupIndex = 0; groupIndex < mesh.IndexSets[setIndex].Groups.Count; groupIndex++)
                        {
                            MeshGroup item = mesh.IndexSets[setIndex].Groups[groupIndex];
                            context.Output.WriteLine(
                                $"  group {setIndex}.{groupIndex}: {CliFormat.N(item.VertexCount)} vertices, {CliFormat.N(item.FaceCount)} triangles, offsets {CliFormat.N(item.VertexOffset)}/{CliFormat.N(item.IndexOffset)}");
                        }
                    }

                    if (mesh.Streams.Count == 0)
                    {
                        context.Output.WriteLine("  empty mesh (no geometry)");
                        continue;
                    }

                    MeshGeometry geometry = mesh.ToGeometry();
                    context.Output.WriteLine(
                        $"  bounds min ({CliFormat.F(geometry.Min.X)}, {CliFormat.F(geometry.Min.Y)}, {CliFormat.F(geometry.Min.Z)}) max ({CliFormat.F(geometry.Max.X)}, {CliFormat.F(geometry.Max.Y)}, {CliFormat.F(geometry.Max.Z)})");
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException
                    or UnauthorizedAccessException or NotSupportedException)
                {
                    failed++;
                    context.Error.WriteLine(
                        $"{Path.GetFileName(entry.ArchivePath)} 0x{entry.NameHash:X16}: {ex.Message}");
                }
            }

            return failed + unavailable == 0 ? 0 : 2;
        });
    }

    internal static int Skins(CliContext context, string gameRoot)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.ExpectedIo(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            AssetCatalog assets = AssetCatalog.Load(profile);
            int rows = assets.Entries.Count(entry => entry.ClassHash == AssetClass.Skin);
            List<string> failures = new();
            HashSet<string> meshErrors = new(StringComparer.Ordinal);
            int failed = 0;
            int meshFailed = 0;
            Func<ulong, int?> vertices = MeshVertexLookup(
                assets,
                error =>
                {
                    if (meshErrors.Add(error))
                    {
                        meshFailed++;
                        if (failures.Count < 10)
                        {
                            failures.Add(error);
                        }
                    }
                });
            HashSet<(string Path, long Offset)> seen = new();
            Dictionary<ushort, int> versions = new();
            Dictionary<int, int> strides = new();
            int bodies = 0;
            int parts = 0;
            int skinned = 0;
            int packets = 0;
            int bones = 0;
            long verticesTotal = 0;
            foreach (AssetEntry entry in assets.Entries)
            {
                if (entry.ClassHash != AssetClass.Skin
                    || !seen.Add((entry.BodyArchivePath, entry.Row.BodyOffset)))
                {
                    continue;
                }

                if (!entry.BodyAvailable)
                {
                    failed++;
                    if (failures.Count < 10)
                    {
                        failures.Add(
                            entry.BodyError ?? $"skin 0x{entry.NameHash:X16} has no readable body.");
                    }

                    continue;
                }

                bodies++;
                try
                {
                    using FileStream stream = new(
                        entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    SkinData skin = SkinDecoder.Read(
                        stream, entry.BodyArchivePath, entry.Row, vertices);
                    versions[skin.Head.Version] = versions.GetValueOrDefault(skin.Head.Version) + 1;
                    parts += skin.Parts.Length;
                    bones += skin.Bones.Length;
                    foreach (SkinPart part in skin.Parts)
                    {
                        if (part.VertexCount == 0)
                        {
                            continue;
                        }

                        skinned++;
                        verticesTotal += part.VertexCount;
                        strides[part.Stride] = strides.GetValueOrDefault(part.Stride) + 1;
                        if (part.PacketsParsed)
                        {
                            packets++;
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

            watch.Stop();
            context.Output.WriteLine(
                $"skins: {CliFormat.N(rows)} rows, {CliFormat.N(bodies)} bodies, parts: {CliFormat.N(parts)}, skinned: {CliFormat.N(skinned)}, vertices: {CliFormat.N(verticesTotal)}, packets: {CliFormat.N(packets)}, bones: {CliFormat.N(bones)}, versions: {string.Join(", ", versions.OrderBy(p => p.Key).Select(p => $"v{p.Key}={CliFormat.N(p.Value)}"))}, strides: {string.Join(", ", strides.OrderBy(p => p.Key).Select(p => $"{p.Key}={CliFormat.N(p.Value)}"))}, failed: {CliFormat.N(failed + meshFailed)}, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
            foreach (string failure in failures)
            {
                context.Error.WriteLine(failure);
            }

            return failed + meshFailed == 0 ? 0 : 2;
        });
    }

    internal static int Skin(CliContext context, string gameRoot, string hashText)
    {
        ulong nameHash = CliHash.Require(hashText);
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            AssetCatalog assets = AssetCatalog.Load(profile);
            List<AssetEntry> matches = assets.Entries
                .Where(entry => entry.ClassHash == AssetClass.Skin && entry.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(1, $"no Skin_Z row named 0x{nameHash:X16}.");
            }

            int unavailable = CliBodies.ReportUnavailableBodies(context, matches);
            HashSet<string> meshErrors = new(StringComparer.Ordinal);
            Func<ulong, int?> vertices = MeshVertexLookup(
                assets,
                error =>
                {
                    if (meshErrors.Add(error))
                    {
                        context.Error.WriteLine(error);
                    }
                });

            foreach (AssetEntry entry in matches.Where(entry => entry.BodyAvailable))
            {
                using FileStream stream = new(
                    entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                SkinData skin = SkinDecoder.Read(
                    stream, entry.BodyArchivePath, entry.Row, vertices);
                string external = entry.IsExternal ? " body COMMON.DPC" : string.Empty;
                context.Output.WriteLine(
                    $"{Path.GetFileName(entry.ArchivePath)} 0x{skin.Head.NameHash:X16} offset {entry.Row.Offset}{external}");
                context.Output.WriteLine(
                    $"  version {skin.Head.Version}, {skin.Head.Storage}, body {CliFormat.N(skin.Head.BodySize)}, stored {CliFormat.N(skin.Head.StoredSize)}, meshes {skin.MeshLinks.Length}, parts {skin.Parts.Length}, bones {skin.Bones.Length}");
                SkinBinding? binding = null;
                try
                {
                    binding = SkinBinding.Read(stream, entry.BodyArchivePath, entry.Row);
                }
                catch (InvalidDataException)
                {
                }

                string skeleton = binding is null
                    ? "unreadable"
                    : binding.HasSkeleton ? $"0x{binding.SkeletonRoot:X16}" : "none";
                context.Output.WriteLine($"  skeleton {skeleton}");
                foreach (SkinPart part in skin.Parts)
                {
                    string packets = part.PacketsParsed
                        ? $"{part.PacketCount} packet{(part.PacketCount == 1 ? string.Empty : "s")} 0x{part.MaterialHash:X16}"
                        : "packets not measured";
                    context.Output.WriteLine(
                        $"  part {part.Index,2}: mesh 0x{part.MeshHash:X16}, {CliFormat.N(part.VertexCount)} vertices, stride {part.Stride}, {packets}");
                }
            }

            return unavailable + meshErrors.Count == 0 ? 0 : 2;
        });
    }

    internal static int Pose(
        CliContext context,
        string gameRoot,
        string skinText,
        string boneText,
        string angleText,
        string axisText)
    {
        if (!CliHash.TryParse(skinText, out ulong skinHash)
            || !CliHash.TryParse(boneText, out ulong boneHash))
        {
            throw new CliCommandException(1, "skin and bone must be 64-bit hex hashes.");
        }

        if (!float.TryParse(angleText, NumberStyles.Float, CultureInfo.InvariantCulture, out float degrees))
        {
            throw new CliCommandException(1, $"'{angleText}' is not an angle.");
        }

        if (!float.IsFinite(degrees))
        {
            throw new CliCommandException(1, "angle must be finite.");
        }

        Vector3 axis = axisText.ToLowerInvariant() switch
        {
            "x" => Vector3.UnitX,
            "y" => Vector3.UnitY,
            "z" => Vector3.UnitZ,
            _ => new Vector3(float.NaN),
        };
        if (!float.IsFinite(axis.X))
        {
            throw new CliCommandException(1, $"axis '{axisText}' is not x, y, or z.");
        }

        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            AssetCatalog assets = AssetCatalog.Load(profile);
            List<AssetEntry> skinMatches = assets.Entries
                .Where(entry => entry.ClassHash == AssetClass.Skin && entry.NameHash == skinHash)
                .ToList();
            if (skinMatches.Count == 0)
            {
                throw new CliCommandException(1, $"no Skin_Z row named 0x{skinHash:X16}.");
            }

            int unavailable = CliBodies.ReportUnavailableBodies(context, skinMatches);
            AssetEntry? skinRow = skinMatches
                .Where(entry => entry.BodyAvailable)
                .GroupBy(entry => (entry.BodyArchivePath, entry.Row.BodyOffset))
                .Select(group => group
                    .OrderBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase)
                    .First())
                .FirstOrDefault();
            if (skinRow is null)
            {
                return 2;
            }

            Dictionary<ulong, AssetEntry> meshRows = new();
            foreach (AssetEntry entry in assets.Entries)
            {
                if (entry.ClassHash == AssetClass.Mesh)
                {
                    if (!meshRows.TryGetValue(entry.NameHash, out AssetEntry? existing)
                        || (!existing.BodyAvailable && entry.BodyAvailable))
                    {
                        meshRows[entry.NameHash] = entry;
                    }
                }
            }

            int unavailableMeshes = 0;
            HashSet<ulong> reportedMeshBodies = new();
            Dictionary<ulong, MeshGeometry?> meshes = new();
            MeshGeometry? Geometry(ulong hash)
            {
                if (meshes.TryGetValue(hash, out MeshGeometry? cached))
                {
                    return cached;
                }

                if (!meshRows.TryGetValue(hash, out AssetEntry? row))
                {
                    return null;
                }

                if (!row.BodyAvailable)
                {
                    if (reportedMeshBodies.Add(hash))
                    {
                        context.Error.WriteLine(row.BodyError);
                        unavailableMeshes++;
                    }

                    return null;
                }

                using FileStream stream = new(
                    row.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                MeshData data = MeshDecoder.Read(stream, row.BodyArchivePath, row.Row);
                MeshGeometry geometry;
                if (data.Streams.Count == 0)
                {
                    geometry = new MeshGeometry([], [], Vector3.Zero, Vector3.Zero);
                }
                else
                {
                    try
                    {
                        geometry = data.ToGeometry();
                    }
                    catch (NotSupportedException ex)
                    {
                        throw new InvalidDataException(
                            $"mesh 0x{hash:X16} cannot be projected for pose use: "
                            + ex.Message,
                            ex);
                    }
                }

                meshes.Add(hash, geometry);
                return geometry;
            }

            int? Verts(ulong hash) => Geometry(hash)?.Positions.Length;

            SkinData skin;
            SkinBinding binding;
            using (FileStream stream = new(
                skinRow.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                skin = SkinDecoder.Read(stream, skinRow.BodyArchivePath, skinRow.Row, Verts);
                binding = SkinBinding.Read(stream, skinRow.BodyArchivePath, skinRow.Row);
            }

            if (!binding.HasSkeleton)
            {
                throw new CliCommandException(1, $"skin 0x{skinHash:X16} has no skeleton.");
            }

            SkeletonCatalog skeletons = SkeletonCatalog.Load(profile);
            SkeletonEntry? skeletonRow = skeletons.Entries
                .Where(entry => entry.NameHash == binding.SkeletonRoot)
                .OrderBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (skeletonRow is null)
            {
                throw new CliCommandException(
                    1, $"skeleton 0x{binding.SkeletonRoot:X16} is not in the catalog.");
            }

            SkeletonData skeleton;
            using (FileStream stream = new(
                skeletonRow.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                skeleton = SkeletonDecoder.Read(stream, skeletonRow.ArchivePath, skeletonRow.Hit);
            }

            SkinDeformer deformer = SkinDeformer.Create(skin, skeleton, Geometry);
            SkinPaletteBone? target = deformer.Bones.FirstOrDefault(
                bone => bone.NameHash == boneHash);
            if (target is null)
            {
                throw new CliCommandException(
                    1, $"bone 0x{boneHash:X16} is not in skin 0x{skinHash:X16}.");
            }

            MeshGeometry bind = deformer.Deform(null);
            MeshGeometry posed = deformer.Deform(new Dictionary<int, Quaternion>
            {
                [target.SkeletonBone] = Quaternion.CreateFromAxisAngle(
                    axis, degrees * MathF.PI / 180f),
            });
            int moved = 0;
            double max = 0;
            for (int index = 0; index < bind.Positions.Length; index++)
            {
                double distance = Vector3.Distance(bind.Positions[index], posed.Positions[index]);
                if (distance > 1e-4)
                {
                    moved++;
                }

                max = Math.Max(max, distance);
            }

            context.Output.WriteLine(
                $"pose: skin 0x{skin.Head.NameHash:X16} skeleton 0x{skeleton.Head.NameHash:X16}");
            context.Output.WriteLine(
                $"  parts {CliFormat.N(deformer.Parts.Count)} of {CliFormat.N(skin.Parts.Length)}, bones {CliFormat.N(deformer.Bones.Count)} of {CliFormat.N(skin.Bones.Length)}");
            context.Output.WriteLine(
                $"  bone 0x{boneHash:X16} skeleton index {target.SkeletonBone}, axis {axisText.ToLowerInvariant()}, angle {degrees:F1}");
            context.Output.WriteLine(
                $"  bind bounds ({bind.Min.X:F3},{bind.Min.Y:F3},{bind.Min.Z:F3})..({bind.Max.X:F3},{bind.Max.Y:F3},{bind.Max.Z:F3})");
            context.Output.WriteLine(
                $"  posed bounds ({posed.Min.X:F3},{posed.Min.Y:F3},{posed.Min.Z:F3})..({posed.Max.X:F3},{posed.Max.Y:F3},{posed.Max.Z:F3}), moved {CliFormat.N(moved)} of {CliFormat.N(bind.Positions.Length)}, max {max:F3}, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
            return unavailable + unavailableMeshes == 0 ? 0 : 2;
        });
    }

    private static Func<ulong, int?> MeshVertexLookup(
        AssetCatalog assets,
        Action<string>? reportUnavailable = null)
    {
        Dictionary<ulong, AssetEntry> rows = new();
        foreach (AssetEntry entry in assets.Entries)
        {
            if (entry.ClassHash == AssetClass.Mesh)
            {
                if (!rows.TryGetValue(entry.NameHash, out AssetEntry? existing)
                    || (!existing.BodyAvailable && entry.BodyAvailable))
                {
                    rows[entry.NameHash] = entry;
                }
            }
        }

        HashSet<ulong> reported = new();
        Dictionary<ulong, int?> cache = new();
        return mesh =>
        {
            if (cache.TryGetValue(mesh, out int? known))
            {
                return known;
            }

            int? result = null;
            if (rows.TryGetValue(mesh, out AssetEntry? row))
            {
                if (!row.BodyAvailable)
                {
                    if (reported.Add(mesh))
                    {
                        reportUnavailable?.Invoke(
                            row.BodyError ?? $"mesh 0x{mesh:X16} has no readable body.");
                    }

                    result = null;
                }
                else
                {
                    try
                    {
                        using FileStream stream = new(
                            row.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        MeshData data = MeshDecoder.Read(stream, row.BodyArchivePath, row.Row);
                        result = data.Streams.Count > 0 ? data.Streams[0].VertexCount : 0;
                    }
                    catch (InvalidDataException)
                    {
                        result = null;
                    }
                }
            }

            cache[mesh] = result;
            return result;
        };
    }
}
