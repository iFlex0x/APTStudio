// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;

namespace AptStudio.Core.Skeletons;

public sealed record SkeletonOccurrenceFailure(
    string ArchivePath,
    long Offset,
    string Message);

public sealed record SkeletonBodyResolution(
    ulong NameHash,
    BodyOccurrenceKind Kind,
    SkeletonEntry? Entry,
    SkeletonData? Skeleton,
    IReadOnlyList<string> Diagnostics,
    int OccurrenceCount = 0,
    IReadOnlyList<SkeletonOccurrenceFailure>? Failures = null)
{
    public bool IsResolved =>
        (Kind is BodyOccurrenceKind.Single or BodyOccurrenceKind.Equivalent)
        && Entry is not null
        && Skeleton is not null;
}

/// <summary>
/// Resolves one skeleton hash to a decoded physical body. Explicit catalog
/// coordinates are honored exactly; without one, byte-identical copies are
/// equivalent, a single decodable candidate is a diagnosed fallback, and
/// multiple decodable differing bodies are ambiguous.
/// </summary>
public sealed class SkeletonBodyResolver
{
    private readonly Dictionary<ulong, IReadOnlyList<Occurrence>> _byHash;
    private readonly CurrentValueCache<ulong, CachedResolution> _resolved = new();

    public SkeletonBodyResolver(IEnumerable<SkeletonEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Dictionary<ulong, Dictionary<BodyKey, List<SkeletonEntry>>> grouped =
            BodyOccurrenceGrouping.ByHash(
                entries,
                entry => entry.NameHash,
                entry => entry.ArchivePath,
                entry => entry.Offset);

        _byHash = new Dictionary<ulong, IReadOnlyList<Occurrence>>(grouped.Count);
        foreach (KeyValuePair<ulong, Dictionary<BodyKey, List<SkeletonEntry>>> pair in grouped)
        {
            List<Occurrence> occurrences = pair.Value
                .Select(item => new Occurrence(item.Key, item.Value))
                .OrderBy(occurrence => occurrence.Key.FullPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(occurrence => occurrence.Key.FullPath, StringComparer.Ordinal)
                .ThenBy(occurrence => occurrence.Key.Offset)
                .ToList();
            _byHash.Add(pair.Key, occurrences.AsReadOnly());
        }
    }

    public IReadOnlyList<SkeletonEntry> Find(ulong nameHash) =>
        _byHash.TryGetValue(nameHash, out IReadOnlyList<Occurrence>? occurrences)
            ? occurrences.SelectMany(occurrence => occurrence.Rows).ToList().AsReadOnly()
            : Array.Empty<SkeletonEntry>();

    public SkeletonBodyResolution Resolve(
        ulong nameHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SkeletonBodyResolution resolution = _resolved.GetOrAdd(
            nameHash,
            cached => cached.RevisionsComplete && IsCurrent(cached.Revisions),
            () =>
            {
                List<SourceRevisionBinding> revisions = new();
                bool revisionsComplete = true;
                SkeletonBodyResolution read = ResolveCore(
                    nameHash,
                    cancellationToken,
                    revisions,
                    () => revisionsComplete = false);
                return new CachedResolution(
                    read, revisions, revisionsComplete);
            }).Resolution;
        cancellationToken.ThrowIfCancellationRequested();
        return resolution;
    }

    public SkeletonBodyResolution Resolve(
        ulong nameHash,
        string archivePath,
        long offset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archivePath);
        cancellationToken.ThrowIfCancellationRequested();
        if (!BodyKey.TryCreate(archivePath, offset, out BodyKey key, out string? keyError))
        {
            return new SkeletonBodyResolution(
                nameHash,
                BodyOccurrenceKind.Unavailable,
                null,
                null,
                [keyError ?? "skeleton occurrence path is invalid."],
                OccurrenceCount: 0);
        }

        IReadOnlyList<Occurrence> occurrences = _byHash.TryGetValue(nameHash, out IReadOnlyList<Occurrence>? found)
            ? found
            : Array.Empty<Occurrence>();
        Occurrence? selected = occurrences.FirstOrDefault(
            occurrence => BodyKey.PhysicalComparer.Equals(occurrence.Key, key));
        if (selected is null)
        {
            return new SkeletonBodyResolution(
                nameHash,
                BodyOccurrenceKind.Missing,
                null,
                null,
                [
                    $"skeleton 0x{nameHash:X16} selected occurrence "
                    + $"{archivePath}@{offset:X} is not in the current catalog.",
                ],
                OccurrenceCount: 0);
        }

        if (!TryDecode(
            selected,
            nameHash,
            out SkeletonEntry? entry,
            out SkeletonData? skeleton,
            out List<SkeletonOccurrenceFailure> errors,
            cancellationToken))
        {
            return new SkeletonBodyResolution(
                nameHash,
                BodyOccurrenceKind.Unavailable,
                null,
                null,
                [
                    $"skeleton 0x{nameHash:X16} has no decodable occurrence. "
                    + string.Join(" ", errors.Select(Describe)),
                ],
                OccurrenceCount: 1,
                Failures: errors);
        }

        return new SkeletonBodyResolution(
            nameHash,
            BodyOccurrenceKind.Single,
            entry,
            skeleton,
            Array.Empty<string>(),
            OccurrenceCount: 1);
    }

