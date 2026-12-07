// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Assets;

/// <summary>
/// Physical body identity used to group logical rows: a normalized full file
/// path and the body byte offset. Paths compare ordinally. This is an I/O
/// grouping key, not object identity; it does not resolve links, junctions,
/// 8.3 names or other aliases.
/// </summary>
public readonly struct BodyKey : IEquatable<BodyKey>
{
    private readonly string? _fullPath;

    private BodyKey(string fullPath, long offset)
    {
        _fullPath = fullPath;
        Offset = offset;
    }

    /// <summary>
    /// The first observed spelling after <see cref="Path.GetFullPath(string)"/>.
    /// Empty for <c>default</c>, which is not a valid key.
    /// </summary>
    public string FullPath => _fullPath ?? string.Empty;

    public long Offset { get; }

    public static bool TryCreate(
        string? bodyPath,
        long offset,
        out BodyKey key,
        out string? error)
    {
        key = default;
        if (string.IsNullOrEmpty(bodyPath))
        {
            error = "Body path is empty.";
            return false;
        }

        if (offset < 0)
        {
            error = $"Body offset {offset} is negative.";
            return false;
        }

        try
        {
            if (!Path.IsPathFullyQualified(bodyPath))
            {
                error = $"Body path '{bodyPath}' is not fully qualified.";
                return false;
            }

            // Lexical normalization only: collapses '.'/'..' segments and
            // separator spellings. It does not resolve links or aliases.
            key = new BodyKey(Path.GetFullPath(bodyPath), offset);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Body path '{bodyPath}' is invalid: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Creates the physical key for a catalog row. The body path is the source
    /// that owns the bytes, not the metadata archive that references it.
    /// </summary>
    public static bool TryCreate(
        AssetEntry entry,
        out BodyKey key,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return TryCreate(entry.BodyArchivePath, entry.Row.BodyOffset, out key, out error);
    }

    public bool Equals(BodyKey other) =>
        Offset == other.Offset &&
        StringComparer.Ordinal.Equals(FullPath, other.FullPath);

    public override bool Equals(object? obj) => obj is BodyKey other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(StringComparer.Ordinal.GetHashCode(FullPath), Offset);

    public static bool operator ==(BodyKey left, BodyKey right) => left.Equals(right);

    public static bool operator !=(BodyKey left, BodyKey right) => !left.Equals(right);

    /// <summary>
    /// Named physical I/O grouping rule. It is the same ordinal path/offset
    /// policy as the default equality: case-only path variants are distinct
    /// physical sources and must not share one open stream or representative.
    /// Lexical spellings that <see cref="Path.GetFullPath(string)"/> normalizes
    /// to the same string remain equal.
    /// </summary>
    public static IEqualityComparer<BodyKey> PhysicalComparer { get; } =
        EqualityComparer<BodyKey>.Default;
}

/// <summary>
/// One body-source classification rule. The comparison is ordinal: case-only
/// path variants are distinct physical sources, matching
/// <see cref="BodyKey.PhysicalComparer"/>, not aliases.
/// </summary>
public static class BodyPaths
{
    public static bool IsExternalBody(string archivePath, string bodyArchivePath) =>
        !string.IsNullOrEmpty(archivePath)
        && !string.IsNullOrEmpty(bodyArchivePath)
        && !SamePath(archivePath, bodyArchivePath);

    public static bool SamePath(string left, string right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
        {
            return string.Equals(left, right, StringComparison.Ordinal);
        }

        try
        {
            return Path.GetFullPath(left).Equals(
                Path.GetFullPath(right), StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException)
        {
            return left.Equals(right, StringComparison.Ordinal);
        }
    }
}

/// <summary>
/// A named operation could not choose between physically distinct bodies that
/// share a logical hash. The message lists the candidates. Callers must not
/// retry with another archive ordering or treat this as a decode failure.
/// </summary>
public sealed class AmbiguousBodyException : Exception
{
    public AmbiguousBodyException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Weak body change detector captured from an open stream: byte length and
/// last-write time. It is not content identity. A same-length replacement that
/// also preserves the timestamp is undetected; a metadata-only touch is
/// reported as a change.
/// </summary>
public readonly record struct SourceRevision(long Length, DateTime LastWriteTimeUtc)
{
    // File.GetLastWriteTimeUtc returns this value when the path is missing or
    // cannot be statted. It is never a valid captured revision.
    private static readonly DateTime MissingTimestamp = DateTime.FromFileTimeUtc(0);

    /// <summary>
    /// True when this value is a real captured revision: non-negative length and a timestamp
    /// that is neither <see cref="DateTime.MinValue"/> nor the missing-path sentinel.
    /// </summary>
    public bool IsUsable => Length >= 0 && HasUsableTimestamp(LastWriteTimeUtc);

    /// <summary>
    /// Creates a revision from an already validated length and timestamp.
    /// </summary>
    /// <remarks>
    /// Used by callers that have just statted the source themselves, such as the
    /// texture cache header validation. The same sentinel rules as
    /// <see cref="TryCapture"/> apply.
    /// </remarks>
    public static bool TryCreate(
        long length,
        DateTime lastWriteTimeUtc,
        out SourceRevision revision)
    {
        revision = default;
        if (length < 0 || !HasUsableTimestamp(lastWriteTimeUtc))
        {
            return false;
        }

        revision = new SourceRevision(length, lastWriteTimeUtc);
        return true;
    }

    /// <summary>
    /// Captures a weak change detector from an opened stream and the last-write
    /// time of its source path.
    /// </summary>
    /// <param name="stream">
    /// The opened body stream. Only its current length is captured.
    /// </param>
    /// <param name="path">
    /// Stable, fully qualified path that identifies the same file as
    /// <paramref name="stream"/>. The path is statted independently and is not
    /// validated against the stream.
    /// </param>
    /// <param name="revision">
    /// The captured revision on success; <c>default</c> on failure. Callers must
    /// not use this value when the method returns <c>false</c>.
    /// </param>
    /// <returns>
    /// <c>true</c> when a usable length and timestamp were captured; otherwise
    /// <c>false</c> for IO/access/invalid path or the missing timestamp
    /// sentinel.
    /// </returns>
    public static bool TryCapture(FileStream stream, string path, out SourceRevision revision)
    {
        ArgumentNullException.ThrowIfNull(stream);

        revision = default;
        try
        {
            long length = stream.Length;
            DateTime lastWriteTimeUtc = File.GetLastWriteTimeUtc(path);
            if (!HasUsableTimestamp(lastWriteTimeUtc))
            {
                return false;
            }

            revision = new SourceRevision(length, lastWriteTimeUtc);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Re-stats <paramref name="path"/> and returns <c>true</c> when its current
    /// length and last-write time still match this revision.
    /// </summary>
    /// <param name="path">
    /// Stable, fully qualified path to the same source that was opened when the
    /// revision was captured. Missing or invalid paths, and a captured sentinel
    /// timestamp, return <c>false</c>.
    /// </param>
    /// <remarks>
    /// The stat is by path and is not atomic with any read of the source. This is
    /// a weak change detector, not content identity; callers that need
    /// consistent bytes must add their own checks or use an immutable snapshot.
    /// </remarks>
    public bool Matches(string path)
    {
        if (!HasUsableTimestamp(LastWriteTimeUtc) || string.IsNullOrEmpty(path))
        {
            return false;
        }

        try
        {
            FileInfo info = new(path);
            if (!info.Exists)
            {
                return false;
            }

            return info.Length == Length && info.LastWriteTimeUtc == LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool HasUsableTimestamp(DateTime value) =>
        value != DateTime.MinValue && value != MissingTimestamp;
}
