// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Assets;

// Body identity: normalized full path and byte offset, compared ordinally. It is an I/O
// grouping key, not object identity; links and other aliases are not resolved.
public readonly struct BodyKey : IEquatable<BodyKey>
{
    private readonly string? _fullPath;

    private BodyKey(string fullPath, long offset)
    {
        _fullPath = fullPath;
        Offset = offset;
    }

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

            // Lexical normalization only; links and aliases are not resolved.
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

    // Ordinal: case-only path variants are distinct physical sources.
    public static IEqualityComparer<BodyKey> PhysicalComparer { get; } =
        EqualityComparer<BodyKey>.Default;
}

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

// Callers must not retry in another archive order or treat this as a decode failure.
public sealed class AmbiguousBodyException : Exception
{
    public AmbiguousBodyException(string message)
        : base(message)
    {
    }
}

// Length and last-write time only, not content identity: a same-length replacement that
// preserves the timestamp is undetected.
public readonly record struct SourceRevision(long Length, DateTime LastWriteTimeUtc)
{
    // File.GetLastWriteTimeUtc returns this for a missing path; never a valid revision.
    private static readonly DateTime MissingTimestamp = DateTime.FromFileTimeUtc(0);

    public bool IsUsable => Length >= 0 && HasUsableTimestamp(LastWriteTimeUtc);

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

    // The stat is not atomic with any read.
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
