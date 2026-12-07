// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Assets;

public enum BodyOccurrenceKind
{
    Missing,
    Unavailable,
    Single,
    Equivalent,
    Ambiguous,
}

/// <summary>
/// One physical body occurrence: a normalized body path and byte offset plus
/// every logical catalog row that resolves to it. Rows are retained even when
/// they are unavailable, so callers can report the exact provenance they saw.
/// </summary>
public sealed class BodyOccurrence
{
    public BodyOccurrence(BodyKey key, IEnumerable<AssetEntry> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Key = key;
        Rows = rows
            .OrderBy(row => row.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.ArchivePath, StringComparer.Ordinal)
            .ThenByDescending(row => row.Row.CompressedSize)
            .ThenBy(row => row.Row.BodyOffset)
            .ToList()
            .AsReadOnly();
        PreferredRow = Rows.FirstOrDefault(row => row.BodyAvailable);
    }

    public BodyKey Key { get; }

    public IReadOnlyList<AssetEntry> Rows { get; }

    public AssetEntry? PreferredRow { get; }

    public bool AnyAvailable => PreferredRow is not null;
}

/// <summary>
/// The result of applying the physical-occurrence policy to one logical hash.
/// <see cref="Representative"/> is non-null only for a resolved result; it is
/// never chosen from an ambiguous set.
/// </summary>
public sealed record BodyOccurrenceResolution(
    ulong ClassHash,
    ulong NameHash,
    BodyOccurrenceKind Kind,
    BodyOccurrence? Representative,
    IReadOnlyList<BodyOccurrence> Occurrences,
    IReadOnlyList<string> Diagnostics,
    AssetEntry? SelectedRow = null)
{
    public bool IsResolved =>
        (Kind is BodyOccurrenceKind.Single or BodyOccurrenceKind.Equivalent)
        && Representative is not null;

    public AssetEntry? RepresentativeRow => SelectedRow ?? Representative?.PreferredRow;

    /// <summary>
    /// Available logical rows that belong to the accepted equivalence set.
    /// Observed but rejected, stale, unavailable or corrupt candidates are not
    /// included. Consumers must use this set, not <see cref="Occurrences"/>,
    /// to authorize a selected occurrence.
    /// </summary>
    public IReadOnlyList<AssetEntry> AcceptedRows { get; init; } = Array.Empty<AssetEntry>();

    /// <summary>
    /// True when the resolved representative is the only decodable candidate
    /// after other occurrences were rejected. This is a fallback, not proof
    /// that the rejected occurrences agree with the representative.
    /// </summary>
    public bool IsFallback { get; init; }

    /// <summary>
    /// True when the resolution had to reject an unavailable, stale or
    /// undecodable candidate. Consumers that require a fully proven binding
    /// must not treat this as a clean resolution.
    /// </summary>
    public bool HasRejectedCandidates { get; init; }
}

/// <summary>
/// Shared physical grouping for catalog rows that are not all
/// <see cref="AssetEntry"/> instances. Rows are grouped by logical hash and
/// then by <see cref="BodyKey.PhysicalComparer"/>; formats that need a
/// different decoded result still supply their own probe and comparison.
/// </summary>
internal static class BodyOccurrenceGrouping
{
    public static Dictionary<TKey, Dictionary<BodyKey, List<TRow>>> ByHash<TRow, TKey>(
        IEnumerable<TRow> rows,
        Func<TRow, TKey> hashOf,
        Func<TRow, string> pathOf,
        Func<TRow, long> offsetOf)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(hashOf);
        ArgumentNullException.ThrowIfNull(pathOf);
        ArgumentNullException.ThrowIfNull(offsetOf);

