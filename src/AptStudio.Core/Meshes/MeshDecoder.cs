// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.Buffers.Binary;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;

namespace AptStudio.Core.Meshes;

internal sealed record MeshBodyContent(MeshHead Head, byte[] Payload);

/// <summary>
/// One decoded mesh body projected for skin preview. Surface projection can
/// fail independently of geometry projection; the geometry remains available
/// for vertex-count matching and geometry-only preview.
/// </summary>
public sealed record MeshProjection(MeshGeometry Geometry, MeshSurface? Surface);

public static class MeshDecoder
{
    private const int LinkPrefixSize = 16;
    private const uint MaterialMarker = 8;

    // The sampled maximum includes the leading name; see docs/formats.md.
    private const uint MaxMaterialNames = 64;

    public static MeshData Read(Stream stream, string bodyArchivePath, DpcEntry row) =>
        Read(stream, bodyArchivePath, row, default);

    public static MeshData Read(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        CancellationToken cancellationToken)
    {
        return ReadCore(stream, bodyArchivePath, row, cancellationToken);
    }

    public static MeshSurface ReadSurface(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row) =>
        ReadSurface(stream, bodyArchivePath, row, default);

    public static MeshSurface ReadSurface(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        CancellationToken cancellationToken)
    {
        MeshData data = ReadCore(stream, bodyArchivePath, row, cancellationToken);
        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        return data.ToSurface(
            ReadMaterialNames(stream, row, data.Head, source, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Reads and projects one mesh body for skin preview. A split surface
    /// retains the indexed stream sizes for the skin's weight-block checks.
    /// </summary>
    public static MeshProjection ReadSkinProjection(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        CancellationToken cancellationToken = default)
    {
        MeshData data = ReadCore(stream, bodyArchivePath, row, cancellationToken);
        if (data.Streams.Count == 0)
        {
            MeshSurface empty = data.ToSurface([], cancellationToken);
            return new MeshProjection(empty.Geometry, empty);
        }

        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        if (data.IndexSets.Count > 1)
        {
            MeshSurface split = data.ToSurface(
                ReadMaterialNames(stream, row, data.Head, source, cancellationToken),
                cancellationToken);
            if (split.SplitVertexCounts.IsEmpty)
            {
                throw new NotSupportedException(
                    $"{source}: split draw buffer selectors do not match the indexed streams.");
            }

            return new MeshProjection(split.Geometry, split);
        }

        try
        {
            MeshSurface surface = data.ToSurface(
                ReadMaterialNames(stream, row, data.Head, source, cancellationToken),
                cancellationToken);
            return new MeshProjection(surface.Geometry, surface);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            // Skin vertex matching can still use geometry when surface metadata fails.
            return new MeshProjection(
                data.ToGeometry(cancellationToken),
                null);
        }
    }

    private static MeshData ReadCore(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        CancellationToken cancellationToken)
    {
        MeshBodyContent content = ReadRaw(
            stream, bodyArchivePath, row, cancellationToken);
        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        return MeshData.ParseOwned(content.Head, content.Payload, source);
    }

    // The search index needs the link block without reading the geometry payload.
    internal static ulong[] ReadMaterialNames(
        Stream stream, string bodyArchivePath, DpcEntry row, CancellationToken cancellationToken)
    {
        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        RowExtent.Check(stream, source, row, MeshHead.HeaderSize);
        MeshHead head = ReadHead(stream, row, source, cancellationToken);
        return ReadMaterialNames(stream, row, head, source, cancellationToken);
    }

    internal static MeshBodyContent ReadRaw(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);
        cancellationToken.ThrowIfCancellationRequested();
        if (row.ClassHash != MeshHead.ClassHash)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}: class is not Mesh_Z.");
        }

        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        MeshHead head = ReadHead(stream, row, source, cancellationToken);
        byte[] payload;
        if (head.Storage == MeshStorage.Raw)
        {
            payload = BodyRead.ReadExactlyAt(
                stream,
                row.BodyOffset + head.PayloadOffset,
                (int)head.BodySize,
                source,
                cancellationToken);
        }
        else
        {
            payload = ReadLz4(
                stream,
                row.BodyOffset + head.PayloadOffset,
                head,
                source,
                cancellationToken);
        }

        return new MeshBodyContent(head, payload);
    }

