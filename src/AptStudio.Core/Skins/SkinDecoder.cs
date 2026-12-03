// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;

namespace AptStudio.Core.Skins;

public static class SkinDecoder
{
    public static SkinData Read(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        Func<ulong, int?> vertexCount)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);
        if (row.ClassHash != SkinHead.SkinClass)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}: class is not Skin_Z.");
        }

        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        RowExtent.Check(stream, source, row, SkinHead.HeaderSize);
        byte[] header = BodyRead.ReadExactlyAt(stream, row.BodyOffset, SkinHead.HeaderSize, source);
        SkinHead head = SkinHead.Parse(header, source);
        if (head.NameHash != row.NameHash)
        {
            throw new InvalidDataException(
                $"{source}: body name 0x{head.NameHash:X16} != row name 0x{row.NameHash:X16}.");
        }

        if (head.BodySize > ResourceLimits.SkinBodyBytes)
        {
            throw new InvalidDataException(
                $"{source}: skin body {head.BodySize} exceeds the measured "
                + $"{ResourceLimits.SkinBodyBytes}-byte cap.");
        }

        RowExtent.Check(stream, source, row, head.TotalSize);
        if (head.StoredSize < 8)
        {
            throw new InvalidDataException(
                $"{source}: stored size {head.StoredSize} is below the 8-byte LZ4 frame.");
        }

        long payloadAt = row.BodyOffset + head.PayloadOffset;
        byte[] frame = BodyRead.ReadExactlyAt(stream, payloadAt, 8, source);
        uint unpacked = BinaryPrimitives.ReadUInt32LittleEndian(frame);
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
        if (unpacked != head.BodySize || stored != head.StoredSize)
        {
            throw new InvalidDataException(
                $"{source}: LZ4 prefix {unpacked}/{stored} != header {head.BodySize}/{head.StoredSize}.");
        }

        if (unpacked > int.MaxValue || stored > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{source}: body sizes {unpacked}/{stored} are too large.");
        }

        byte[] body = BodyRead.ReadLz4Frame(stream, payloadAt, unpacked, stored, source);
        return SkinData.Parse(head, body, source, vertexCount);
    }
}
