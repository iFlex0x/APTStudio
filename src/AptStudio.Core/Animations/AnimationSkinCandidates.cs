// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Links;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Animations;

/// <summary>
/// One skin that can preview an animation because the clip and skeleton share
/// bone names. <see cref="Matched"/> counts distinct animation track names found
/// in the skeleton, which is the number <see cref="AnimationClipBinding"/> can
/// map; it is not a count of track records or skeleton slots. The clip counts
/// describe the whole clip: <see cref="DuplicateTracks"/> is exactly
/// <see cref="TotalTracks"/> - <see cref="UniqueTrackNames"/>, and the invariant
/// Matched &lt;= UniqueTrackNames &lt;= TotalTracks holds for every candidate
/// produced by <see cref="AnimationSkinCandidates.Load"/>.
/// </summary>
public sealed record AnimationSkinCandidate(
    ulong SkinHash,
    string SkinArchive,
    AssetEntry Skin,
    ulong SkeletonRoot,
    int Matched,
    int UniqueTrackNames,
    int TotalTracks,
    int DuplicateTracks,
    int SkeletonBones)
{
    /// <summary>
    /// Skeleton occurrence this candidate was measured against. Discovery keeps
    /// distinct same-hash occurrences separate; a null value only exists for
    /// callers that construct candidates directly.
    /// </summary>
    public AnimationSkeletonOccurrence? SkeletonOccurrence { get; init; }
}

/// <summary>
/// One physical skeleton occurrence. <see cref="ArchivePath"/> and
/// <see cref="Offset"/> are the catalog coordinates, not a preference rule.
/// </summary>
public sealed record AnimationSkeletonOccurrence(string ArchivePath, long Offset);

public enum AnimationCandidateDiagnosticKind
{
    SkinIndexFailure,
    SkinIndexUnavailable,
    SkeletonCatalogFailure,
    SkeletonReadFailure,
    SkeletonAmbiguous,
    SkeletonMissing,
    AnimationTableUnavailable,
}

/// <summary>
/// A source-bound discovery diagnostic. Expected decode/scan failures are data,
/// not programming errors; callers must not treat a partial search as a
/// successful no-match.
/// </summary>
public sealed record AnimationCandidateDiagnostic(
    AnimationCandidateDiagnosticKind Kind,
    string? ArchivePath,
    long? Offset,
    string Message);

/// <summary>
/// Candidate rows plus the completeness of the search that produced them.
/// <see cref="IsComplete"/> is false when a scan or expected decode failed, or
/// when ambiguity prevented resolving a skeleton occurrence. A complete result
/// with no candidates is a real no-match.
/// </summary>
public sealed record AnimationSkinCandidateResult(
    IReadOnlyList<AnimationSkinCandidate> Candidates,
    IReadOnlyList<AnimationCandidateDiagnostic> Diagnostics,
    bool IsComplete)
{
    public bool IsAmbiguous =>
        Diagnostics.Any(diagnostic =>
            diagnostic.Kind == AnimationCandidateDiagnosticKind.SkeletonAmbiguous);
}

public static class AnimationSkinCandidates
{
    /// <summary>
    /// Compatibility overload returning only candidate rows. Callers that must
    /// distinguish a complete no-match from a partial or ambiguous search use
    /// <see cref="LoadWithDiagnostics"/>.
    /// </summary>
    public static IReadOnlyList<AnimationSkinCandidate> Load(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry animation,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        LoadWithDiagnostics(profile, assets, animation, progress, cancellationToken).Candidates;

    /// <inheritdoc cref="Load(GameProfile, IReadOnlyList{AssetEntry}, AssetEntry, IProgress{CatalogProgress}?, CancellationToken)"/>
    public static IReadOnlyList<AnimationSkinCandidate> Load(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AnimationData data,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        LoadWithDiagnostics(profile, assets, data, progress, cancellationToken).Candidates;

    public static AnimationSkinCandidateResult LoadWithDiagnostics(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry animation,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(animation);

        if (!animation.BodyAvailable)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(animation.BodyArchivePath)} 0x{animation.NameHash:X16}: " +
                $"{animation.BodyError}");
        }