        Dictionary<TKey, Dictionary<BodyKey, List<TRow>>> grouped = new();
        foreach (TRow row in rows)
        {
            if (!BodyKey.TryCreate(pathOf(row), offsetOf(row), out BodyKey key, out string? keyError))
            {
                // A silently dropped row can make an ambiguous hash look single
                // or equivalent. Reject the malformed catalog input instead.
                throw new InvalidDataException(
                    $"row body path or offset is invalid: {keyError}");
            }

            TKey hash = hashOf(row);
            if (!grouped.TryGetValue(hash, out Dictionary<BodyKey, List<TRow>>? bodies))
            {
                bodies = new Dictionary<BodyKey, List<TRow>>(BodyKey.PhysicalComparer);
                grouped.Add(hash, bodies);
            }

            if (!bodies.TryGetValue(key, out List<TRow>? groupRows))
            {
                groupRows = new List<TRow>();
                bodies.Add(key, groupRows);
            }

            groupRows.Add(row);
        }

        return grouped;
    }
}

/// <summary>
/// Groups catalog rows by logical class/name and physical body, then resolves a
/// hash without an archive-order preference. Byte-identical copies are
/// equivalent; differing decodable bodies are ambiguous.
/// </summary>
public sealed class BodyOccurrenceIndex
{
    private readonly Dictionary<(ulong ClassHash, ulong NameHash), IReadOnlyList<BodyOccurrence>> _byHash;
    private readonly CurrentValueCache<
        (ulong ClassHash, ulong NameHash),
        BodyOccurrenceResolution> _resolved = new();

    private BodyOccurrenceIndex(
        Dictionary<(ulong ClassHash, ulong NameHash), IReadOnlyList<BodyOccurrence>> byHash)
    {
        _byHash = byHash;
    }

    public static BodyOccurrenceIndex Empty { get; } =
        new(new Dictionary<(ulong ClassHash, ulong NameHash), IReadOnlyList<BodyOccurrence>>());

    public int Count => _byHash.Count;

    /// <summary>
    /// Groups entries by logical class/name and physical body. Every entry must
    /// have a fully qualified body path and a non-negative offset; an invalid
    /// row is rejected with <see cref="InvalidDataException"/> instead of being
    /// silently omitted from occurrence counts.
    /// </summary>
    public static BodyOccurrenceIndex Create(IEnumerable<AssetEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Dictionary<
            (ulong ClassHash, ulong NameHash),
            Dictionary<BodyKey, List<AssetEntry>>> grouped =
            BodyOccurrenceGrouping.ByHash(
                entries,
                entry => (entry.ClassHash, entry.NameHash),
                entry => entry.BodyArchivePath,
                entry => entry.Row.BodyOffset);

        Dictionary<(ulong ClassHash, ulong NameHash), IReadOnlyList<BodyOccurrence>> byHash =
            new(grouped.Count);
        foreach (KeyValuePair<
            (ulong ClassHash, ulong NameHash),
            Dictionary<BodyKey, List<AssetEntry>>> pair in grouped)
        {
            List<BodyOccurrence> occurrences = pair.Value
                .Select(item => new BodyOccurrence(item.Key, item.Value))
                .OrderBy(occurrence => occurrence.Key.FullPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(occurrence => occurrence.Key.FullPath, StringComparer.Ordinal)
                .ThenBy(occurrence => occurrence.Key.Offset)
                .ToList();
            byHash.Add(pair.Key, occurrences.AsReadOnly());
        }

        return new BodyOccurrenceIndex(byHash);
    }

    public IReadOnlyList<BodyOccurrence> Find(ulong classHash, ulong nameHash) =>
        _byHash.TryGetValue((classHash, nameHash), out IReadOnlyList<BodyOccurrence>? occurrences)
            ? occurrences
            : Array.Empty<BodyOccurrence>();

    public BodyOccurrenceResolution Resolve(
        ulong classHash,
        ulong nameHash,
        CancellationToken cancellationToken = default)
    {
        (ulong ClassHash, ulong NameHash) key = (classHash, nameHash);
        return _resolved.GetOrAdd(
            key,
            cached => BodyOccurrenceResolver.IsCurrent(cached.Occurrences, out _),
            () => BodyOccurrenceResolver.Resolve(
                classHash,
                nameHash,
                Find(classHash, nameHash),
                probe: null,
                comparison: null,
                cancellationToken));
    }
}

/// <summary>
/// Applies the shared policy to one hash. A probe is optional; when supplied it
/// is used when bodies differ or aliases disagree on their declared extent.
/// A probe returns null for a usable row and an error message otherwise.
/// </summary>
public static class BodyOccurrenceResolver
{
    public static BodyOccurrenceResolution Resolve(
        ulong classHash,
        ulong nameHash,
        IReadOnlyList<BodyOccurrence> occurrences,
        Func<AssetEntry, string?>? probe = null,
        Func<AssetEntry, AssetEntry, CancellationToken, bool>? comparison = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        List<string> diagnostics = new();
        if (occurrences.Count == 0)
        {
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Missing,
                null,
                occurrences,
                diagnostics);
        }

