// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using AptStudio.Core.Assets;

namespace AptStudio.Core.Meshes;

public enum MeshOccurrenceReadKind
{
    Resolved,
    Missing,
    Unavailable,
    Ambiguous,
    Unreadable,
    Unsupported,
}

/// <summary>
/// Presentation-independent classification of a mesh occurrence that could not
/// be read. <see cref="MeshOccurrenceReadKind.Unreadable"/> is reported as
/// <see cref="Malformed"/> because every candidate body was present but failed
/// its data checks; an unavailable occurrence had no readable body at all.
/// </summary>
public enum MeshOccurrenceFailureKind
{
    Missing,
    Unavailable,
    Malformed,
    Unsupported,
    Ambiguous,
}

public sealed record MeshOccurrenceFailure(
    ulong NameHash,
    MeshOccurrenceFailureKind Kind,
    string Message)
{
    internal static MeshOccurrenceFailure? Describe(
        ulong nameHash,
        MeshOccurrenceReadKind kind,
        IReadOnlyList<string> diagnostics,
        IReadOnlyList<string> errors)
    {
        MeshOccurrenceFailureKind? failureKind = kind switch
        {
            MeshOccurrenceReadKind.Missing => MeshOccurrenceFailureKind.Missing,
            MeshOccurrenceReadKind.Unavailable => MeshOccurrenceFailureKind.Unavailable,
            MeshOccurrenceReadKind.Unreadable => MeshOccurrenceFailureKind.Malformed,
            MeshOccurrenceReadKind.Unsupported => MeshOccurrenceFailureKind.Unsupported,
            MeshOccurrenceReadKind.Ambiguous => MeshOccurrenceFailureKind.Ambiguous,
            _ => null,
        };
        if (failureKind is not { } value)
        {
            return null;
        }

        string summary = value switch
        {
            MeshOccurrenceFailureKind.Missing =>
                $"mesh 0x{nameHash:X16} is missing from the catalog.",
            MeshOccurrenceFailureKind.Unavailable =>
                $"mesh 0x{nameHash:X16} is unavailable.",
            MeshOccurrenceFailureKind.Malformed =>
                $"mesh 0x{nameHash:X16} is malformed (no decodable occurrence).",
            MeshOccurrenceFailureKind.Unsupported =>
                $"mesh 0x{nameHash:X16} is unsupported.",
            _ => $"mesh 0x{nameHash:X16} is ambiguous.",
        };
        bool useErrors = (value is MeshOccurrenceFailureKind.Malformed
                or MeshOccurrenceFailureKind.Unsupported)
            && errors.Count > 0;
        IReadOnlyList<string> detailSource = useErrors ? errors : diagnostics;
        string detail = string.Join(
            " ",
            detailSource.Where(item => !string.IsNullOrWhiteSpace(item)));
        return new MeshOccurrenceFailure(
            nameHash,
            value,
            detail.Length == 0 ? summary : $"{summary} {detail}");
    }
}

/// <summary>What a caller does when a mesh occurrence failure kind occurs.</summary>
public enum MeshOccurrenceFailureMode
{
    Null,
    Report,
    Fatal,
}

