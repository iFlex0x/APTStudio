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
            int catalogFailed = CliCatalogFailures.Report(context, assets.Failures);
            List<AssetEntry> matches = assets.Entries
                .Where(entry => entry.ClassHash == AssetClass.Animation && entry.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(
                    catalogFailed == 0 ? 1 : 2,
                    CliCatalogFailures.Missing("Animation_Z row", nameHash, catalogFailed));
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
                        $"  frame entries {CliFormat.N(animation.FrameEntries)}, entries at max frame {CliFormat.N(animation.FrameTerminators)}, extra {animation.Head.ExtraSize}");
                }

                foreach (AnimationBone bone in animation.Bones.Take(32))
                {
                    context.Output.WriteLine(
                        $"  bone 0x{bone.NameHash:X16} bits {bone.BitOffset} +{bone.BitLength}");
                }
            }

            return catalogFailed == 0 && unavailable == 0 ? 0 : 2;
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
            int catalogFailed = CliCatalogFailures.Report(context, assets.Failures);
            List<AssetEntry> matches = assets.Entries
                .Where(row => row.ClassHash == AssetClass.Animation && row.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(
                    catalogFailed == 0 ? 1 : 2,
                    CliCatalogFailures.Missing("Animation_Z row", nameHash, catalogFailed));
            }

            int unavailable = CliBodies.ReportUnavailableBodies(context, matches);
            BodyOccurrenceIndex bodies = BodyOccurrenceIndex.Create(matches);
            BodyOccurrenceResolution resolution = BodyOccurrenceResolver.Resolve(
                AssetClass.Animation,
                nameHash,
                bodies.Find(AssetClass.Animation, nameHash),
                ProbeAnimation);
            if (resolution.Kind == BodyOccurrenceKind.Ambiguous)
            {
                context.Error.WriteLine(
                    $"animation 0x{nameHash:X16} is ambiguous. "
                    + string.Join(" ", resolution.Diagnostics));
                return 2;
            }

            if (!resolution.IsResolved
                || resolution.RepresentativeRow is not { } entry)
            {
                foreach (string diagnostic in resolution.Diagnostics)
                {
                    context.Error.WriteLine(diagnostic);
                }

                return 2;
            }

            using FileStream stream = new(
                entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            AnimationBody body = AnimationDecoder.ReadBody(
                stream, entry.BodyArchivePath, entry.Row);
            AnimationClip clip = AnimationClipReader.Read(body.Data, body.Body);
            int at = Math.Clamp(frame, 0, clip.FrameCount - 1);
            context.Output.WriteLine(
                $"animclip: 0x{nameHash:X16} {clip.Duration:0.###}s, keys {CliFormat.N(clip.KeyCount)}, groups {clip.GroupCount}, frames {CliFormat.N(clip.FrameCount)}, tail {CliFormat.N(clip.MissingTailFrames)}, bones {CliFormat.N(clip.Bones.Count)}, unreadable {CliFormat.N(clip.UnreadableBones)}");
            if (clip.IsVerified)
            {
                context.Output.WriteLine(
                    "  packed rotation decoded with the counted layout validated in six native 30 Hz controls; this clip was not individually compared. Skeleton rest/application and skinned playback are unverified.");
            }
            else if (clip.IsPartial)
            {
                context.Output.WriteLine(
                    "  counted-layout decode applied to present nodes; this clip was not individually compared and one or more nodes were unreadable. Skinned playback is unverified.");
            }
            else if (clip.IsExperimental)
            {
                context.Output.WriteLine(
                    "  experimental packed rotation: unverified diagnostic output, not supported playback.");
            }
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

            return catalogFailed == 0 && unavailable == 0 ? 0 : 2;
        });
    }

    internal static int Skeletons(CliContext context, string gameRoot, bool rebuild)
    {
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.ExpectedIo(1, () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            SkeletonCatalog skeletons = SkeletonCatalog.Load(profile, rebuild);
            int catalogFailed = CliCatalogFailures.Report(context, skeletons.Failures);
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
                catch (Exception ex) when (ex is InvalidDataException or IOException
                    or UnauthorizedAccessException)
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
                $"skeletons: {CliFormat.N(skeletons.Entries.Count)} objects, {CliFormat.N(skeletons.UniqueNameCount)} names, archives: {CliFormat.N(skeletons.Archives.Count)}, bones: {CliFormat.N(bones)}, max: {CliFormat.N(maxBones)}, tail: {CliFormat.N(tails)} bytes, failed: {CliFormat.N(failed + catalogFailed)}, scanned: {CliFormat.N(skeletons.Scanned)}, cached: {CliFormat.N(skeletons.Cached)}, {CliFormat.N(watch.ElapsedMilliseconds)} ms");
            foreach (string failure in failures)
            {
                context.Error.WriteLine(failure);
            }

            return failed == 0 && catalogFailed == 0 ? 0 : 2;
        });
    }

    internal static int Skeleton(CliContext context, string gameRoot, string hashText)
    {
        ulong nameHash = CliHash.Require(hashText);
        GameProfile profile = context.RequireGame(gameRoot);
        return CliErrors.Expected(1, () =>
        {
            SkeletonCatalog skeletons = SkeletonCatalog.Load(profile);
            int catalogFailed = CliCatalogFailures.Report(context, skeletons.Failures);
            List<SkeletonEntry> matches = skeletons.Entries
                .Where(entry => entry.NameHash == nameHash)
                .ToList();
            if (matches.Count == 0)
            {
                throw new CliCommandException(
                    catalogFailed == 0 ? 1 : 2,
                    CliCatalogFailures.Missing("Skel_Z object", nameHash, catalogFailed));
            }

            foreach (SkeletonEntry entry in matches)
            {
                context.Output.WriteLine(
                    $"{Path.GetFileName(entry.ArchivePath)} 0x{entry.NameHash:X16} offset {entry.Offset} body {CliFormat.N(entry.Hit.BodySize)} stored {CliFormat.N(entry.Hit.StoredSize)}");
            }

            SkeletonBodyResolver resolver = new(skeletons.Entries);
            SkeletonBodyResolution resolution = resolver.Resolve(nameHash);
            if (resolution.Kind == BodyOccurrenceKind.Ambiguous)
            {
                context.Error.WriteLine(
                    $"skeleton 0x{nameHash:X16} is ambiguous. "
                    + string.Join(" ", resolution.Diagnostics));
                ReportSkeletonOccurrenceFailures(context, resolution);
                return 2;
            }

            if (!resolution.IsResolved
                || resolution.Skeleton is not { } data)
            {
                foreach (string diagnostic in resolution.Diagnostics)
                {
                    context.Error.WriteLine(diagnostic);
                }

                ReportSkeletonOccurrenceFailures(context, resolution);
                return 2;
            }

            foreach (string diagnostic in resolution.Diagnostics)
            {
                context.Error.WriteLine(diagnostic);
            }

            ReportSkeletonOccurrenceFailures(context, resolution);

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

            return catalogFailed == 0
                && resolution.Diagnostics.Count == 0
                && (resolution.Failures?.Count ?? 0) == 0 ? 0 : 2;
        });
    }

    private static void ReportSkeletonOccurrenceFailures(
        CliContext context,
        SkeletonBodyResolution resolution)
    {
        if (resolution.Failures is not { Count: > 0 } failures)
        {
            return;
        }

        foreach (SkeletonOccurrenceFailure failure in failures)
        {
            // Some branches already include the failure text in their summary
            // diagnostic. Do not print the same rejected occurrence twice.
            if (resolution.Diagnostics.Any(
                diagnostic => diagnostic.Contains(failure.Message, StringComparison.Ordinal)))
            {
                continue;
            }

            context.Error.WriteLine(
                $"{failure.ArchivePath}@{failure.Offset:X}: {failure.Message}");
        }
    }

    private static string? ProbeAnimation(AssetEntry entry)
    {
        try
        {
            using FileStream stream = new(
                entry.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            _ = AnimationDecoder.ReadBody(stream, entry.BodyArchivePath, entry.Row);
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }
}
