// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;

namespace AptStudio.Core.Tests.Animations;

public sealed class AnimationSkinCandidatesTests
{
    [Fact]
    public void SortRanksMatchedTrackNamesThenUniqueTrackNames()
    {
        // Fewer unique names means fewer unmatched names, so it outranks a
        // smaller skeleton at the same matched count.
        AnimationSkinCandidate first = Candidate(0x3000, 258, 258, 300, 300);
        AnimationSkinCandidate second = Candidate(0x2000, 258, 260, 300, 200);
        AnimationSkinCandidate third = Candidate(0x1000, 254, 254, 275, 100);

        IReadOnlyList<AnimationSkinCandidate> sorted =
            AnimationSkinCandidates.Sort([second, third, first]);

        Assert.Equal([first, second, third], sorted);
    }

    [Fact]
    public void SortUsesSkeletonBonesThenSkinHash()
    {
        AnimationSkinCandidate largerSkeleton = Candidate(0x0001, 258, 258, 275, 12);
        AnimationSkinCandidate higherHash = Candidate(0x2000, 258, 258, 275, 10);
        AnimationSkinCandidate lowerHash = Candidate(0x1000, 258, 258, 275, 10);

        IReadOnlyList<AnimationSkinCandidate> sorted =
            AnimationSkinCandidates.Sort([largerSkeleton, higherHash, lowerHash]);

        Assert.Equal([lowerHash, higherHash, largerSkeleton], sorted);
    }

    [Fact]
    public void SortKeepsArchiveAsFinalTieBreak()
    {
        AnimationSkinCandidate second = Candidate(0x1000, 258, 258, 275, 10, "B.DPC");
        AnimationSkinCandidate first = Candidate(0x1000, 258, 258, 275, 10, "A.DPC");

        IReadOnlyList<AnimationSkinCandidate> sorted =
            AnimationSkinCandidates.Sort([second, first]);

        Assert.Equal(["A.DPC", "B.DPC"], sorted.Select(row => row.SkinArchive));
    }

    [Fact]
    public void SortComparesArchiveOrdinallyForCaseVariants()
    {
        AnimationSkinCandidate lowercase = Candidate(0x1000, 258, 258, 275, 10, "a.DPC");
        AnimationSkinCandidate uppercase = Candidate(0x1000, 258, 258, 275, 10, "A.DPC");

        IReadOnlyList<AnimationSkinCandidate> sorted =
            AnimationSkinCandidates.Sort([lowercase, uppercase]);

        Assert.Equal(["A.DPC", "a.DPC"], sorted.Select(row => row.SkinArchive));
    }

    [Fact]
    public void AnalyzeSeparatesDuplicateRecordsFromDistinctNames()
    {
        AnimationSkeletonMatchCounts counts =
            AnimationSkeletonMatch.Analyze([1, 1, 2], new HashSet<ulong> { 1, 2 });

        Assert.Equal(new AnimationSkeletonMatchCounts(3, 2, 2, 0, 1), counts);
    }

    private static AnimationSkinCandidate Candidate(
        ulong skin,
        int matched,
        int unique,
        int total,
        int bones,
        string archive = "COMMON.DPC")
    {
        AssetEntry entry = new(
            archive,
            archive,
            false,
            new DpcEntry(skin, 0, 0, 0, 0, 0, 0, 0, 0),
            null,
            null);
        return new AnimationSkinCandidate(
            skin,
            archive,
            entry,
            0x9D330C091490A041,
            matched,
            unique,
            total,
            total - unique,
            bones);
    }
}
