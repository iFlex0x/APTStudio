// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;
using AptStudio.Core.Skins;

namespace AptStudio.Core.Links;

public sealed record SkinLinkData(
    SkinHead Head,
    int PartCount,
    IReadOnlyList<ulong> MeshLinks);

/// <summary>
/// Reads only the mesh links of a skin body. The full part parse needs mesh
/// vertex counts; the reverse link index does not.
/// </summary>
public static class SkinLinkReader
{
    private const int MaxMeshes = 1000;

    public static SkinLinkData Read(Stream stream, string archivePath, DpcEntry row)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);
        if (row.ClassHash != SkinHead.SkinClass)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(archivePath)} 0x{row.NameHash:X16}: class is not Skin_Z.");
        }

        string source = $"{Path.GetFileName(archivePath)} 0x{row.NameHash:X16}";
        RowExtent.Check(stream, source, row, SkinHead.HeaderSize);
        byte[] header = BodyRead.ReadExactlyAt(stream, row.BodyOffset, SkinHead.HeaderSize, source);
        SkinHead head = SkinHead.Parse(header, source);
        if (head.NameHash != row.NameHash)
        {
            throw new InvalidDataException(
                $"{source}: body name 0x{head.NameHash:X16} != row name 0x{row.NameHash:X16}.");
        }

        return ReadWithHead(stream, archivePath, row, head);
    }

    /// <summary>
    /// Decodes the links with a header that the caller already read from the
    /// same body. The caller must have matched the row name; this overload does
    /// not reread or reparse the header.
    /// </summary>
    internal static SkinLinkData ReadWithHead(
        Stream stream,
        string archivePath,
        DpcEntry row,
        SkinHead head)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(head);
        if (row.ClassHash != SkinHead.SkinClass)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(archivePath)} 0x{row.NameHash:X16}: class is not Skin_Z.");
        }

        string source = $"{Path.GetFileName(archivePath)} 0x{row.NameHash:X16}";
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
                $"{source}: body sizes {head.BodySize}/{head.StoredSize} are invalid.");
        }

        long payloadAt = row.BodyOffset + head.PayloadOffset;
        byte[] frame = BodyRead.ReadExactlyAt(stream, payloadAt, 8, source);
        uint unpacked = BinaryPrimitives.ReadUInt32LittleEndian(frame);
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
        if (unpacked != head.BodySize || stored != head.StoredSize)
        {
            throw new InvalidDataException(
                $"{source}: LZ4 prefix {unpacked}/{stored} "
                + $"!= header {head.BodySize}/{head.StoredSize}.");
        }

        if (unpacked > int.MaxValue || stored > int.MaxValue || stored < 8)
        {
            throw new InvalidDataException($"{source}: body sizes {unpacked}/{stored} are invalid.");
        }

        byte[] body = BodyRead.ReadLz4Frame(stream, payloadAt, unpacked, stored, source);
        return ParseBody(head, body, source);
    }

    public static SkinLinkData ParseBody(SkinHead head, byte[] body, string source)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(body);
        if (body.Length < 8)
        {
            throw new InvalidDataException($"{source}: skin body is {body.Length} bytes.");
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(body);
        if (count is < 1 or > MaxMeshes)
        {
            throw new InvalidDataException($"{source}: mesh count {count} is out of range.");
        }

        if (4L + count * 8L + 4 > body.Length)
        {
            throw new InvalidDataException($"{source}: mesh count {count} does not fit the body.");
        }

        ulong[] links = new ulong[count];
        for (int i = 0; i < count; i++)
        {
            links[i] = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(4 + i * 8));
        }

        int partCount = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4 + count * 8));
        if (partCount is < 1 or > MaxMeshes || partCount > count)
        {
            throw new InvalidDataException(
                $"{source}: part count {partCount} is out of range for {count} meshes.");
        }

        return new SkinLinkData(head, partCount, links);
    }
}
