// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;
using AptStudio.Core.Skins;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Links;

/// <summary>
/// Shared link/skeleton index pipeline: materializes the logical rows, groups
/// them by physical body (<see cref="BodyKey.PhysicalComparer"/>), opens one
/// stream per contiguous path run, probes the header once, classifies every
/// available row against that header, decodes once and freezes the result.
/// </summary>
internal static class SkinOccurrenceIndexBuilder
{
    private const int CancellationRowChunk = 256;

    public static SkinLinkIndex BuildLinks(
        IEnumerable<AssetEntry> entries,
        Func<string, Stream> openBody,
        bool reportUnsupported,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken)
    {
        SkinBuildResult<SkinLinkData> result = BuildCore(
            entries,
            openBody,
            static head => head.TotalSize,
            static (stream, archivePath, row, head) =>
                SkinLinkReader.ReadWithHead(stream, archivePath, row, head),
            reportUnsupported,
            progress,
            cancellationToken);

        List<(int Ordinal, SkinLinkEntry Entry)> ordered = new(result.Bodies.Count);
        Dictionary<ulong, List<SkinLinkEntry>> byMesh = new();
        int seen = 0;
        foreach (SkinBodyOutcome<SkinLinkData> outcome in result.Bodies)
        {
            seen++;
            if ((seen & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            SkinLinkEntry entry = new(outcome.Representative, outcome.Decoded)
            {
                Occurrences = outcome.Occurrences,
            };
            ordered.Add((outcome.FirstOrdinal, entry));
            foreach (ulong mesh in outcome.Decoded.MeshLinks.Distinct())
            {
                if (!byMesh.TryGetValue(mesh, out List<SkinLinkEntry>? list))
                {
                    list = new List<SkinLinkEntry>();
                    byMesh.Add(mesh, list);
                }

                list.Add(entry);
            }
        }

        IReadOnlyList<SkinLinkEntry> frozenEntries = ordered
            .OrderBy(pair => pair.Ordinal)
            .Select(pair => pair.Entry)
            .ToList()
            .AsReadOnly();
        IReadOnlyDictionary<ulong, IReadOnlyList<SkinLinkEntry>> frozenByMesh =
            FreezeReverse(byMesh, entry => entry.Row, cancellationToken);
        // FreezeReverse checks cooperatively; close the return window before publishing.
        cancellationToken.ThrowIfCancellationRequested();
        return new SkinLinkIndex(frozenEntries, frozenByMesh, result.Failures);
    }

    public static SkinSkeletonIndex BuildSkeletons(
        IEnumerable<AssetEntry> entries,
        Func<string, Stream> openBody,
        bool reportUnsupported,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken)
    {
        SkinBuildResult<SkinBinding> result = BuildCore(
            entries,
            openBody,
            static head => SkinHead.HeaderSize + (long)head.LinkSize,
            static (stream, archivePath, row, head) =>
                SkinBinding.ReadWithHead(stream, archivePath, row, head),
            reportUnsupported,
            progress,
            cancellationToken);

        List<(int Ordinal, SkinSkeletonUse Use)> ordered = new(result.Bodies.Count);
        Dictionary<ulong, List<SkinSkeletonUse>> bySkeleton = new();
        int noSkeleton = 0;
        int seen = 0;
        foreach (SkinBodyOutcome<SkinBinding> outcome in result.Bodies)
        {
            seen++;
            if ((seen & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            SkinSkeletonUse use = new(
                outcome.Representative,
                outcome.Decoded.SkeletonRoot,
                outcome.Decoded.Kind)
            {
                Occurrences = outcome.Occurrences,
            };
            ordered.Add((outcome.FirstOrdinal, use));
            if (!use.HasSkeleton)
            {
                noSkeleton++;
                continue;
            }

            if (!bySkeleton.TryGetValue(use.SkeletonRoot, out List<SkinSkeletonUse>? list))
            {
                list = new List<SkinSkeletonUse>();
                bySkeleton.Add(use.SkeletonRoot, list);
            }

            list.Add(use);
        }

        IReadOnlyList<SkinSkeletonUse> frozenEntries = ordered
            .OrderBy(pair => pair.Ordinal)
            .Select(pair => pair.Use)
            .ToList()
            .AsReadOnly();
        IReadOnlyDictionary<ulong, IReadOnlyList<SkinSkeletonUse>> frozenBySkeleton =
            FreezeReverse(bySkeleton, use => use.Row, cancellationToken);
        // FreezeReverse checks cooperatively; close the return window before publishing.
        cancellationToken.ThrowIfCancellationRequested();
        return new SkinSkeletonIndex(
            frozenEntries,
            frozenBySkeleton,
            result.Failures,
            noSkeleton);
    }

    private static SkinBuildResult<T> BuildCore<T>(
        IEnumerable<AssetEntry> entries,
        Func<string, Stream> openBody,
        Func<SkinHead, long> requiredExtent,
        Func<Stream, string, DpcEntry, SkinHead, T> decode,
        bool reportUnsupported,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(openBody);
        ArgumentNullException.ThrowIfNull(requiredExtent);
        ArgumentNullException.ThrowIfNull(decode);

        List<CatalogFailure> failures = new();
        List<RowState> rows = Materialize(
            entries, reportUnsupported, failures, cancellationToken);
        List<Bucket> buckets = Group(rows, cancellationToken);

        // Sort by normalized path so every offset of one physical path is
        // processed while the same stream is open. The output order is rebuilt
        // from each bucket's first input ordinal afterwards.
        cancellationToken.ThrowIfCancellationRequested();
        buckets.Sort(static (left, right) =>
        {
            int path = StringComparer.Ordinal.Compare(left.Key.FullPath, right.Key.FullPath);
            return path != 0 ? path : left.Key.Offset.CompareTo(right.Key.Offset);
        });
        cancellationToken.ThrowIfCancellationRequested();

        List<SkinBodyOutcome<T>> bodies = new(buckets.Count);
        Stream? current = null;
        string? currentPath = null;
        Exception? primary = null;
        try
        {
            for (int index = 0; index < buckets.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Bucket bucket = buckets[index];
                progress?.Report(new CatalogProgress(
                    index + 1,
                    buckets.Count,
                    Path.GetFileName(bucket.Rows[0].Entry.ArchivePath)));
                cancellationToken.ThrowIfCancellationRequested();

                if (current is not null
                    && !StringComparer.Ordinal.Equals(currentPath, bucket.Key.FullPath))
                {
                    current.Dispose();
                    current = null;
                    currentPath = null;
                }

                if (TryUnavailable(bucket, failures))
                {
                    // An unavailable bucket does not invalidate a stream that
                    // is already open for the same path.
                    cancellationToken.ThrowIfCancellationRequested();
                    continue;
                }

                if (TryStaleBeforeOpen(bucket, failures))
                {
                    CloseCurrent(ref current, ref currentPath);
                    cancellationToken.ThrowIfCancellationRequested();
                    continue;
                }

                SkinBodyOutcome<T>? outcome = null;
                try
                {
                    if (current is null)
                    {
                        current = openBody(bucket.Key.FullPath);
                        currentPath = bucket.Key.FullPath;
                    }

                    outcome = ProcessBucket(
                        bucket,
                        current,
                        requiredExtent,
                        decode,
                        failures,
                        cancellationToken);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException
                    or UnauthorizedAccessException)
                {
                    failures.Add(ReadFailure(bucket, ex));
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (outcome is not null)
                {
                    bodies.Add(outcome);
                }
                else
                {
                    // A probe/decode/stale failure or an all-conflict bucket
                    // leaves the source suspect; the next bucket reopens it.
                    CloseCurrent(ref current, ref currentPath);
                }

                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        catch (Exception ex)
        {
            primary = ex;
            throw;
        }
        finally
        {
            if (current is not null)
            {
                if (primary is null)
                {
                    current.Dispose();
                }
                else
                {
                    // The build exception is already unwinding; a second
                    // cleanup failure must not replace it.
                    try
                    {
                        current.Dispose();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        bodies.Sort(static (left, right) => left.FirstOrdinal.CompareTo(right.FirstOrdinal));
        cancellationToken.ThrowIfCancellationRequested();
        SkinBuildResult<T> built = new(bodies.AsReadOnly(), failures.AsReadOnly());
        cancellationToken.ThrowIfCancellationRequested();
        return built;
    }

    private static List<RowState> Materialize(
        IEnumerable<AssetEntry> entries,
        bool reportUnsupported,
        List<CatalogFailure> failures,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<RowState> rows = new();
        int seen = 0;
        int ordinal = 0;
        foreach (AssetEntry entry in entries)
        {
            seen++;
            ordinal++;
            if ((seen & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (entry.ClassHash != SkinHead.SkinClass)
            {
                if (reportUnsupported)
                {
                    failures.Add(UnsupportedClassFailure(entry));
                }

                continue;
            }

            if (!BodyKey.TryCreate(
                entry.BodyArchivePath,
                entry.Row.BodyOffset,
                out BodyKey key,
                out string? error))
            {
                failures.Add(UnsupportedKeyFailure(entry, error));
                continue;
            }

            rows.Add(new RowState(entry, ordinal - 1, key));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return rows;
    }

    private static List<Bucket> Group(List<RowState> rows, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<BodyKey, Bucket> byBody = new(BodyKey.PhysicalComparer);
        int seen = 0;
        foreach (RowState row in rows)
        {
            seen++;
            if ((seen & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!byBody.TryGetValue(row.Key, out Bucket? bucket))
            {
                bucket = new Bucket(row.Key, row.Ordinal);
                byBody.Add(row.Key, bucket);
            }

            bucket.Rows.Add(row);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return byBody.Values.ToList();
    }

    private static bool TryUnavailable(Bucket bucket, List<CatalogFailure> failures)
    {
        if (bucket.Rows.Any(row => row.Entry.BodyAvailable))
        {
            return false;
        }

        AssetEntry first = bucket.Rows[0].Entry;
        string references = bucket.Rows.Count == 1
            ? "1 logical reference"
            : $"{bucket.Rows.Count} logical references";
        failures.Add(new CatalogFailure(
            first.ArchivePath,
            $"skin 0x{first.NameHash:X16}: {first.BodyError} at body {bucket.Key.FullPath} "
            + $"offset {bucket.Key.Offset} ({references}).")
        {
            Kind = CatalogFailureKind.Unavailable,
        });
        return true;
    }

    private static bool TryStaleBeforeOpen(Bucket bucket, List<CatalogFailure> failures)
    {
        SourceRevision? first = null;
        bool disagree = false;
        foreach (RowState row in bucket.Rows)
        {
            if (!row.Entry.BodyAvailable)
            {
                continue;
            }

            if (row.Entry.Revision is not SourceRevision revision)
            {
                continue;
            }

            if (first is null)
            {
                first = revision;
            }
            else if (first.Value != revision)
            {
                disagree = true;
                break;
            }
        }

        if (disagree)
        {
            failures.Add(StaleFailure(bucket, "revisions disagree"));
            return true;
        }

        if (first is not null && !first.Value.Matches(bucket.Key.FullPath))
        {
            failures.Add(StaleFailure(bucket, "revision no longer matches"));
            return true;
        }

        return false;
    }

    private static bool TryStaleAfterRead(Bucket bucket)
    {
        foreach (RowState row in bucket.Rows)
        {
            if (!row.Entry.BodyAvailable)
            {
                continue;
            }

            if (row.Entry.Revision is SourceRevision revision
                && !revision.Matches(bucket.Key.FullPath))
            {
                return true;
            }
        }

        return false;
    }

    private static SkinBodyOutcome<T>? ProcessBucket<T>(
        Bucket bucket,
        Stream stream,
        Func<SkinHead, long> requiredExtent,
        Func<Stream, string, DpcEntry, SkinHead, T> decode,
        List<CatalogFailure> failures,
        CancellationToken cancellationToken)
    {
        AssetEntry first = bucket.Rows[0].Entry;
        string source = $"{Path.GetFileName(first.ArchivePath)} 0x{first.NameHash:X16}";
        byte[] header = BodyRead.ReadExactlyAt(
            stream, bucket.Key.Offset, SkinHead.HeaderSize, source);
        SkinHead head = SkinHead.Parse(header, source);
        cancellationToken.ThrowIfCancellationRequested();

        long required = requiredExtent(head);
        List<RowState> valid = new();
        List<RowState> conflicts = new();
        foreach (RowState row in bucket.Rows)
        {
            if (!row.Entry.BodyAvailable)
            {
                continue;
            }

            if (required < 0
                || row.Entry.NameHash != head.NameHash
                || row.Entry.Row.CompressedSize < required
                || !RowExtent.FitsPhysical(stream, row.Entry.Row))
            {
                conflicts.Add(row);
            }
            else
            {
                valid.Add(row);
            }
        }

        if (valid.Count == 0)
        {
            failures.Add(ConflictFailure(bucket, head, required, stream, conflicts));
            return null;
        }

        RowState representative = SelectRepresentative(valid, required);
        T decoded = decode(
            stream,
            representative.Entry.ArchivePath,
            representative.Entry.Row,
            head);
        cancellationToken.ThrowIfCancellationRequested();

        if (TryStaleAfterRead(bucket))
        {
            failures.Add(StaleFailure(bucket, "revision no longer matches after read"));
            return null;
        }

        if (conflicts.Count > 0)
        {
            failures.Add(ConflictFailure(bucket, head, required, stream, conflicts));
        }

        IReadOnlyList<AssetEntry> occurrences = valid
            .OrderBy(row => row.Entry.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Ordinal)
            .Select(row => row.Entry)
            .ToList()
            .AsReadOnly();
        return new SkinBodyOutcome<T>(
            representative.Entry, decoded, occurrences, bucket.FirstOrdinal);
    }

    private static RowState SelectRepresentative(List<RowState> valid, long required) =>
        valid
            .OrderByDescending(row => row.Entry.Row.CompressedSize == required)
            .ThenByDescending(row => row.Entry.Row.CompressedSize)
            .ThenBy(row => row.Entry.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Ordinal)
            .First();

    private static CatalogFailure ConflictFailure(
        Bucket bucket,
        SkinHead head,
        long required,
        Stream stream,
        List<RowState> conflicts)
    {
        long length = stream.Length;
        List<string> details = new(conflicts.Count);
        foreach (RowState row in conflicts)
        {
            AssetEntry entry = row.Entry;
            if (entry.NameHash != head.NameHash)
            {
                details.Add($"{entry.ArchivePath} row name 0x{entry.NameHash:X16} "
                    + $"!= body name 0x{head.NameHash:X16}");
            }
            else if (required < 0)
            {
                details.Add($"{entry.ArchivePath} row extent {entry.Row.CompressedSize} "
                    + $"cannot satisfy the negative required {required}");
            }
            else if (!RowExtent.FitsPhysical(stream, entry.Row))
            {
                details.Add($"{entry.ArchivePath} row extent {entry.Row.CompressedSize} "
                    + $"at offset {entry.Row.BodyOffset} is outside the {length}-byte stream");
            }
            else
            {
                details.Add($"{entry.ArchivePath} row extent {entry.Row.CompressedSize} "
                    + $"< required {required}");
            }
        }

        AssetEntry first = bucket.Rows[0].Entry;
        return new CatalogFailure(
            first.ArchivePath,
            $"skin 0x{head.NameHash:X16}: body {bucket.Key.FullPath} offset {bucket.Key.Offset}: "
            + string.Join("; ", details) + ".")
        {
            Kind = CatalogFailureKind.Conflict,
        };
    }

    private static CatalogFailure StaleFailure(Bucket bucket, string detail)
    {
        AssetEntry first = bucket.Rows[0].Entry;
        return new CatalogFailure(
            first.ArchivePath,
            $"skin 0x{first.NameHash:X16}: body {bucket.Key.FullPath} offset {bucket.Key.Offset} "
            + $"changed since cataloging ({detail}).")
        {
            Kind = CatalogFailureKind.Stale,
        };
    }

    private static CatalogFailure ReadFailure(Bucket bucket, Exception error)
    {
        AssetEntry first = bucket.Rows[0].Entry;
        return new CatalogFailure(
            first.ArchivePath,
            $"skin 0x{first.NameHash:X16}: body {bucket.Key.FullPath} "
            + $"offset {bucket.Key.Offset}: {error.Message}")
        {
            Kind = CatalogFailureKind.Read,
        };
    }

    private static CatalogFailure UnsupportedClassFailure(AssetEntry entry) =>
        new(
            entry.ArchivePath,
            $"{Path.GetFileName(entry.ArchivePath)} 0x{entry.NameHash:X16}: "
            + $"class {entry.ClassName} is not Skin_Z at body {entry.BodyArchivePath} "
            + $"offset {entry.Row.BodyOffset}.")
        {
            Kind = CatalogFailureKind.Unsupported,
        };

    private static CatalogFailure UnsupportedKeyFailure(AssetEntry entry, string? error) =>
        new(
            entry.ArchivePath,
            $"{Path.GetFileName(entry.ArchivePath)} 0x{entry.NameHash:X16}: "
            + $"{error ?? "body path is invalid"}.")
        {
            Kind = CatalogFailureKind.Unsupported,
        };

    private static IReadOnlyDictionary<ulong, IReadOnlyList<T>> FreezeReverse<T>(
        Dictionary<ulong, List<T>> map,
        Func<T, AssetEntry> row,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<ulong, IReadOnlyList<T>> frozen = new(map.Count);
        int seen = 0;
        foreach (KeyValuePair<ulong, List<T>> pair in map)
        {
            seen++;
            if ((seen & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            frozen.Add(
                pair.Key,
                pair.Value
                    .OrderBy(item => row(item).NameHash)
                    .ThenBy(
                        item => Path.GetFileName(row(item).ArchivePath),
                        StringComparer.OrdinalIgnoreCase)
                    .ThenBy(
                        item => row(item).BodyArchivePath,
                        StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => row(item).Row.BodyOffset)
                    .ToList()
                    .AsReadOnly());
        }

        return new ReadOnlyDictionary<ulong, IReadOnlyList<T>>(frozen);
    }

    private static void CloseCurrent(ref Stream? stream, ref string? path)
    {
        stream?.Dispose();
        stream = null;
        path = null;
    }

    private sealed class RowState(AssetEntry entry, int ordinal, BodyKey key)
    {
        public AssetEntry Entry { get; } = entry;

        public int Ordinal { get; } = ordinal;

        public BodyKey Key { get; } = key;
    }

    private sealed class Bucket(BodyKey key, int firstOrdinal)
    {
        public BodyKey Key { get; } = key;

        public int FirstOrdinal { get; } = firstOrdinal;

        public List<RowState> Rows { get; } = new();
    }

    private sealed record SkinBodyOutcome<T>(
        AssetEntry Representative,
        T Decoded,
        IReadOnlyList<AssetEntry> Occurrences,
        int FirstOrdinal);

    private sealed record SkinBuildResult<T>(
        IReadOnlyList<SkinBodyOutcome<T>> Bodies,
        IReadOnlyList<CatalogFailure> Failures);
}
