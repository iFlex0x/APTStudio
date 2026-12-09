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

// Unavailable aliases stay in the group for diagnostics.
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

// An ambiguous resolution never has a Representative.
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

    public IReadOnlyList<AssetEntry> AcceptedRows { get; init; } = Array.Empty<AssetEntry>();

    // The only decodable candidate was selected without proving equivalence to rejected ones.
    public bool IsFallback { get; init; }

    // An unavailable, stale or undecodable candidate was rejected; this is not a clean resolution.
    public bool HasRejectedCandidates { get; init; }
}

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
                // Dropping the row would make an ambiguous hash look single or equivalent.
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

// No archive order is used as a preference; byte-identical copies are equivalent.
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

    public int Count => _byHash.Count;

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

// The probe returns null for a usable row and an error message otherwise.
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

    // For probes that materialize the whole body: compare against the first candidate, then
    // release it. Probe and comparison must apply the same decodability rule.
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
                    + "not as the intended occurrence. "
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
                    "failed bodies: " + string.Join(" ", probeErrors));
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

    // Every row must carry a usable revision: a missing one cannot keep a cached resolution.
    public static bool IsCurrent(
        IReadOnlyList<BodyOccurrence> occurrences,
        out string? detail)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        Dictionary<(string Path, SourceRevision Revision), bool> revisionMatches = new();
        foreach (BodyOccurrence occurrence in occurrences)
        {
            // An unavailable row may become available, so its revision is checked too.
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
            // A missing revision is best-effort, not stale; only disagreement rejects.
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
            diagnostics.Add($"matching bodies could not be compared: {ex.Message}.");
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
