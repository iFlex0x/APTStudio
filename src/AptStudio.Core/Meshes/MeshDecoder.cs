// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;

namespace AptStudio.Core.Meshes;

public static class MeshDecoder
{
    private const int LinkPrefixSize = 16;
    private const uint MaterialMarker = 8;

    // 2026-12-03: 42,470 local mesh rows at 37,815 archive-qualified bodies;
    // 37,516 raw offsets globally, because sector offsets repeat between
    // files. Counts 2..64. The count includes the leading name. 64 is the
    // measured maximum, not a proven format limit.
    private const uint MaxMaterialNames = 64;

    public static MeshData Read(Stream stream, string bodyArchivePath, DpcEntry row)
    {
        return ReadCore(stream, bodyArchivePath, row);
    }

    public static MeshSurface ReadSurface(Stream stream, string bodyArchivePath, DpcEntry row)
    {
        MeshData data = ReadCore(stream, bodyArchivePath, row);
        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        return data.ToSurface(ReadMaterialNames(stream, row, data.Head, source));
    }

    private static MeshData ReadCore(Stream stream, string bodyArchivePath, DpcEntry row)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);
        if (row.ClassHash != MeshHead.ClassHash)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}: class is not Mesh_Z.");
        }

        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        byte[] header = BodyRead.ReadExactlyAt(stream, row.BodyOffset, MeshHead.HeaderSize, source);
        MeshHead head = MeshHead.Parse(header, source);
        if (head.NameHash != row.NameHash)
        {
            throw new InvalidDataException(
                $"{source}: body name 0x{head.NameHash:X16} != row name 0x{row.NameHash:X16}.");
        }

        if (head.BodySize > int.MaxValue)
        {
            throw new InvalidDataException($"{source}: body size {head.BodySize} is too large.");
        }

        if (head.BodySize > ResourceLimits.MeshBodyBytes)
        {
            throw new InvalidDataException(
                $"{source}: mesh body {head.BodySize} exceeds the measured "
                + $"{ResourceLimits.MeshBodyBytes}-byte cap.");
        }

        long rowEnd = row.BodyOffset + row.CompressedSize;
        long payloadEnd = row.BodyOffset + head.PayloadEnd;
        if (payloadEnd != rowEnd)
        {
            throw new InvalidDataException(
                $"{source}: payload ends at {payloadEnd}, row ends at {rowEnd}.");
        }

        byte[] payload;
        if (head.Storage == MeshStorage.Raw)
        {
            payload = BodyRead.ReadExactlyAt(
                stream, row.BodyOffset + head.PayloadOffset, (int)head.BodySize, source);
        }
        else
        {
            payload = ReadLz4(stream, row.BodyOffset + head.PayloadOffset, head, source);
        }

        return MeshData.Parse(head, payload, source);
    }

    private static ulong[] ReadMaterialNames(
        Stream stream, DpcEntry row, MeshHead head, string source)
    {
        // the link block sits at +0x33, outside the fixed 0x40 header window
        long linkEnd = 0x33L + head.LinkSize;
        if (head.LinkSize < LinkPrefixSize || linkEnd > row.CompressedSize)
        {
            return [];
        }

        byte[] prefix = BodyRead.ReadExactlyAt(
            stream, row.BodyOffset + 0x33, LinkPrefixSize, source);
        uint marker = BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(8));
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(12));
        if (marker != MaterialMarker || count < 2 || count > MaxMaterialNames)
        {
            return [];
        }

        long namesAt = 0x33L + LinkPrefixSize;
        long repeatAt = namesAt + count * 8;
        if (repeatAt + 8 > linkEnd)
        {
            return [];
        }

        byte[] names = BodyRead.ReadExactlyAt(
            stream, row.BodyOffset + namesAt, (int)(count * 8 + 8), source);
        ulong leading = BinaryPrimitives.ReadUInt64LittleEndian(names);
        if (BinaryPrimitives.ReadUInt64LittleEndian(names.AsSpan((int)(count * 8))) != leading)
        {
            return [];
        }

        ulong[] materials = new ulong[count - 1];
        for (int index = 0; index < materials.Length; index++)
        {
            materials[index] = BinaryPrimitives.ReadUInt64LittleEndian(
                names.AsSpan(8 + index * 8));
        }

        return materials;
    }

    private static byte[] ReadLz4(
        Stream stream, long payloadOffset, MeshHead head, string source)
    {
        byte[] frame = BodyRead.ReadExactlyAt(stream, payloadOffset, 8, source);
        uint decompressed = BinaryPrimitives.ReadUInt32LittleEndian(frame);
        uint compressed = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
        if (decompressed != head.BodySize)
        {
            throw new InvalidDataException(
                $"{source}: decompressed {decompressed} != body {head.BodySize}.");
        }

        if (decompressed > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{source}: decompressed size {decompressed} is too large.");
        }

        if (compressed != head.CompressedSize)
        {
            throw new InvalidDataException(
                $"{source}: compressed {compressed} != header {head.CompressedSize}.");
        }

        if (compressed > int.MaxValue)
        {
            throw new InvalidDataException($"{source}: compressed size {compressed} is too large.");
        }

        return BodyRead.ReadLz4Frame(stream, payloadOffset, decompressed, compressed, source);
    }
}
