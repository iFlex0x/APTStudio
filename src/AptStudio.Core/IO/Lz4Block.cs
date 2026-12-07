// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.IO;

/// <summary>
/// Validates the sizes in an LZ4 object's 8-byte frame before a decoder
/// allocates the output buffer. The expansion limit follows from the block
/// format: a match-length extension byte can account for at most 255 output
/// bytes, so an n-byte block cannot expand beyond 255 * n + 64 bytes.
/// </summary>
internal static class Lz4Block
{
    private const int FramePrefixSize = 8;
    private const long MaxExpansion = 255;
    private const int BlockAllowance = 64;

    public static void Validate(uint unpacked, uint stored, string source)
    {
        if (stored < FramePrefixSize)
        {
            throw new InvalidDataException(
                $"{source}: LZ4 stored size {stored} is below the {FramePrefixSize}-byte frame; declared output {unpacked}.");
        }

        long blockSize = stored - FramePrefixSize;
        if (blockSize > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{source}: LZ4 stored size {stored} exceeds the block limit; declared output {unpacked}.");
        }

        long maximum = MaxExpansion * blockSize + BlockAllowance;
        if (unpacked > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{source}: declared LZ4 output {unpacked} exceeds the array limit for {stored} stored bytes (maximum {maximum}).");
        }

        if (unpacked > maximum)
        {
            throw new InvalidDataException(
                $"{source}: declared LZ4 output {unpacked} exceeds the block bound {maximum} for {stored} stored bytes.");
        }
    }
}