        cancellationToken.ThrowIfCancellationRequested();
        AnimationBody body;
        using (FileStream stream = new(
            animation.BodyArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            body = AnimationDecoder.ReadBody(stream, animation.BodyArchivePath, animation.Row);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return LoadWithDiagnostics(profile, assets, body.Data, progress, cancellationToken);
    }

    public static AnimationSkinCandidateResult LoadWithDiagnostics(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AnimationData data,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(data);

        if (data.Encoding != AnimationEncoding.Packed)
        {
            return new AnimationSkinCandidateResult(
                Array.Empty<AnimationSkinCandidate>(),
                Array.Empty<AnimationCandidateDiagnostic>(),
                IsComplete: true);
        }

        if (data.Bones.Count == 0)
        {
            bool exhausted = data.BoneTable.ScanExhausted;
            AnimationCandidateDiagnostic[] tableDiagnostics = exhausted
                ?
                [
                    new AnimationCandidateDiagnostic(
                        AnimationCandidateDiagnosticKind.AnimationTableUnavailable,
                        null,
                        null,
                        "packed bone-table discovery exhausted before a table was accepted."),
                ]
                : [];
            return new AnimationSkinCandidateResult(
                Array.Empty<AnimationSkinCandidate>(),
                tableDiagnostics,
                IsComplete: !exhausted);
        }

        ulong[] animationBones = data.Bones.Select(bone => bone.NameHash).ToArray();
        // Keep unavailable rows in the input: the index classifies them as
        // Unavailable without opening a body, and losing that diagnostic would
        // turn a partial skin search into an apparent exhaustive no-match.
        SkinSkeletonIndex skins = SkinSkeletonIndex.Load(assets, progress, cancellationToken);
        SkeletonCatalog catalog = SkeletonCatalog.Load(
            profile, false, progress, cancellationToken);

        List<AnimationCandidateDiagnostic> diagnostics = new();
        bool complete = true;
        foreach (CatalogFailure failure in skins.Failures)
        {
            complete = false;
            diagnostics.Add(new AnimationCandidateDiagnostic(
                failure.Kind == CatalogFailureKind.Unavailable
                    ? AnimationCandidateDiagnosticKind.SkinIndexUnavailable
                    : AnimationCandidateDiagnosticKind.SkinIndexFailure,
                failure.Path,
                null,
                failure.Message));
        }

        foreach (CatalogFailure failure in catalog.Failures)
        {
            complete = false;
            diagnostics.Add(new AnimationCandidateDiagnostic(
                AnimationCandidateDiagnosticKind.SkeletonCatalogFailure,
                failure.Path,
                null,
                failure.Message));
        }

        SkeletonBodyResolver skeletons = new(catalog.Entries);
        List<AnimationSkinCandidate> rows = new();
        foreach ((ulong skeletonRoot, IReadOnlyList<SkinSkeletonUse> uses) in skins.BySkeleton)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SkeletonBodyResolution resolution = skeletons.Resolve(skeletonRoot, cancellationToken);
            if (resolution.Kind == BodyOccurrenceKind.Missing)
            {
                // A skin that names a root the completed catalog does not contain is
                // a dangling reference, not an exhaustive no-match.
                complete = false;
                diagnostics.Add(new AnimationCandidateDiagnostic(
                    AnimationCandidateDiagnosticKind.SkeletonMissing,
                    null,
                    null,
                    $"skin skeleton root 0x{skeletonRoot:X16} has no catalog occurrence."));
                continue;
            }

            foreach (SkeletonOccurrenceFailure failure in
                resolution.Failures ?? Array.Empty<SkeletonOccurrenceFailure>())
            {
                complete = false;
                diagnostics.Add(new AnimationCandidateDiagnostic(
                    AnimationCandidateDiagnosticKind.SkeletonReadFailure,
                    failure.ArchivePath,
                    failure.Offset,
                    failure.Message));
            }

            if (!resolution.IsResolved || resolution.Skeleton is null)
            {
                complete = false;
                if (resolution.Kind == BodyOccurrenceKind.Ambiguous)
                {
                    diagnostics.Add(new AnimationCandidateDiagnostic(
                        AnimationCandidateDiagnosticKind.SkeletonAmbiguous,
                        null,
                        null,
                        string.Join(" ", resolution.Diagnostics)));
                }
                else if (resolution.Failures is null or { Count: 0 })
                {
                    diagnostics.Add(new AnimationCandidateDiagnostic(
                        AnimationCandidateDiagnosticKind.SkeletonReadFailure,
                        null,
                        null,
                        string.Join(" ", resolution.Diagnostics)));
                }

                continue;
            }

            if (resolution.Kind == BodyOccurrenceKind.Single
                && resolution.OccurrenceCount > 1)
            {
                // The other occurrences did not decode. Keeping the only available
                // body is a fallback, not proof that this occurrence is the intended one.
                complete = false;
                diagnostics.Add(new AnimationCandidateDiagnostic(
                    AnimationCandidateDiagnosticKind.SkeletonAmbiguous,
                    resolution.Entry?.ArchivePath,
                    resolution.Entry?.Offset,
                    string.Join(" ", resolution.Diagnostics)));
            }

            SkeletonEntry selectedEntry = resolution.Entry!;
            SkeletonData selectedSkeleton = resolution.Skeleton;
            HashSet<ulong> skeletonBones =
                selectedSkeleton.Bones.Select(bone => bone.NameHash).ToHashSet();
            AnimationSkeletonMatchCounts counts =
                AnimationSkeletonMatch.Analyze(animationBones, skeletonBones);
            if (counts.MatchedTrackNames == 0)
            {
                continue;
            }

            AnimationSkeletonOccurrence occurrence =
                new(selectedEntry.ArchivePath, selectedEntry.Offset);
            foreach (SkinSkeletonUse use in uses)
            {
                rows.Add(new AnimationSkinCandidate(
                    use.NameHash,
                    use.ArchiveName,
                    use.Row,
                    skeletonRoot,
                    counts.MatchedTrackNames,
                    counts.UniqueTrackNames,
                    counts.TotalTracks,
                    counts.DuplicateTracks,
                    selectedSkeleton.Bones.Count)
                {
                    SkeletonOccurrence = occurrence,
                });
            }
        }

        return new AnimationSkinCandidateResult(
            Sort(rows),
            SortDiagnostics(diagnostics),
            complete);
    }

