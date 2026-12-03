// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Skeletons;

namespace AptStudio.Cli;

internal static class AnimationCommands
{
    internal static int Animation(CliContext context, string gameRoot, string hashText)
    {
        ulong nameHash = CliHash.Require(hashText);
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            AssetCatalog assets = AssetCatalog.Load(profile);
            List<AssetEntry> matches = assets.Entries
                .Where(entry => entry.ClassHash == AssetClass.Animation && entry.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(
                    1, $"no Animation_Z row named 0x{nameHash:X16}.");
            }

            int unavailable = CliBodies.ReportUnavailableBodies(context, matches);
            foreach (IGrouping<(string Path, long Offset), AssetEntry> group in matches
                .Where(entry => entry.BodyAvailable)
                .GroupBy(entry => (entry.BodyArchivePath, entry.Row.BodyOffset)))
            {
                AssetEntry entry = group.First();
                using FileStream stream = new(
                    entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                AnimationData animation = AnimationDecoder.Read(stream, entry.BodyArchivePath, entry.Row);
                string external = entry.IsExternal ? " body COMMON.DPC" : string.Empty;
                context.Output.WriteLine(
                    $"{Path.GetFileName(entry.ArchivePath)} 0x{animation.Head.NameHash:X16} offset {entry.Row.Offset}{external}");
                context.Output.WriteLine(
                    $"  rows {group.Count()} across {group.Select(item => item.ArchivePath).Distinct().Count()} archives");
                string keys = animation.KeyCount is uint count
                    ? $", keys {CliFormat.N(count)}"
                    : string.Empty;
                context.Output.WriteLine(
                    $"  duration {animation.Duration:0.###}s{keys}, {animation.Encoding}, packed bits {CliFormat.N(animation.PackedBits)}, flags 0x{animation.Flags:X4}");
                if (animation.Encoding == AnimationEncoding.Packed)
                {
                    context.Output.WriteLine(
                        $"  bones {animation.Bones.Count} ({animation.AnimatedBones} animated, {animation.BaseBones} base), stream at 0x{animation.PackedStreamOffset:X}, extra {animation.Head.ExtraSize}");
                }
                else
                {
                    context.Output.WriteLine(
                        $"  frame entries {CliFormat.N(animation.FrameEntries)}, track terminators {CliFormat.N(animation.FrameTerminators)}, extra {animation.Head.ExtraSize}");
                }

                foreach (AnimationBone bone in animation.Bones.Take(32))
                {
                    context.Output.WriteLine(
                        $"  bone 0x{bone.NameHash:X16} bits {bone.BitOffset} +{bone.BitLength}");
                }
            }

            return unavailable == 0 ? 0 : 2;
        });
    }

    internal static int AnimationClipCommand(
        CliContext context,
        string gameRoot,
        string hashText,
        string? frameText)
    {
        ulong nameHash = CliHash.Require(hashText);
        int frame = 0;
        if (frameText is not null
            && !int.TryParse(
                frameText,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out frame))
        {
            throw new CliCommandException(1, $"'{frameText}' is not a frame number.");
        }

        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            AssetCatalog assets = AssetCatalog.Load(profile);
            List<AssetEntry> matches = assets.Entries
                .Where(row => row.ClassHash == AssetClass.Animation && row.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(
                    1, $"no Animation_Z row named 0x{nameHash:X16}.");
            }

            int unavailable = CliBodies.ReportUnavailableBodies(context, matches);
            AssetEntry? entry = matches
                .Where(row => row.BodyAvailable)
                .GroupBy(row => (row.BodyArchivePath, row.Row.BodyOffset))
                .Select(group => group
                    .OrderBy(row => row.ArchivePath, StringComparer.OrdinalIgnoreCase)
                    .First())
                .FirstOrDefault();
            if (entry is null)
            {
                return 2;
            }

            using FileStream stream = new(
                entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            AnimationBody body = AnimationDecoder.ReadBody(
                stream, entry.BodyArchivePath, entry.Row);
            AnimationClip clip = AnimationClipReader.Read(body.Data, body.Body);
            int at = Math.Clamp(frame, 0, clip.FrameCount - 1);
            context.Output.WriteLine(
                $"animclip: 0x{nameHash:X16} {clip.Duration:0.###}s, keys {CliFormat.N(clip.KeyCount)}, groups {clip.GroupCount}, frames {CliFormat.N(clip.FrameCount)}, bones {CliFormat.N(clip.Bones.Count)}, unreadable {CliFormat.N(clip.UnreadableBones)}");
            int shown = 0;
            foreach (AnimationClipBone bone in clip.Bones)
            {
                IReadOnlyList<Quaternion> rotations = bone.Rotations;
                Quaternion q = rotations[Math.Min(at, rotations.Count - 1)];
                if (q == Quaternion.Identity)
                {
                    continue;
                }

                context.Output.WriteLine(
                    $"  bone 0x{bone.NameHash:X16} B {bone.ValueBits} keys {CliFormat.N(rotations.Count)} frame {at}: ({q.X:F4},{q.Y:F4},{q.Z:F4},{q.W:F4})");
                if (++shown == 8)
                {
                    break;
                }
            }

            if (shown == 0)
            {
                context.Output.WriteLine("  all sampled rotations are identity.");
            }

            return unavailable == 0 ? 0 : 2;
        });
    }

    internal static int Skeletons(CliContext context, string gameRoot, bool rebuild)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.ExpectedIo(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            SkeletonCatalog skeletons = SkeletonCatalog.Load(profile, rebuild);
            int bones = 0;
            int maxBones = 0;
            long tails = 0;
            int failed = 0;
            List<string> failures = new();
            foreach (SkeletonEntry entry in skeletons.Entries)
            {
                try
                {
                    using FileStream stream = new(
                        entry.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    SkeletonData data = SkeletonDecoder.Read(
                        stream, entry.ArchivePath, entry.Hit);
                    bones += data.Bones.Count;
                    maxBones = Math.Max(maxBones, data.Bones.Count);
                    tails += data.TailLength;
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
                $"skeletons: {CliFormat.N(skeletons.Entries.Count)} objects, {CliFormat.N(skeletons.UniqueNameCount)} names, archives: {CliFormat.N(skeletons.Archives.Count)}, bones: {CliFormat.N(bones)}, max: {CliFormat.N(maxBones)}, tail: {CliFormat.N(tails)} bytes, failed: {CliFormat.N(failed)}, scanned: {CliFormat.N(skeletons.Scanned)}, cached: {CliFormat.N(skeletons.Cached)}, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
            foreach (string failure in failures)
            {
                context.Error.WriteLine(failure);
            }

            return failed == 0 ? 0 : 2;
        });
    }

    internal static int Skeleton(CliContext context, string gameRoot, string hashText)
    {
        ulong nameHash = CliHash.Require(hashText);
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            SkeletonCatalog skeletons = SkeletonCatalog.Load(profile);
            List<SkeletonEntry> matches = skeletons.Entries
                .Where(entry => entry.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(
                    1, $"no Skel_Z object named 0x{nameHash:X16}.");
            }

            foreach (SkeletonEntry entry in matches)
            {
                context.Output.WriteLine(
                    $"{Path.GetFileName(entry.ArchivePath)} 0x{entry.NameHash:X16} offset {entry.Offset} body {CliFormat.N(entry.Hit.BodySize)} stored {CliFormat.N(entry.Hit.StoredSize)}");
            }

            SkeletonEntry first = matches[0];
            using FileStream stream = new(
                first.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            SkeletonData data = SkeletonDecoder.Read(stream, first.ArchivePath, first.Hit);
            context.Output.WriteLine(
                $"  version {data.Head.Version}, bones {CliFormat.N(data.Bones.Count)}, tail {CliFormat.N(data.TailLength)}");
            int shown = Math.Min(12, data.Bones.Count);
            for (int index = 0; index < shown; index++)
            {
                SkeletonBone bone = data.Bones[index];
                var position = bone.Position;
                context.Output.WriteLine(
                    $"  bone {index,3}: 0x{bone.NameHash:X16} parent {bone.ParentIndex,4} first child {bone.FirstChildIndex,4} at ({position.X:F3}, {position.Y:F3}, {position.Z:F3})");
            }

            return 0;
        });
    }
}
