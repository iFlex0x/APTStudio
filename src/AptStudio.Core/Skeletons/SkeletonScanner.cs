// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using Microsoft.Win32.SafeHandles;

namespace AptStudio.Core.Skeletons;

public sealed record SkeletonHit(
    long Offset,
    ulong NameHash,
    ulong LinkHash,
    uint BodySize,
    uint StoredSize,
    uint LinkSize,
    ushort Version,
    uint TotalSize);

public static class SkeletonScanner
{
    public const uint ParserVersion = 1;

    private const int ChunkSize = 8 * 1024 * 1024;
    private const int Overlap = 7;

    // Measured on 2026-12-01 across 314 installed DPC archives: 1,678 total
    // hits and a maximum of 353 per archive. 131,072 keeps 371x headroom and
    // bounds the hit list plus its cache envelope. This is a resource policy,
    // not a format limit. SkeletonCache applies the same per-family count limit
    // before allocating a cached row list.
    internal const int MaxHits = 131_072;
    private static readonly byte[] Magic =
        [0xAC, 0x51, 0x66, 0xBA, 0x8C, 0x96, 0x9F, 0xE7];

    public static IReadOnlyList<SkeletonHit> Scan(
        string archivePath, CancellationToken cancellationToken = default)
    {
        using SafeFileHandle handle = File.OpenHandle(
            archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long length = RandomAccess.GetLength(handle);
        Span<byte> kind = stackalloc byte[1];
        if (length < 0x101
            || RandomAccess.Read(handle, kind, 0x100) != 1
            || kind[0] == 2)
        {
            return Array.Empty<SkeletonHit>();
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkSize + Overlap);
        List<SkeletonHit> hits = new();
        long position = 0;
        int carried = 0;
        try
        {
            while (position < length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = RandomAccess.Read(
                    handle, buffer.AsSpan(carried, ChunkSize), position);
                if (read <= 0)
                {
                    break;
                }

                int size = carried + read;
                long baseOffset = position - carried;
                Collect(
                    handle, length, archivePath, buffer, size, baseOffset,
                    cancellationToken, hits);
                position += read;
                carried = Math.Min(Overlap, size);
                buffer.AsSpan(size - carried, carried).CopyTo(buffer);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        hits.Sort((left, right) => left.Offset.CompareTo(right.Offset));
        return hits;
    }

    private static void Collect(
        SafeFileHandle handle,
        long length,
        string archivePath,
        byte[] buffer,
        int size,
        long baseOffset,
        CancellationToken cancellationToken,
        List<SkeletonHit> hits)
    {
        int start = 0;
        Span<byte> header = stackalloc byte[SkeletonHead.HeaderSize];
        while (start < size)
        {
            // Cancel inside a dense chunk, not only between 8 MiB reads.
            cancellationToken.ThrowIfCancellationRequested();
            int found = buffer.AsSpan(start, size - start).IndexOf(Magic);
            if (found < 0)
            {
                return;
            }

            int at = start + found;
            long offset = baseOffset + at;
            if (RandomAccess.Read(handle, header, offset) == header.Length)
            {
                SkeletonHead? head = null;
                try
                {
                    head = SkeletonHead.Parse(
                        header, $"{Path.GetFileName(archivePath)} 0x{offset:X}");
                }
                catch (InvalidDataException)
                {
                }

                if (head is not null && offset >= 0 && offset <= length
                    && head.TotalSize <= length - offset
                    && head.TotalSize <= uint.MaxValue)
                {
                    if (hits.Count >= MaxHits)
                    {
                        throw new InvalidDataException(
                            $"{Path.GetFileName(archivePath)}: skeleton scan exceeded "
                            + $"{MaxHits} hits at 0x{offset:X}.");
                    }

                    hits.Add(new SkeletonHit(
                        offset,
                        head.NameHash,
                        head.LinkHash,
                        head.BodySize,
                        head.StoredSize,
                        head.LinkSize,
                        head.Version,
                        (uint)head.TotalSize));
                }
            }

            start = at + 1;
        }
    }
}
