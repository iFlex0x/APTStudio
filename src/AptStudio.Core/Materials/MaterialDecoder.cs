// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.IO;

namespace AptStudio.Core.Materials;

public static class MaterialDecoder
{
    public static MaterialData Read(Stream stream, MaterialEntry entry)
    {
        RequireCurrent(entry);
        MaterialData data = Read(stream, entry.ArchivePath, entry.Hit);
        RequireCurrent(entry);
        return data;
    }

    public static void RequireCurrent(MaterialEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Revision is { IsUsable: true } revision && !revision.Matches(entry.ArchivePath))
        {
            throw new InvalidDataException(
                $"material 0x{entry.NameHash:X16} changed since cataloging.");
        }
    }

    public static MaterialData Read(Stream stream, string archivePath, MaterialHit hit)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(hit);
        string source = $"{Path.GetFileName(archivePath)} 0x{hit.NameHash:X16}";
        if (!stream.CanSeek)
        {
            throw new InvalidDataException(
                $"{source}: stream is not seekable; cannot validate the hit extent.");
        }

        long streamLength = stream.Length;
        if (hit.Offset < 0 || hit.TotalSize < MaterialHead.HeaderSize
            || hit.Offset > streamLength || hit.TotalSize > streamLength - hit.Offset)
        {
            throw new InvalidDataException(
                $"{source}: hit extent {hit.TotalSize} at {hit.Offset} is outside "
                + $"the {streamLength}-byte stream.");
        }

        byte[] header = BodyRead.ReadExactlyAt(stream, hit.Offset, MaterialHead.HeaderSize, source);
        MaterialHead head = MaterialHead.Parse(header, source);
        if (head.NameHash != hit.NameHash)
        {
            throw new InvalidDataException(
                $"{source}: body name 0x{head.NameHash:X16} != scan name 0x{hit.NameHash:X16}.");
        }

        if (head.ClassHash != hit.ClassHash)
        {
            throw new InvalidDataException(
                $"{source}: body class 0x{head.ClassHash:X16} != scan class 0x{hit.ClassHash:X16}.");
        }

        if (head.Storage == MaterialStorage.Raw && head.UnpackedSize > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{source}: unpacked size {head.UnpackedSize} is too large.");
        }

        if (head.TotalSize != hit.TotalSize)
        {
            throw new InvalidDataException(
                $"{source}: body total {head.TotalSize} does not match scan total "
                + $"{hit.TotalSize}; the declared hit extent is outside the body.");
        }

        ulong signature = 0;
        if (head.InfoSize >= 8)
        {
            byte[] info = BodyRead.ReadExactlyAt(
                stream, hit.Offset + MaterialHead.HeaderSize, 8, source);
            signature = BinaryPrimitives.ReadUInt64LittleEndian(info);
        }

        long payloadAt = hit.Offset + head.PayloadOffset;
        byte[] body;
        if (head.Storage == MaterialStorage.Raw)
        {
            body = BodyRead.ReadExactlyAt(stream, payloadAt, (int)head.UnpackedSize, source);
        }
        else
        {
            byte[] frame = BodyRead.ReadExactlyAt(stream, payloadAt, 8, source);
            uint unpacked = BinaryPrimitives.ReadUInt32LittleEndian(frame);
            uint stored = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
            if (unpacked != head.UnpackedSize || stored != head.StoredSize)
            {
                throw new InvalidDataException(
                    $"{source}: LZ4 prefix {unpacked}/{stored} != header {head.UnpackedSize}/{head.StoredSize}.");
            }

            if (unpacked > int.MaxValue)
            {
                throw new InvalidDataException($"{source}: unpacked size {unpacked} is too large.");
            }

            body = BodyRead.ReadLz4Frame(stream, payloadAt, unpacked, stored, source);
        }

        return MaterialData.Parse(head, body, source, signature);
    }
}