    private static bool IsCurrent(IReadOnlyList<SourceRevisionBinding> revisions)
    {
        foreach (SourceRevisionBinding binding in revisions)
        {
            if (!binding.Revision.Matches(binding.Path))
            {
                return false;
            }
        }

        return true;
    }

    private SkeletonBodyResolution ResolveCore(
        ulong nameHash,
        CancellationToken cancellationToken,
        List<SourceRevisionBinding> revisions,
        Action revisionMissing)
    {
        if (!_byHash.TryGetValue(nameHash, out IReadOnlyList<Occurrence>? occurrences)
            || occurrences.Count == 0)
        {
            return new SkeletonBodyResolution(
                nameHash,
                BodyOccurrenceKind.Missing,
                null,
                null,
                [$"skeleton 0x{nameHash:X16} was not found."],
                OccurrenceCount: 0);
        }

        List<(Occurrence Occurrence, SkeletonEntry Entry, SkeletonData Skeleton)> decodable = new();
        List<SkeletonOccurrenceFailure> failures = new();
        foreach (Occurrence occurrence in occurrences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryDecode(
                occurrence,
                nameHash,
                out SkeletonEntry? entry,
                out SkeletonData? skeleton,
                out List<SkeletonOccurrenceFailure> errors,
                cancellationToken,
                revisions,
                revisionMissing))
            {
                decodable.Add((occurrence, entry!, skeleton!));
                continue;
            }

            failures.AddRange(errors);
        }

        if (decodable.Count == 0)
        {
            return new SkeletonBodyResolution(
                nameHash,
                BodyOccurrenceKind.Unavailable,
                null,
                null,
                [$"skeleton 0x{nameHash:X16} has no decodable occurrence. "
                    + string.Join(" ", failures.Select(Describe))],
                OccurrenceCount: occurrences.Count,
                Failures: failures);
        }

        if (decodable.Count == 1)
        {
            List<string> diagnostics = new();
            if (occurrences.Count > 1)
            {
                diagnostics.Add(
                    $"skeleton 0x{nameHash:X16} has {occurrences.Count} distinct occurrences; "
                    + $"using the only decodable occurrence at {Describe(decodable[0].Occurrence)}. "
                    + string.Join(" ", failures.Select(Describe)));
            }

            return new SkeletonBodyResolution(
                nameHash,
                BodyOccurrenceKind.Single,
                decodable[0].Entry,
                decodable[0].Skeleton,
                diagnostics,
                OccurrenceCount: occurrences.Count,
                Failures: failures);
        }

        if (AllStoredBytesEquivalent(decodable, cancellationToken))
        {
            return new SkeletonBodyResolution(
                nameHash,
                BodyOccurrenceKind.Equivalent,
                decodable[0].Entry,
                decodable[0].Skeleton,
                Array.Empty<string>(),
                OccurrenceCount: occurrences.Count,
                Failures: failures);
        }

