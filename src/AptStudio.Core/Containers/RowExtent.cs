// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Containers;

/// <summary>
/// Bounds a resource read by both the DPC row extent and the physical stream.
/// The row is the complete body span starting at <see cref="DpcEntry.BodyOffset"/>;
/// callers pass the number of bytes they are about to read or allocate.
/// </summary>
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

    /// <summary>
    /// True when the row's declared span starts and ends inside the stream.
    /// Subtraction avoids the offset + size overflow a hostile row can trigger;
    /// the negative-offset test keeps that subtraction safe for a negative
    /// <see cref="DpcEntry.BodyOffset"/> as well.
    /// </summary>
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