/// <summary>
/// Explicit caller policy for one mesh occurrence failure kind. The shared
/// classifier and messages stay in Core; each caller states only whether a
/// kind is fatal, reported with a null result, or silent with a null result.
/// </summary>
public sealed record MeshOccurrenceHandling(
    MeshOccurrenceFailureMode Ambiguous,
    MeshOccurrenceFailureMode Missing,
    MeshOccurrenceFailureMode Unavailable,
    MeshOccurrenceFailureMode Malformed,
    MeshOccurrenceFailureMode Unsupported)
{
    /// <summary>Pose and skin binding need geometry for every present part.</summary>
    public static MeshOccurrenceHandling RequiredGeometry { get; } = new(
        MeshOccurrenceFailureMode.Fatal,
        MeshOccurrenceFailureMode.Null,
        MeshOccurrenceFailureMode.Fatal,
        MeshOccurrenceFailureMode.Fatal,
        MeshOccurrenceFailureMode.Fatal);

    /// <summary>Preview keeps a missing part but reports why it is unrenderable.</summary>
    public static MeshOccurrenceHandling PreviewPart { get; } = new(
        MeshOccurrenceFailureMode.Fatal,
        MeshOccurrenceFailureMode.Report,
        MeshOccurrenceFailureMode.Report,
        MeshOccurrenceFailureMode.Report,
        MeshOccurrenceFailureMode.Fatal);

    /// <summary>CLI commands report a skipped part and retain a partial result.</summary>
    public static MeshOccurrenceHandling CommandPart { get; } = new(
        MeshOccurrenceFailureMode.Fatal,
        MeshOccurrenceFailureMode.Null,
        MeshOccurrenceFailureMode.Report,
        MeshOccurrenceFailureMode.Report,
        MeshOccurrenceFailureMode.Report);

    internal MeshOccurrenceFailureMode ModeFor(MeshOccurrenceFailureKind kind) =>
        kind switch
        {
            MeshOccurrenceFailureKind.Ambiguous => Ambiguous,
            MeshOccurrenceFailureKind.Missing => Missing,
            MeshOccurrenceFailureKind.Unavailable => Unavailable,
            MeshOccurrenceFailureKind.Malformed => Malformed,
            MeshOccurrenceFailureKind.Unsupported => Unsupported,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
}

public static class MeshOccurrencePolicy
{
    public static MeshOccurrenceFailure? Apply(
        MeshOccurrenceReadResult result,
        MeshOccurrenceHandling handling,
        Action<string>? report = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Apply(result.Failure, handling, report);
    }

    public static MeshOccurrenceFailure? Apply(
        MeshSkinShapeReadResult result,
        MeshOccurrenceHandling handling,
        Action<string>? report = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Apply(result.Failure, handling, report);
    }

    private static MeshOccurrenceFailure? Apply(
        MeshOccurrenceFailure? failure,
        MeshOccurrenceHandling handling,
        Action<string>? report)
    {
        ArgumentNullException.ThrowIfNull(handling);
        if (failure is null)
        {
            return null;
        }

        switch (handling.ModeFor(failure.Kind))
        {
            case MeshOccurrenceFailureMode.Fatal:
                throw failure.Kind == MeshOccurrenceFailureKind.Ambiguous
                    ? new AmbiguousBodyException(failure.Message)
                    : new InvalidDataException(failure.Message);
            case MeshOccurrenceFailureMode.Report:
                report?.Invoke(failure.Message);
                break;
        }

        return failure;
    }
}

/// <summary>
/// One accepted mesh occurrence read. <see cref="Entry"/> is the exact row
/// whose body produced <see cref="Geometry"/> and <see cref="Surface"/>; a
/// caller must not substitute a second hash lookup. Surface projection can be
/// absent while the indexed geometry remains usable.
/// </summary>
public sealed record MeshOccurrenceReadResult(
    ulong NameHash,
    MeshOccurrenceReadKind Kind,
    BodyOccurrenceResolution Resolution,
    AssetEntry? Entry,
    MeshGeometry? Geometry,
    MeshSurface? Surface,
    bool SurfaceUnavailable,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<string> Errors)
{
    public bool IsResolved => Kind == MeshOccurrenceReadKind.Resolved;

    public MeshOccurrenceFailure? Failure =>
        MeshOccurrenceFailure.Describe(NameHash, Kind, Diagnostics, Errors);
}

public sealed record MeshSkinShapeReadResult(
    ulong NameHash,
    MeshOccurrenceReadKind Kind,
    BodyOccurrenceResolution Resolution,
    AssetEntry? Entry,
    MeshSkinShape? Shape,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<string> Errors)
{
    public bool IsResolved => Kind == MeshOccurrenceReadKind.Resolved;

    public MeshOccurrenceFailure? Failure =>
        MeshOccurrenceFailure.Describe(NameHash, Kind, Diagnostics, Errors);
}

/// <summary>
/// Reads an accepted mesh occurrence once for skin projection, indexed geometry
/// or a counted skin shape. Body resolution, accepted-row ordering and the
/// stored projection contract stay shared; operation policy remains at the
/// caller (missing or unsupported geometry may be an error for pose and a null
/// for preview).
/// </summary>
public static class MeshOccurrenceReader
{
    public static MeshOccurrenceReadResult ReadProjection(
        MeshBodyResolver bodies,
        ulong nameHash,
        CancellationToken cancellationToken = default) =>
        ReadProjection(bodies, nameHash, projection: null, cancellationToken);

    /// <summary>
    /// Reads one accepted occurrence with an optional projection policy. A
    /// caller-supplied projection must satisfy the same contract as
    /// <see cref="MeshDecoder.ReadSkinProjection"/>: indexed geometry first,
    /// optional surface second, and a typed unsupported error for a body that
    /// cannot be projected.
    /// </summary>
    public static MeshOccurrenceReadResult ReadProjection(
        MeshBodyResolver bodies,
        ulong nameHash,
        Func<AssetEntry, CancellationToken, MeshProjection>? projection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        cancellationToken.ThrowIfCancellationRequested();
        BodyOccurrenceResolution resolution = bodies.Resolve(nameHash, cancellationToken);
        MeshOccurrenceReadResult? unresolved = Unresolved(nameHash, resolution);
        if (unresolved is not null)
        {
            return unresolved;
        }

        List<string> errors = new();
        foreach (AssetEntry row in RowsForRead(resolution))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!row.BodyAvailable)
            {
                errors.Add(
                    $"{row.ArchivePath}@{row.Row.BodyOffset}: "
                    + $"{row.BodyError ?? "the body is unavailable."}");
                continue;
            }

            try
            {
                RequireCurrent(row);
                MeshProjection projected;
                if (projection is null)
                {
                    using FileStream stream = OpenRead(row.BodyArchivePath);
                    projected = MeshDecoder.ReadSkinProjection(
                        stream, row.BodyArchivePath, row.Row, cancellationToken);
                }
                else
                {
                    projected = projection(row, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                RequireCurrent(row);
                return Resolved(
                    nameHash,
                    resolution,
                    row,
                    projected.Geometry,
                    projected.Surface,
                    projected.Surface is null,
                    errors);
            }
            catch (NotSupportedException ex)
            {
                errors.Add(DescribeError(row, ex));
                return new MeshOccurrenceReadResult(
                    nameHash,
                    MeshOccurrenceReadKind.Unsupported,
                    resolution,
                    row,
                    null,
                    null,
                    false,
                    resolution.Diagnostics,
                    errors);
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                errors.Add(DescribeError(row, ex));
            }
        }

        return new MeshOccurrenceReadResult(
            nameHash,
            MeshOccurrenceReadKind.Unreadable,
            resolution,
            null,
            null,
            null,
            false,
            resolution.Diagnostics,
            errors);
    }

    internal static MeshOccurrenceReadResult ReadGeometry(
        MeshBodyResolver bodies,
        ulong nameHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        cancellationToken.ThrowIfCancellationRequested();
        BodyOccurrenceResolution resolution = bodies.Resolve(nameHash, cancellationToken);
        MeshOccurrenceReadResult? unresolved = Unresolved(nameHash, resolution);
        if (unresolved is not null)
        {
            return unresolved;
        }

        List<string> errors = new();
        bool unsupported = false;
        foreach (AssetEntry row in RowsForRead(resolution))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!row.BodyAvailable)
            {
                errors.Add(
                    $"{row.ArchivePath}@{row.Row.BodyOffset}: "
                    + $"{row.BodyError ?? "the body is unavailable."}");
                continue;
            }

            try
            {
                RequireCurrent(row);
                using FileStream stream = OpenRead(row.BodyArchivePath);
                MeshData data = MeshDecoder.Read(
                    stream, row.BodyArchivePath, row.Row, cancellationToken);
                MeshGeometry geometry = data.Streams.Count == 0
                    ? new MeshGeometry([], [], Vector3.Zero, Vector3.Zero)
                    : data.ToGeometry(cancellationToken);
                RequireCurrent(row);
                return Resolved(
                    nameHash, resolution, row, geometry, null, false, errors);
            }
            catch (NotSupportedException ex)
            {
                unsupported = true;
                errors.Add(DescribeError(row, ex));
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                errors.Add(DescribeError(row, ex));
            }
        }

        return new MeshOccurrenceReadResult(
            nameHash,
            unsupported ? MeshOccurrenceReadKind.Unsupported : MeshOccurrenceReadKind.Unreadable,
            resolution,
            null,
            null,
            null,
            false,
            resolution.Diagnostics,
            errors);
    }

    public static MeshSkinShapeReadResult ReadSkinShape(
        MeshBodyResolver bodies,
        ulong nameHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        cancellationToken.ThrowIfCancellationRequested();
        BodyOccurrenceResolution resolution = bodies.Resolve(nameHash, cancellationToken);
        if (resolution.Kind == BodyOccurrenceKind.Ambiguous)
        {
            return new MeshSkinShapeReadResult(
                nameHash,
                MeshOccurrenceReadKind.Ambiguous,
                resolution,
                null,
                null,
                resolution.Diagnostics,
                resolution.Diagnostics);
        }

        if (!resolution.IsResolved)
        {
            return new MeshSkinShapeReadResult(
                nameHash,
                resolution.Kind == BodyOccurrenceKind.Missing
                    ? MeshOccurrenceReadKind.Missing
                    : MeshOccurrenceReadKind.Unavailable,
                resolution,
                null,
                null,
                resolution.Diagnostics,
                resolution.Diagnostics);
        }

        List<string> errors = new();
        foreach (AssetEntry row in RowsForRead(resolution))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!row.BodyAvailable)
            {
                errors.Add(
                    $"{row.ArchivePath}@{row.Row.BodyOffset}: "
                    + $"{row.BodyError ?? "the body is unavailable."}");
                continue;
            }

            try
            {
                RequireCurrent(row);
                using FileStream stream = OpenRead(row.BodyArchivePath);
                MeshData data = MeshDecoder.Read(
                    stream, row.BodyArchivePath, row.Row, cancellationToken);
                MeshSkinShape shape = data.ToSkinShape();
                RequireCurrent(row);
                return new MeshSkinShapeReadResult(
                    nameHash,
                    MeshOccurrenceReadKind.Resolved,
                    resolution,
                    row,
                    shape,
                    WithReadDiagnostics(resolution, errors),
                    Array.Empty<string>());
            }
            catch (NotSupportedException ex)
            {
                errors.Add(DescribeError(row, ex));
                return new MeshSkinShapeReadResult(
                    nameHash,
                    MeshOccurrenceReadKind.Unsupported,
                    resolution,
                    row,
                    null,
                    resolution.Diagnostics,
                    errors);
            }
            catch (Exception ex) when (IsDataError(ex))
            {
                errors.Add(DescribeError(row, ex));
            }
        }

        return new MeshSkinShapeReadResult(
            nameHash,
            MeshOccurrenceReadKind.Unreadable,
            resolution,
            null,
            null,
            resolution.Diagnostics,
            errors);
    }

    private static MeshOccurrenceReadResult? Unresolved(
        ulong nameHash,
        BodyOccurrenceResolution resolution)
    {
        if (resolution.Kind == BodyOccurrenceKind.Ambiguous)
        {
            return new MeshOccurrenceReadResult(
                nameHash,
                MeshOccurrenceReadKind.Ambiguous,
                resolution,
                null,
                null,
                null,
                false,
                resolution.Diagnostics,
                resolution.Diagnostics);
        }

        if (resolution.IsResolved)
        {
            return null;
        }

        return new MeshOccurrenceReadResult(
            nameHash,
            resolution.Kind == BodyOccurrenceKind.Missing
                ? MeshOccurrenceReadKind.Missing
                : MeshOccurrenceReadKind.Unavailable,
            resolution,
            null,
            null,
            null,
            false,
            resolution.Diagnostics,
            resolution.Diagnostics);
    }

    private static MeshOccurrenceReadResult Resolved(
        ulong nameHash,
        BodyOccurrenceResolution resolution,
        AssetEntry row,
        MeshGeometry geometry,
        MeshSurface? surface,
        bool surfaceUnavailable,
        List<string> previousErrors) =>
        new(
            nameHash,
            MeshOccurrenceReadKind.Resolved,
            resolution,
            row,
            geometry,
            surface,
            surfaceUnavailable,
            WithReadDiagnostics(resolution, previousErrors),
            Array.Empty<string>());

    private static IReadOnlyList<string> WithReadDiagnostics(
        BodyOccurrenceResolution resolution, List<string> previousErrors) =>
        previousErrors.Count == 0
            ? resolution.Diagnostics
            : [.. resolution.Diagnostics, .. previousErrors];

    private static IEnumerable<AssetEntry> RowsForRead(
        BodyOccurrenceResolution resolution)
    {
        List<AssetEntry> rows = new();
        if (resolution.RepresentativeRow is { } selected)
        {
            rows.Add(selected);
        }

        foreach (AssetEntry row in resolution.AcceptedRows)
        {
            if (!rows.Any(existing => ReferenceEquals(existing, row)))
            {
                rows.Add(row);
            }
        }

        if (rows.Count == 0 && resolution.Representative is { } occurrence)
        {
            rows.AddRange(occurrence.Rows);
        }

        return rows;
    }

    private static string DescribeError(AssetEntry row, Exception ex) =>
        $"{row.ArchivePath}@{row.Row.BodyOffset}: {ex.Message}";

    private static void RequireCurrent(AssetEntry row)
    {
        if (row.Revision is { } revision && !revision.Matches(row.BodyArchivePath))
        {
            throw new InvalidDataException("mesh source changed since cataloging.");
        }
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    private static bool IsDataError(Exception ex) =>
        ex is InvalidDataException
            or IOException
            or UnauthorizedAccessException;
}