        return new SkeletonBodyResolution(
            nameHash,
            BodyOccurrenceKind.Ambiguous,
            null,
            null,
            [
                $"skeleton 0x{nameHash:X16} has {decodable.Count} decodable occurrences: "
                + string.Join(", ", decodable.Select(item => Describe(item.Occurrence)))
                + ". No occurrence was selected.",
            ],
            OccurrenceCount: occurrences.Count,
            Failures: failures);
    }

    private static bool TryDecode(
        Occurrence occurrence,
        ulong nameHash,
        out SkeletonEntry? entry,
        out SkeletonData? skeleton,
        out List<SkeletonOccurrenceFailure> errors,
        CancellationToken cancellationToken,
        List<SourceRevisionBinding>? revisions = null,
        Action? revisionMissing = null)
    {
        errors = new List<SkeletonOccurrenceFailure>();
        foreach (SkeletonEntry row in occurrence.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool revisionCaptured = false;
            try
            {
                using FileStream stream = new(
                    row.ArchivePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite);
                if (revisions is not null)
                {
                    if (SourceRevision.TryCapture(
                        stream, row.ArchivePath, out SourceRevision revision))
                    {
                        revisions.Add(new SourceRevisionBinding(row.ArchivePath, revision));
                        revisionCaptured = true;
                    }
                    else
                    {
                        revisionMissing?.Invoke();
                    }
                }

                skeleton = SkeletonDecoder.Read(stream, row.ArchivePath, row.Hit, cancellationToken);
                entry = row;
                return true;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException)
            {
                if (revisions is not null && !revisionCaptured)
                {
                    revisionMissing?.Invoke();
                }

                errors.Add(new SkeletonOccurrenceFailure(
                    row.ArchivePath, row.Offset, ex.Message));
            }
        }

        entry = null;
        skeleton = null;
        if (errors.Count == 0)
        {
            errors.Add(new SkeletonOccurrenceFailure(
                occurrence.Rows[0].ArchivePath,
                occurrence.Rows[0].Offset,
                $"skeleton 0x{nameHash:X16} has no readable row."));
        }

        return false;
    }

    private static bool AllStoredBytesEquivalent(
        IReadOnlyList<(Occurrence Occurrence, SkeletonEntry Entry, SkeletonData Skeleton)> decodable,
        CancellationToken cancellationToken)
    {
        SkeletonEntry first = decodable[0].Entry;
        for (int index = 1; index < decodable.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SkeletonEntry other = decodable[index].Entry;
            try
            {
                if (BodyContent.BytesEqual(
                    first.ArchivePath,
                    first.Offset,
                    first.Hit.TotalSize,
                    other.ArchivePath,
                    other.Offset,
                    other.Hit.TotalSize,
                    cancellationToken))
                {
                    continue;
                }

                using FileStream firstStream = OpenRead(first.ArchivePath);
                using FileStream otherStream = OpenRead(other.ArchivePath);
                SkeletonBodyContent firstContent = SkeletonDecoder.ReadRaw(
                    firstStream, first.ArchivePath, first.Hit, cancellationToken);
                SkeletonBodyContent otherContent = SkeletonDecoder.ReadRaw(
                    otherStream, other.ArchivePath, other.Hit, cancellationToken);
                if (!HeadEquivalent(firstContent.Head, otherContent.Head)
                    || !firstContent.Body.AsSpan().SequenceEqual(otherContent.Body))
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or InvalidDataException)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HeadEquivalent(SkeletonHead left, SkeletonHead right) =>
        left.NameHash == right.NameHash
        && left.LinkHash == right.LinkHash
        && left.LinkSize == right.LinkSize
        && left.BodySize == right.BodySize
        && left.Version == right.Version;

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    private static string Describe(Occurrence occurrence) =>
        $"{occurrence.Key.FullPath}@{occurrence.Key.Offset:X}";

    private static string Describe(SkeletonOccurrenceFailure failure) =>
        $"{failure.ArchivePath}@{failure.Offset:X}: {failure.Message}";

    private sealed record SourceRevisionBinding(string Path, SourceRevision Revision);

    private sealed record CachedResolution(
        SkeletonBodyResolution Resolution,
        IReadOnlyList<SourceRevisionBinding> Revisions,
        bool RevisionsComplete);

    private sealed class Occurrence
    {
        public Occurrence(BodyKey key, IEnumerable<SkeletonEntry> rows)
        {
            Key = key;
            Rows = rows
                .OrderBy(row => row.ArchivePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.ArchivePath, StringComparer.Ordinal)
                .ThenBy(row => row.Offset)
                .ToList()
                .AsReadOnly();
        }

        public BodyKey Key { get; }

        public IReadOnlyList<SkeletonEntry> Rows { get; }
    }
}