    private static IReadOnlyList<AnimationCandidateDiagnostic> SortDiagnostics(
        List<AnimationCandidateDiagnostic> diagnostics)
    {
        diagnostics.Sort((left, right) =>
        {
            int order = left.Kind.CompareTo(right.Kind);
            if (order != 0)
            {
                return order;
            }

            order = string.Compare(
                left.ArchivePath ?? "",
                right.ArchivePath ?? "",
                StringComparison.OrdinalIgnoreCase);
            if (order != 0)
            {
                return order;
            }

            order = (left.Offset ?? -1).CompareTo(right.Offset ?? -1);
            return order != 0
                ? order
                : string.Compare(left.Message, right.Message, StringComparison.Ordinal);
        });
        return diagnostics.ToArray();
    }

    /// <summary>
    /// Ranks by distinct matched names, then by fewer distinct unmatched names
    /// (equal matched names with fewer unique track names), then smaller skeleton,
    /// skin hash and exact archive identity. Unmatched is UniqueTrackNames minus
    /// Matched, so ascending unique names is the same as ascending unmatched names
    /// at equal matched names. Ordinal archive comparison keeps case-variant
    /// archive names distinct.
    /// </summary>
    public static IReadOnlyList<AnimationSkinCandidate> Sort(
        IEnumerable<AnimationSkinCandidate> rows)
    {
        List<AnimationSkinCandidate> sorted = rows.ToList();
        sorted.Sort((left, right) =>
        {
            int order = right.Matched.CompareTo(left.Matched);
            if (order != 0)
            {
                return order;
            }

            order = left.UniqueTrackNames.CompareTo(right.UniqueTrackNames);
            if (order != 0)
            {
                return order;
            }

            order = left.SkeletonBones.CompareTo(right.SkeletonBones);
            if (order != 0)
            {
                return order;
            }

            order = left.SkinHash.CompareTo(right.SkinHash);
            if (order != 0)
            {
                return order;
            }

            order = string.Compare(left.SkinArchive, right.SkinArchive, StringComparison.Ordinal);
            if (order != 0)
            {
                return order;
            }

            order = string.Compare(
                left.SkeletonOccurrence?.ArchivePath ?? "",
                right.SkeletonOccurrence?.ArchivePath ?? "",
                StringComparison.OrdinalIgnoreCase);
            if (order != 0)
            {
                return order;
            }

            order = (left.SkeletonOccurrence?.Offset ?? -1)
                .CompareTo(right.SkeletonOccurrence?.Offset ?? -1);
            return order != 0
                ? order
                : string.Compare(
                    left.SkeletonOccurrence?.ArchivePath ?? "",
                    right.SkeletonOccurrence?.ArchivePath ?? "",
                    StringComparison.Ordinal);
        });
        return sorted.AsReadOnly();
    }
}
