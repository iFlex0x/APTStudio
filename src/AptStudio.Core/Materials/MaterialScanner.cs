// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using Microsoft.Win32.SafeHandles;

namespace AptStudio.Core.Materials;

public sealed record MaterialHit(
    long Offset,
    ulong NameHash,
    ulong LinkHash,
    ulong ClassHash,
    uint TotalSize);

public static class MaterialScanner
{
    // 2: header extents are 64-bit; parser-version-1 caches can contain hit
    // sizes produced by the wrapped 32-bit expression.
    public const uint ParserVersion = 2;

    private const int ChunkSize = 8 * 1024 * 1024;
    private const int Overlap = 7;

    // Measured on 2026-12-01 across 314 installed DPC archives: 235,418 total
    // hits and a maximum of 58,848 per archive. 131,072 keeps 2.23x headroom
    // and bounds the hit list plus its cache envelope. This is a resource
    // policy, not a format limit. MaterialCache applies the same per-family
    // count limit before allocating a cached row list.
    internal const int MaxHits = 131_072;
    private static readonly byte[] Magic = [0xFF, 0xD4, 0xC1, 0xCF, 0xF1, 0xB7, 0x0B, 0x31];
    private static readonly byte[] AnimMagic = [0x65, 0x78, 0x79, 0xB6, 0xCB, 0x11, 0xBB, 0x41];

    public static IReadOnlyList<MaterialHit> Scan(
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
            return Array.Empty<MaterialHit>();
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkSize + Overlap);
        List<MaterialHit> hits = new();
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
                    handle, length, archivePath, buffer, size, Magic,
                    baseOffset, cancellationToken, hits);
                Collect(
                    handle, length, archivePath, buffer, size, AnimMagic,
                    baseOffset, cancellationToken, hits);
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
        byte[] magic,
        long baseOffset,
        CancellationToken cancellationToken,
        List<MaterialHit> hits)
    {
        int limit = size;
        int start = 0;
        Span<byte> header = stackalloc byte[MaterialHead.HeaderSize];
        while (start < limit)
        {
            // A dense archive can otherwise spend an unbounded time here after
            // the chunk-level check has already passed.
            cancellationToken.ThrowIfCancellationRequested();
            int found = buffer.AsSpan(start, limit - start).IndexOf(magic);
            if (found < 0)
            {
                return;
            }

            int at = start + found;
            long offset = baseOffset + at;
            if (RandomAccess.Read(handle, header, offset) == header.Length)
            {
                MaterialHead? head = null;
                try
                {
                    head = MaterialHead.Parse(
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
                            $"{Path.GetFileName(archivePath)}: material scan exceeded "
                            + $"{MaxHits} hits at 0x{offset:X}.");
                    }

                    hits.Add(new MaterialHit(
                        offset,
                        head.NameHash,
                        head.LinkHash,
                        head.ClassHash,
                        (uint)head.TotalSize));
                }
            }

            start = at + 1;
        }
    }
}