    private static MeshHead ReadHead(
        Stream stream, DpcEntry row, string source, CancellationToken cancellationToken)
    {
        byte[] header = BodyRead.ReadExactlyAt(
            stream, row.BodyOffset, MeshHead.HeaderSize, source, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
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

        return head;
    }

    /// <summary>
    /// Compares complete link blocks in bounded chunks. Invalid extents stay distinct.
    /// </summary>
    internal static bool LinkBlocksEquivalent(
        Stream leftStream,
        DpcEntry leftRow,
        MeshHead leftHead,
        Stream rightStream,
        DpcEntry rightRow,
        MeshHead rightHead,
        string leftSource,
        string rightSource,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (leftHead.LinkSize != rightHead.LinkSize)
        {
            return false;
        }

        uint linkSize = leftHead.LinkSize;
        if (linkSize == 0)
        {
            return true;
        }

        long linkEnd = 0x33L + linkSize;
        if (linkEnd > leftRow.CompressedSize || linkEnd > rightRow.CompressedSize)
        {
            return false;
        }

        const int chunk = 64 * 1024;
        byte[] leftBuffer = ArrayPool<byte>.Shared.Rent(chunk);
        byte[] rightBuffer = ArrayPool<byte>.Shared.Rent(chunk);
        try
        {
            long position = 0;
            while (position < linkSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int take = (int)Math.Min(chunk, linkSize - position);
                BodyRead.ReadExactlyAt(
                    leftStream,
                    leftRow.BodyOffset + 0x33 + position,
                    leftBuffer.AsSpan(0, take),
                    leftSource,
                    cancellationToken);
                BodyRead.ReadExactlyAt(
                    rightStream,
                    rightRow.BodyOffset + 0x33 + position,
                    rightBuffer.AsSpan(0, take),
                    rightSource,
                    cancellationToken);
                if (!leftBuffer.AsSpan(0, take).SequenceEqual(rightBuffer.AsSpan(0, take)))
                {
                    return false;
                }

                position += take;
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(leftBuffer);
            ArrayPool<byte>.Shared.Return(rightBuffer);
        }
    }

    private static ulong[] ReadMaterialNames(
        Stream stream,
        DpcEntry row,
        MeshHead head,
        string source,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The link block starts at +0x33 and can extend beyond the 0x40-byte header read.
        long linkEnd = 0x33L + head.LinkSize;
        if (head.LinkSize < LinkPrefixSize || linkEnd > row.CompressedSize)
        {
            return [];
        }

        byte[] prefix = BodyRead.ReadExactlyAt(
            stream,
            row.BodyOffset + 0x33,
            LinkPrefixSize,
            source,
            cancellationToken);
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
            stream,
            row.BodyOffset + namesAt,
            (int)(count * 8 + 8),
            source,
            cancellationToken);
        ulong leading = BinaryPrimitives.ReadUInt64LittleEndian(names);
        if (BinaryPrimitives.ReadUInt64LittleEndian(names.AsSpan((int)(count * 8))) != leading)
        {
            return [];
        }

        ulong[] materials = new ulong[count - 1];
        for (int index = 0; index < materials.Length; index++)
        {
            if ((index & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            materials[index] = BinaryPrimitives.ReadUInt64LittleEndian(
                names.AsSpan(8 + index * 8));
        }

        return materials;
    }

    private static byte[] ReadLz4(
        Stream stream,
        long payloadOffset,
        MeshHead head,
        string source,
        CancellationToken cancellationToken)
    {
        byte[] frame = BodyRead.ReadExactlyAt(
            stream, payloadOffset, 8, source, cancellationToken);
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

        return BodyRead.ReadLz4Frame(
            stream,
            payloadOffset,
            decompressed,
            compressed,
            source,
            cancellationToken);
    }
}
