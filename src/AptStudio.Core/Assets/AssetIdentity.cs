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
    /// Ordinal path/offset grouping rule. Case-only path variants are distinct
    /// physical sources.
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
    /// Creates a revision from an already validated length and timestamp; the
    /// same sentinel rules as <see cref="TryCapture"/> apply.
    /// </summary>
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
    /// Captures length and last-write time from an opened stream and its source
    /// path. The path is statted separately and is not validated against the
    /// stream. Returns false for IO/access/invalid-path or sentinel timestamps.
    /// </summary>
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
    /// Re-stats the source path and returns true when its length and last-write
    /// time still match. Missing or invalid paths, and sentinel timestamps,
    /// return false. The stat is not atomic with any read and is not content
    /// identity.
    /// </summary>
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
