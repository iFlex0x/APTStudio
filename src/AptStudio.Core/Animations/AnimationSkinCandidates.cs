// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Links;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Animations;

// Matched counts distinct names the binding can map. Invariant: DuplicateTracks =
// TotalTracks - UniqueTrackNames and Matched <= UniqueTrackNames <= TotalTracks.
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
    // Discovery keeps same-hash skeleton occurrences separate.
    public AnimationSkeletonOccurrence? SkeletonOccurrence { get; init; }
}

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

public sealed record AnimationCandidateDiagnostic(
    AnimationCandidateDiagnosticKind Kind,
    string? ArchivePath,
    long? Offset,
    string Message);

// IsComplete false means a partial search; complete with no candidates is a real no-match.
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
        // Keep unavailable rows in the input so they still produce a diagnostic.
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
                // A dangling root reference is not an exhaustive no-match.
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
                // The other occurrences did not decode; this is a fallback, not a proven choice.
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
