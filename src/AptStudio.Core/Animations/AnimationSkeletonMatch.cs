// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Animations;

/// <summary>
/// Name-matching breakdown for one animation against one skeleton. A track can be
/// sampled by <see cref="AnimationClipBinding"/> only once per distinct animation
/// bone name because the binding keeps the first track for each name, so
/// <see cref="MatchedTrackNames"/> counts distinct names rather than occurrences.
/// </summary>
public readonly record struct AnimationSkeletonMatchCounts(
    int TotalTracks,
    int UniqueTrackNames,
    int MatchedTrackNames,
    int UnmatchedTrackNames,
    int DuplicateTracks);

public static class AnimationSkeletonMatch
{
    /// <summary>
    /// Counts distinct animation track names that occur in the skeleton. This is
    /// the number of names the binding can map, not the number of track records:
    /// duplicate tracks collapse onto the first track for their name, so counting
    /// occurrences would rank and display a compatibility that cannot be played.
    /// A skeleton that repeats a name maps every matching slot, so
    /// <see cref="AnimationClipBinding.MappedBones"/> can exceed this count.
    /// </summary>
    public static int Count(IReadOnlyList<ulong> animationBones, IReadOnlySet<ulong> skeletonBones) =>
        Analyze(animationBones, skeletonBones).MatchedTrackNames;

    /// <summary>
    /// Returns the total, distinct, matched, unmatched and duplicate track counts
    /// in one pass. Duplicate detection is by name hash; whether duplicate tracks
    /// carry identical or conflicting rotations is a clip-level property.
    /// </summary>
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
