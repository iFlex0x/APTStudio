// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.Security.Cryptography;
using AptStudio.Core.Containers;

namespace AptStudio.Core.Assets;

/// <summary>
/// Exact byte comparison for physical body extents. Row metadata is compared
/// before the bytes, so two rows at different locations are equivalent only
/// when they describe the same object and hold the same stored bytes. This is
/// deliberately stronger than comparing decoded geometry or preview pixels.
/// </summary>
public static class BodyContent
{
    private const int BufferSize = 64 * 1024;

    /// <summary>
    /// True when both rows carry identical semantic metadata and identical
    /// stored bytes. The row offset is a location, not metadata, and is
    /// excluded from the comparison.
    /// </summary>
    public static bool RowsEquivalent(
        AssetEntry left,
        AssetEntry right,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (!RowMetadataEqual(left.Row, right.Row))
        {
            return false;
        }

        return BytesEqual(
            left.BodyArchivePath,
            left.Row.BodyOffset,
            left.Row.CompressedSize,
            right.BodyArchivePath,
            right.Row.BodyOffset,
            right.Row.CompressedSize,
            cancellationToken);
    }

    /// <summary>
    /// Exact equality for several stored body extents: metadata is compared
    /// first, then bounded batches are read in lockstep chunks. The anchor is
    /// reread once per batch, while handle usage is capped independently of
    /// the occurrence count.
    /// </summary>
    internal static bool RowsAllEquivalent(
        IReadOnlyList<AssetEntry> rows,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count <= 1)
        {
            return true;
        }

        AssetEntry first = rows[0];
        for (int index = 1; index < rows.Count; index++)
        {
            if (!RowMetadataEqual(first.Row, rows[index].Row))
            {
                return false;
            }
        }

        long length = first.Row.CompressedSize;
        if (length == 0)
        {
            return true;
        }

        const int maxStreamsPerBatch = 16;
        const int rowsPerBatch = maxStreamsPerBatch - 1;
        string firstPath = Path.GetFullPath(first.BodyArchivePath);
        using FileStream firstStream = OpenRead(firstPath);
        RequireExtent(firstStream, first.Row.BodyOffset, length, firstPath);

        byte[] firstBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        byte[] otherBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            // Keep the anchor open and compare bounded batches of candidates.
            // This preserves exact stored-byte proof without one handle per
            // occurrence on an arbitrary catalog.
            for (int start = 1; start < rows.Count; start += rowsPerBatch)
            {
                int end = Math.Min(rows.Count, start + rowsPerBatch);
                FileStream[] streams = new FileStream[end - start];
                try
                {
                    for (int index = start; index < end; index++)
                    {
                        string path = Path.GetFullPath(rows[index].BodyArchivePath);
                        FileStream stream = OpenRead(path);
                        streams[index - start] = stream;
                        RequireExtent(
                            stream,
                            rows[index].Row.BodyOffset,
                            length,
                            path);
                    }

                    long position = 0;
                    while (position < length)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int take = (int)Math.Min(BufferSize, length - position);
                        ReadExactly(
                            firstStream,
                            first.Row.BodyOffset + position,
                            firstBuffer.AsSpan(0, take));
                        for (int index = start; index < end; index++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            ReadExactly(
                                streams[index - start],
                                rows[index].Row.BodyOffset + position,
                                otherBuffer.AsSpan(0, take));
                            if (!firstBuffer.AsSpan(0, take).SequenceEqual(
                                otherBuffer.AsSpan(0, take)))
                            {
                                return false;
                            }
                        }

                        position += take;
                    }
                }
                finally
                {
                    foreach (FileStream stream in streams)
                    {
                        stream?.Dispose();
                    }
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(firstBuffer);
            ArrayPool<byte>.Shared.Return(otherBuffer);
        }
    }

    /// <summary>
    /// Compares two byte extents without allocating the whole extent. The
    /// streams are opened read-only with shared write access because the game
    /// install remains live. A source that shrinks during the comparison is a
    /// data error, not a difference.
    /// </summary>
    public static bool BytesEqual(
        string leftPath,
        long leftOffset,
        long leftLength,
        string rightPath,
        long rightOffset,
        long rightLength,
        CancellationToken cancellationToken = default)
    {
        if (leftLength < 0 || rightLength < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(leftLength), "Body extents must not be negative.");
        }

        if (leftLength != rightLength)
        {
            return false;
        }

        if (leftLength == 0)
        {
            return true;
        }

        string leftFull = Path.GetFullPath(leftPath);
        string rightFull = Path.GetFullPath(rightPath);
        if (leftOffset == rightOffset
            && StringComparer.Ordinal.Equals(leftFull, rightFull))
        {
            // Same physical key is an identity shortcut, not proof that the
            // extent still exists. Validate it before reporting equality.
            cancellationToken.ThrowIfCancellationRequested();
            using FileStream same = OpenRead(leftFull);
            RequireExtent(same, leftOffset, leftLength, leftFull);
            return true;
        }

        using FileStream left = OpenRead(leftFull);
        using FileStream right = OpenRead(rightFull);
        RequireExtent(left, leftOffset, leftLength, leftFull);
        RequireExtent(right, rightOffset, rightLength, rightFull);

        byte[] leftBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        byte[] rightBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long position = 0;
            while (position < leftLength)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int take = (int)Math.Min(BufferSize, leftLength - position);
                ReadExactly(left, leftOffset + position, leftBuffer.AsSpan(0, take));
                ReadExactly(right, rightOffset + position, rightBuffer.AsSpan(0, take));
                if (!leftBuffer.AsSpan(0, take).SequenceEqual(rightBuffer.AsSpan(0, take)))
                {
                    return false;
                }

                position += take;
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(leftBuffer);
            ArrayPool<byte>.Shared.Return(rightBuffer);
        }
    }

    /// <summary>
    /// SHA-256 of one stored body extent, used to reject unequal candidates
    /// before the exact comparison. A digest match is never accepted as proof
    /// by itself.
    /// </summary>
    public static string ComputeDigest(
        string path,
        long offset,
        long length,
        CancellationToken cancellationToken = default)
    {
        if (length < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        string fullPath = Path.GetFullPath(path);
        using FileStream stream = OpenRead(fullPath);
        RequireExtent(stream, offset, length, fullPath);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long position = 0;
            while (position < length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int take = (int)Math.Min(BufferSize, length - position);
                ReadExactly(stream, offset + position, buffer.AsSpan(0, take));
                hash.AppendData(buffer, 0, take);
                position += take;
            }

            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Compares the catalog metadata that describes a row's object. The sector
    /// offset is a location and is intentionally excluded.
    /// </summary>
    public static bool RowMetadataEqual(DpcEntry left, DpcEntry right) =>
        left.NameHash == right.NameHash
        && left.ClassHash == right.ClassHash
        && left.LinkHash == right.LinkHash
        && left.CompressedSize == right.CompressedSize
        && left.Flags == right.Flags
        && left.DecompressedSize == right.DecompressedSize
        && left.U2 == right.U2
        && left.U3 == right.U3;

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    private static void RequireExtent(
        FileStream stream,
        long offset,
        long length,
        string path)
    {
        if (offset < 0 || offset > stream.Length || length > stream.Length - offset)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(path)}: body extent {offset}+{length} is outside "
                + $"the {stream.Length}-byte source.");
        }
    }

    private static void ReadExactly(FileStream stream, long offset, Span<byte> target)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        int read = 0;
        while (read < target.Length)
        {
            int count = stream.Read(target[read..]);
            if (count == 0)
            {
                throw new InvalidDataException($"short read at {offset}.");
            }

            read += count;
        }
    }
}