        List<BodyOccurrence> available = CollectAvailable(
            occurrences, diagnostics, cancellationToken, out bool rejected);

        if (available.Count == 0)
        {
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Unavailable,
                null,
                occurrences,
                diagnostics)
            {
                HasRejectedCandidates = rejected,
            };
        }

        bool probeAliases = probe is not null && available.Exists(HasDifferentAliasExtent);
        if (available.Count == 1 && !probeAliases)
        {
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Single,
                available[0],
                occurrences,
                diagnostics,
                SelectedRow: available[0].PreferredRow)
            {
                AcceptedRows = AcceptedRowsFor([available[0]]),
                HasRejectedCandidates = rejected,
            };
        }

        List<AssetEntry> preferredRows = available
            .Select(occurrence => occurrence.PreferredRow!)
            .ToList();
        bool bodiesEquivalent = !probeAliases && (comparison is null
            ? AllStoredBytesEquivalent(preferredRows, diagnostics, cancellationToken)
            : AllEquivalent(preferredRows, comparison, diagnostics, cancellationToken));
        if (bodiesEquivalent)
        {
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Equivalent,
                available[0],
                occurrences,
                diagnostics,
                SelectedRow: available[0].PreferredRow)
            {
                AcceptedRows = AcceptedRowsFor(available),
                HasRejectedCandidates = rejected,
            };
        }

        if (probe is null)
        {
            AddCandidateDiagnostic(diagnostics, "differing physical bodies", available);
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Ambiguous,
                null,
                occurrences,
                diagnostics)
            {
                HasRejectedCandidates = rejected,
            };
        }

        List<ProbedOccurrence> decodable = new();
        List<string> probeErrors = new();
        foreach (BodyOccurrence occurrence in available)
        {
            List<AssetEntry> rows = ProbeRows(occurrence, probe, probeErrors, cancellationToken);
            if (rows.Count > 0)
            {
                decodable.Add(new ProbedOccurrence(occurrence, rows));
            }
        }

        List<AssetEntry> decodableRows = decodable
            .Select(item => item.Rows[0])
            .ToList();
        bool decodableEquivalent = decodableRows.Count > 1 && (comparison is null
            ? AllStoredBytesEquivalent(decodableRows, diagnostics, cancellationToken)
            : AllEquivalent(decodableRows, comparison, diagnostics, cancellationToken));
        return ClassifyDecodable(
            classHash,
            nameHash,
            occurrences,
            decodable,
            probeErrors,
            decodableEquivalent,
            available.Count > 1,
            rejected,
            diagnostics);
    }

    /// <summary>
    /// Resolves one hash while probing and comparing each decodable candidate
    /// in a single pass. The stored-byte fast path is unchanged. This variant
    /// exists for formats whose probe materializes the complete body: the body
    /// can be compared with the first decodable candidate and released instead
    /// of retaining one decoded body per occurrence. Probe and comparison must
    /// apply the same decodability rule for this variant to preserve the
    /// ordinary resolution outcome.
    /// </summary>
    internal static BodyOccurrenceResolution ResolveSequential(
        ulong classHash,
        ulong nameHash,
        IReadOnlyList<BodyOccurrence> occurrences,
        Func<AssetEntry, string?> probe,
        Func<AssetEntry, AssetEntry, CancellationToken, bool> comparison,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(comparison);
        List<string> diagnostics = new();
        if (occurrences.Count == 0)
        {
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Missing,
                null,
                occurrences,
                diagnostics);
        }

        List<BodyOccurrence> available = CollectAvailable(
            occurrences, diagnostics, cancellationToken, out bool rejected);
        if (available.Count == 0)
        {
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Unavailable,
                null,
                occurrences,
                diagnostics)
            {
                HasRejectedCandidates = rejected,
            };
        }

        bool probeAliases = available.Exists(HasDifferentAliasExtent);
        if (available.Count == 1 && !probeAliases)
        {
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Single,
                available[0],
                occurrences,
                diagnostics,
                SelectedRow: available[0].PreferredRow)
            {
                AcceptedRows = AcceptedRowsFor([available[0]]),
                HasRejectedCandidates = rejected,
            };
        }

        List<AssetEntry> preferredRows = available
            .Select(occurrence => occurrence.PreferredRow!)
            .ToList();
        if (!probeAliases && AllStoredBytesEquivalent(preferredRows, diagnostics, cancellationToken))
        {
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Equivalent,
                available[0],
                occurrences,
                diagnostics,
                SelectedRow: available[0].PreferredRow)
            {
                AcceptedRows = AcceptedRowsFor(available),
                HasRejectedCandidates = rejected,
            };
        }

        List<ProbedOccurrence> decodable = new();
        List<string> probeErrors = new();
        AssetEntry? first = null;
        bool decodableEquivalent = true;
        foreach (BodyOccurrence occurrence in available)
        {
            List<AssetEntry> rows = ProbeRows(occurrence, probe, probeErrors, cancellationToken);
            if (rows.Count == 0)
            {
                continue;
            }

            AssetEntry row = rows[0];
            decodable.Add(new ProbedOccurrence(occurrence, rows));
            if (first is null)
            {
                first = row;
                continue;
            }

            if (!decodableEquivalent)
            {
                continue;
            }

            try
            {
                if (!comparison(first, row, cancellationToken))
                {
                    decodableEquivalent = false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or InvalidDataException or NotSupportedException)
            {
                // The probe records the per-body reason; a comparison failure
                // is not a second diagnostic.
                decodableEquivalent = false;
            }
        }

        return ClassifyDecodable(
            classHash,
            nameHash,
            occurrences,
            decodable,
            probeErrors,
            decodableEquivalent,
            available.Count > 1,
            rejected,
            diagnostics);
    }

    private static BodyOccurrenceResolution ClassifyDecodable(
        ulong classHash,
        ulong nameHash,
        IReadOnlyList<BodyOccurrence> occurrences,
        List<ProbedOccurrence> decodable,
        List<string> probeErrors,
        bool decodableEquivalent,
        bool competingBodies,
        bool rejected,
        List<string> diagnostics)
    {
        if (decodable.Count == 0)
        {
            diagnostics.Add(
                $"no decodable occurrence. {string.Join(" ", probeErrors)}");
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Unavailable,
                null,
                occurrences,
                diagnostics)
            {
                HasRejectedCandidates = true,
            };
        }

        if (decodable.Count == 1)
        {
            if (competingBodies)
            {
                diagnostics.Add(
                    $"only {Describe(decodable[0].Occurrence)} is decodable; using it as a fallback, "
                    + "not as proof that it is the intended occurrence. "
                    + string.Join(" ", probeErrors));
            }
            else if (probeErrors.Count > 0)
            {
                diagnostics.Add("failed aliases: " + string.Join(" ", probeErrors));
            }
            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Single,
                decodable[0].Occurrence,
                occurrences,
                diagnostics,
                SelectedRow: decodable[0].Rows[0])
            {
                AcceptedRows = decodable[0].Rows.AsReadOnly(),
                IsFallback = competingBodies,
                HasRejectedCandidates = rejected || probeErrors.Count > 0,
            };
        }

        if (decodableEquivalent)
        {
            if (probeErrors.Count > 0)
            {
                diagnostics.Add(
                    "failed candidates: " + string.Join(" ", probeErrors));
            }

            return new BodyOccurrenceResolution(
                classHash,
                nameHash,
                BodyOccurrenceKind.Equivalent,
                decodable[0].Occurrence,
                occurrences,
                diagnostics,
                SelectedRow: decodable[0].Rows[0])
            {
                AcceptedRows = decodable.SelectMany(item => item.Rows).ToList().AsReadOnly(),
                HasRejectedCandidates = rejected || probeErrors.Count > 0,
            };
        }

        AddCandidateDiagnostic(
            diagnostics,
            "multiple decodable physical bodies",
            decodable.Select(item => item.Occurrence).ToList());
        if (probeErrors.Count > 0)
        {
            diagnostics.Add(string.Join(" ", probeErrors));
        }

        return new BodyOccurrenceResolution(
            classHash,
            nameHash,
            BodyOccurrenceKind.Ambiguous,
            null,
            occurrences,
            diagnostics)
        {
            HasRejectedCandidates = rejected || probeErrors.Count > 0,
        };
    }

    private static List<BodyOccurrence> CollectAvailable(
        IReadOnlyList<BodyOccurrence> occurrences,
        List<string> diagnostics,
        CancellationToken cancellationToken,
        out bool rejected)
    {
        List<BodyOccurrence> available = new(occurrences.Count);
        Dictionary<(string Path, SourceRevision Revision), bool> revisionMatches = new();
        rejected = false;
        foreach (BodyOccurrence occurrence in occurrences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!occurrence.AnyAvailable)
            {
                rejected = true;
                string error = occurrence.Rows
                    .Select(row => row.BodyError)
                    .FirstOrDefault(message => !string.IsNullOrWhiteSpace(message))
                    ?? "no readable body";
                diagnostics.Add(
                    $"{Describe(occurrence)} is an unavailable occurrence: {error}.");
                continue;
            }

            if (IsStale(occurrence, revisionMatches, out string? staleDetail))
            {
                rejected = true;
                diagnostics.Add(
                    $"{Describe(occurrence)} changed since cataloging; {staleDetail}.");
                continue;
            }

            available.Add(occurrence);
        }

        return available;
    }

    /// <summary>
    /// Revalidates every row revision used by a cached resolution. A
    /// representative-only check would miss a changed sibling that
    /// contributed to equivalence or to a diagnosed fallback. Every row must
    /// carry a usable captured revision: a null or sentinel revision is
    /// unverified, so it cannot authorize reuse of a cached resolution.
    /// </summary>
    public static bool IsCurrent(
        IReadOnlyList<BodyOccurrence> occurrences,
        out string? detail)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        Dictionary<(string Path, SourceRevision Revision), bool> revisionMatches = new();
        foreach (BodyOccurrence occurrence in occurrences)
        {
            // An unavailable row still has to be verified: it may become
            // available at the same path, and a cached resolution that
            // rejected it would otherwise outlive that change.
            if (!TryAgreeOnRevision(
                    occurrence,
                    availableRowsOnly: false,
                    requireUsableRevision: true,
                    out SourceRevision captured,
                    out detail)
                || !RevisionMatches(occurrence, captured, revisionMatches))
            {
                detail ??= "the captured revision no longer matches";
                return false;
            }
        }

        detail = null;
        return true;
    }

    private static bool IsStale(
        BodyOccurrence occurrence,
        Dictionary<(string Path, SourceRevision Revision), bool> revisionMatches,
        out string? detail)
    {
        if (!TryAgreeOnRevision(
                occurrence,
                availableRowsOnly: true,
                requireUsableRevision: false,
                out SourceRevision captured,
                out detail))
        {
            // No usable revision is best-effort rather than stale. Disagreeing
            // revisions are a rejected occurrence.
            return detail is not null;
        }

        if (RevisionMatches(occurrence, captured, revisionMatches))
        {
            detail = null;
            return false;
        }

        detail = "the captured revision no longer matches";
        return true;
    }

    private static bool TryAgreeOnRevision(
        BodyOccurrence occurrence,
        bool availableRowsOnly,
        bool requireUsableRevision,
        out SourceRevision revision,
        out string? detail)
    {
        revision = default;
        SourceRevision? first = null;
        foreach (AssetEntry row in occurrence.Rows)
        {
            if (availableRowsOnly && !row.BodyAvailable)
            {
                continue;
            }

            SourceRevision? candidate = row.Revision;
            if (requireUsableRevision && candidate is not { IsUsable: true })
            {
                detail = "no usable captured revision";
                return false;
            }

            if (candidate is not SourceRevision value)
            {
                continue;
            }

            if (first is null)
            {
                first = value;
            }
            else if (first.Value != value)
            {
                detail = "revisions disagree";
                return false;
            }
        }

        if (first is not { } agreed)
        {
            detail = requireUsableRevision ? "no rows to verify" : null;
            return false;
        }

        revision = agreed;
        detail = null;
        return true;
    }

    private static bool RevisionMatches(
        BodyOccurrence occurrence,
        SourceRevision revision,
        Dictionary<(string Path, SourceRevision Revision), bool> revisionMatches)
    {
        (string Path, SourceRevision Revision) key = (
            occurrence.Key.FullPath, revision);
        if (!revisionMatches.TryGetValue(key, out bool matches))
        {
            matches = revision.Matches(occurrence.Key.FullPath);
            revisionMatches.Add(key, matches);
        }

        return matches;
    }

    private static bool AllStoredBytesEquivalent(
        IReadOnlyList<AssetEntry> rows,
        List<string> diagnostics,
        CancellationToken cancellationToken)
    {
        try
        {
            return BodyContent.RowsAllEquivalent(rows, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidDataException)
        {
            diagnostics.Add($"candidate bodies could not be compared: {ex.Message}.");
            return false;
        }
    }

    private static bool AllEquivalent(
        IReadOnlyList<AssetEntry> rows,
        Func<AssetEntry, AssetEntry, CancellationToken, bool> comparison,
        List<string> diagnostics,
        CancellationToken cancellationToken)
    {
        AssetEntry first = rows[0];
        for (int index = 1; index < rows.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssetEntry other = rows[index];
            try
            {
                if (!comparison(first, other, cancellationToken))
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or InvalidDataException or NotSupportedException)
            {
                // The probe path below records the per-body reason when one is
                // requested; a comparison failure is not a second diagnostic.
                return false;
            }
        }

        return true;
    }

    private static bool HasDifferentAliasExtent(BodyOccurrence occurrence) =>
        occurrence.Rows.Any(row => row.BodyAvailable
            && row.Row.CompressedSize != occurrence.PreferredRow!.Row.CompressedSize);

    private sealed record ProbedOccurrence(BodyOccurrence Occurrence, List<AssetEntry> Rows);

    private static List<AssetEntry> ProbeRows(
        BodyOccurrence occurrence,
        Func<AssetEntry, string?> probe,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        List<AssetEntry> accepted = new();
        foreach (AssetEntry row in occurrence.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!row.BodyAvailable)
            {
                continue;
            }

            string? error;
            try
            {
                error = probe(row);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or InvalidDataException or NotSupportedException)
            {
                error = ex.Message;
            }

            if (error is null)
            {
                accepted.Add(row);
            }
            else
            {
                errors.Add($"{Describe(row)}: {error}");
            }
        }

        return accepted;
    }

    private static void AddCandidateDiagnostic(
        List<string> diagnostics,
        string label,
        IReadOnlyList<BodyOccurrence> occurrences)
    {
        diagnostics.Add(
            $"{label}: {string.Join(", ", occurrences.Select(Describe))}. "
            + "No occurrence was selected.");
    }

    private static IReadOnlyList<AssetEntry> AcceptedRowsFor(
        IEnumerable<BodyOccurrence> occurrences) =>
        occurrences
            .SelectMany(occurrence => occurrence.Rows)
            .Where(row => row.BodyAvailable)
            .ToList()
            .AsReadOnly();

    private static string Describe(BodyOccurrence occurrence)
    {
        string archives = string.Join(
            ", ",
            occurrence.Rows
                .Select(row => Path.GetFileName(row.ArchivePath))
                .Distinct(StringComparer.OrdinalIgnoreCase));
        return $"{Path.GetFileName(occurrence.Key.FullPath)}@0x{occurrence.Key.Offset:X} "
            + $"({archives})";
    }

    private static string Describe(AssetEntry row) =>
        $"{Path.GetFileName(row.ArchivePath)} 0x{row.NameHash:X16} at "
        + $"{Path.GetFileName(row.BodyArchivePath)}@0x{row.Row.BodyOffset:X}";
}
