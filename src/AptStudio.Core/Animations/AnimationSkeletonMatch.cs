// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Animations;

// MatchedTrackNames counts distinct names because the binding maps only the first track per name.
public readonly record struct AnimationSkeletonMatchCounts(
    int TotalTracks,
    int UniqueTrackNames,
    int MatchedTrackNames,
    int UnmatchedTrackNames,
    int DuplicateTracks);

public static class AnimationSkeletonMatch
{
    public static int Count(IReadOnlyList<ulong> animationBones, IReadOnlySet<ulong> skeletonBones) =>
        Analyze(animationBones, skeletonBones).MatchedTrackNames;

    public static AnimationSkeletonMatchCounts Analyze(
        IReadOnlyList<ulong> animationBones,
        IReadOnlySet<ulong> skeletonBones)
    {
        ArgumentNullException.ThrowIfNull(animationBones);
        ArgumentNullException.ThrowIfNull(skeletonBones);
        HashSet<ulong> seen = new();
        int matched = 0;
        foreach (ulong hash in animationBones)
        {
            if (!seen.Add(hash))
            {
                continue;
            }

            if (skeletonBones.Contains(hash))
            {
                matched++;
            }
        }

        int unique = seen.Count;
        return new AnimationSkeletonMatchCounts(
            animationBones.Count,
            unique,
            matched,
            unique - matched,
            animationBones.Count - unique);
    }
}
