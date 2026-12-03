// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Animations;

namespace AptStudio.Core.Tests.Animations;

public sealed class AnimationSkeletonMatchTests
{
    [Fact]
    public void CountsSharedBones()
    {
        ulong[] animation = [1, 2, 3, 4];
        HashSet<ulong> skeleton = [2, 4, 9];

        Assert.Equal(2, AnimationSkeletonMatch.Count(animation, skeleton));
    }

    [Fact]
    public void CountsDistinctMatchedNamesRatherThanDuplicateTracks()
    {
        // The binding keeps the first track for each name, so the second 1
        // cannot be sampled even though two track records exist.
        ulong[] animation = [1, 1, 2];
        HashSet<ulong> skeleton = [1, 2];

        Assert.Equal(2, AnimationSkeletonMatch.Count(animation, skeleton));
    }

    [Fact]
    public void AnalyzeSeparatesTotalUniqueMatchedAndDuplicateTracks()
    {
        AnimationSkeletonMatchCounts counts =
            AnimationSkeletonMatch.Analyze([1, 1, 2, 3], new HashSet<ulong> { 1, 3 });

        Assert.Equal(4, counts.TotalTracks);
        Assert.Equal(3, counts.UniqueTrackNames);
        Assert.Equal(2, counts.MatchedTrackNames);
        Assert.Equal(1, counts.UnmatchedTrackNames);
        Assert.Equal(1, counts.DuplicateTracks);
    }

    [Fact]
    public void AnalyzeCountsDuplicatesOfUnmatchedNames()
    {
        AnimationSkeletonMatchCounts counts =
            AnimationSkeletonMatch.Analyze([9, 9, 9], new HashSet<ulong> { 1 });

        Assert.Equal(3, counts.TotalTracks);
        Assert.Equal(1, counts.UniqueTrackNames);
        Assert.Equal(0, counts.MatchedTrackNames);
        Assert.Equal(1, counts.UnmatchedTrackNames);
        Assert.Equal(2, counts.DuplicateTracks);
    }

    [Fact]
    public void AnalyzeAcceptsAnEmptyAnimation()
    {
        AnimationSkeletonMatchCounts counts =
            AnimationSkeletonMatch.Analyze([], new HashSet<ulong> { 1, 2 });

        Assert.Equal(default(AnimationSkeletonMatchCounts), counts);
    }

    [Fact]
    public void EmptyAnimationCountsZero()
    {
        Assert.Equal(0, AnimationSkeletonMatch.Count([], new HashSet<ulong> { 1, 2 }));
    }

    [Fact]
    public void DisjointBonesCountZero()
    {
        Assert.Equal(
            0,
            AnimationSkeletonMatch.Count([1, 2], new HashSet<ulong> { 3, 4 }));
    }

    [Fact]
    public void NullArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(
            () => AnimationSkeletonMatch.Count(null!, new HashSet<ulong>()));
        Assert.Throws<ArgumentNullException>(
            () => AnimationSkeletonMatch.Count([], null!));
        Assert.Throws<ArgumentNullException>(
            () => AnimationSkeletonMatch.Analyze(null!, new HashSet<ulong>()));
        Assert.Throws<ArgumentNullException>(
            () => AnimationSkeletonMatch.Analyze([], null!));
    }
}
