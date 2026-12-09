// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Containers;

internal static class RowExtent
{
    public static void Check(Stream stream, string source, DpcEntry row, long required)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);

        long length = stream.Length;
        if (!FitsPhysical(stream, row))
        {
            throw new InvalidDataException(
                $"{source}: row {row.BodyOffset}+{row.CompressedSize} "
                + $"is outside the {length}-byte stream.");
        }

        if (required < 0 || required > row.CompressedSize)
        {
            throw new InvalidDataException(
                $"{source}: row {row.BodyOffset}+{row.CompressedSize} "
                + $"cannot hold the required {required} bytes.");
        }
    }

    // Subtraction avoids the offset + size overflow a hostile row can trigger;
    // the negative-offset test keeps that subtraction safe.
    internal static bool FitsPhysical(Stream stream, DpcEntry row)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);

        long length = stream.Length;
        return row.BodyOffset >= 0
            && row.BodyOffset <= length
            && row.CompressedSize <= length - row.BodyOffset;
    }
}
