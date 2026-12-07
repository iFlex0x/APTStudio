// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;

namespace AptStudio.Core.Animations;

public sealed record AnimationBody(AnimationData Data, byte[] Body);

public static class AnimationDecoder
{
    public static AnimationData Read(Stream stream, string bodyArchivePath, DpcEntry row) =>
        ReadBody(stream, bodyArchivePath, row).Data;

    public static AnimationBody ReadBody(Stream stream, string bodyArchivePath, DpcEntry row)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);
        if (row.ClassHash != AnimationHead.AnimationClass)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}: class is not Animation_Z.");
        }

        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        RowExtent.Check(stream, source, row, AnimationHead.HeaderSize);
        byte[] header = BodyRead.ReadExactlyAt(stream, row.BodyOffset, AnimationHead.HeaderSize, source);
        AnimationHead head = AnimationHead.Parse(header, source);
        if (head.NameHash != row.NameHash)
        {
            throw new InvalidDataException(
                $"{source}: body name 0x{head.NameHash:X16} != row name 0x{row.NameHash:X16}.");
        }

        if (head.BodySize > int.MaxValue)
        {
            throw new InvalidDataException($"{source}: body size {head.BodySize} is too large.");
        }

        if (head.BodySize > ResourceLimits.AnimationBodyBytes)
        {
            throw new InvalidDataException(
                $"{source}: animation body {head.BodySize} exceeds the measured "
                + $"{ResourceLimits.AnimationBodyBytes}-byte cap.");
        }

        RowExtent.Check(stream, source, row, head.TotalSize);
        long payloadAt = row.BodyOffset + head.PayloadOffset;
        if (head.LinkSize > int.MaxValue)
        {
            throw new InvalidDataException($"{source}: link block {head.LinkSize} is too large.");
        }

        if (head.LinkSize > ResourceLimits.AnimationLinkBytes)
        {
            throw new InvalidDataException(
                $"{source}: animation link block {head.LinkSize} exceeds the measured "
                + $"{ResourceLimits.AnimationLinkBytes}-byte cap.");
        }

        byte[] body;
        if (head.Storage == AnimationStorage.Lz4)
        {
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
                throw new InvalidDataException($"{source}: body sizes {unpacked}/{stored} are too large.");
            }

            body = BodyRead.ReadLz4Frame(stream, payloadAt, unpacked, stored, source);
        }
        else
        {
            body = BodyRead.ReadExactlyAt(stream, payloadAt, (int)head.BodySize, source);
        }

        byte[] link = BodyRead.ReadExactlyAt(
            stream, row.BodyOffset + AnimationHead.HeaderSize, (int)head.LinkSize, source);
        return new AnimationBody(AnimationData.Parse(head, body, link, source), body);
    }
}
