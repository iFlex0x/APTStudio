// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal sealed record TextureOccurrence(
    ulong Hash,
    string ArchivePath,
    string BodyArchivePath,
    long BodyOffset,
    BitmapHead Head,
    SourceRevision? Revision = null)
{
    public string ArchiveName => Path.GetFileName(ArchivePath);

    public string BodyArchiveName => Path.GetFileName(BodyArchivePath);

    /// <summary>Stored catalog row extent; zero when the caller has no row.</summary>
    public long Extent { get; init; }

    public bool IsExternal => BodyPaths.IsExternalBody(ArchivePath, BodyArchivePath);
}

internal sealed record SkinOccurrence(
    ulong Hash,
    string ArchivePath,
    string BodyArchivePath,
    long BodyOffset)
{
    public string ArchiveName => Path.GetFileName(ArchivePath);

    public string BodyArchiveName => Path.GetFileName(BodyArchivePath);

    public bool IsExternal => BodyPaths.IsExternalBody(ArchivePath, BodyArchivePath);
}

// A mesh opened from a skin part keeps the skin occurrence and that part's
// packets; hash or archive alone cannot identify the binding.
internal sealed record SkinMeshSource(
    SkinOccurrence Skin,
    int PartIndex,
    IReadOnlyList<ulong> Packets);

// UniqueTrackNames and DuplicateTracks are the Analyze counts for the selected
// candidate. When present they satisfy Matched <= UniqueTrackNames <= TotalTracks
// and DuplicateTracks == TotalTracks - UniqueTrackNames. They default to -1 for
// navigation snapshots created before the distinct-name counts were carried; the
// large view reports that state as unavailable instead of presenting
// Matched/TotalTracks as a ratio. The inspector always supplies both values.
internal sealed record AnimationLargeState(
    ulong SkinHash,
    string SkinArchivePath,
    long SkinBodyOffset,
    ulong SkeletonRoot,
    int Frame,
    bool Applied,
    int Matched,
    int TotalTracks,
    int SkeletonBones,
    float Duration,
    int BoneCount,
    int UniqueTrackNames = -1,
    int DuplicateTracks = -1,
    bool IsExperimental = false,
    bool IsVerified = false,
    bool IsPartial = false,
    string? SkinBodyArchivePath = null,
    AnimationSkeletonOccurrence? SkeletonOccurrence = null);

internal static class AnimationCandidateText
{
    public static string Label(
        int matched,
        int unique,
        int total,
        int duplicates,
        string skinText) =>
        $"Bone names: {matched}/{unique} · {Tracks(total)} ({Duplicates(duplicates)}) · " +
        skinText;

    public static string ComboItem(
        ulong skinHash,
        int matched,
        int unique,
        int total,
        int duplicates) =>
        $"0x{skinHash:X16} · {matched}/{unique} names · {Tracks(total)} " +
        $"({Duplicates(duplicates)})";

    private static string Tracks(int total) => total == 1 ? "1 track" : $"{total} tracks";

    private static string Duplicates(int duplicates) =>
        duplicates == 1 ? "1 duplicate" : $"{duplicates} duplicates";
}
