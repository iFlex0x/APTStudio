// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.IO;

namespace AptStudio.Core.Skeletons;

internal sealed record SkeletonBodyContent(
    SkeletonHead Head,
    byte[] Body,
    string Source);

public static class SkeletonDecoder
{
    public static SkeletonData Read(
        Stream stream, string archivePath, SkeletonHit hit,
        CancellationToken cancellationToken = default)
    {
        SkeletonBodyContent content = ReadRaw(stream, archivePath, hit, cancellationToken);
        SkeletonData result = SkeletonData.Parse(content.Head, content.Body, content.Source);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    internal static SkeletonBodyContent ReadRaw(
        Stream stream,
        string archivePath,
        SkeletonHit hit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(hit);
        cancellationToken.ThrowIfCancellationRequested();
        string source = $"{Path.GetFileName(archivePath)} 0x{hit.NameHash:X16}";
        if (!stream.CanSeek)
        {
            throw new InvalidDataException(
                $"{source}: stream is not seekable; cannot validate the hit extent.");
        }

        long streamLength = stream.Length;
        if (hit.Offset < 0 || hit.TotalSize < SkeletonHead.HeaderSize
            || hit.Offset > streamLength || hit.TotalSize > streamLength - hit.Offset)
        {
            throw new InvalidDataException(
                $"{source}: hit extent {hit.TotalSize} at {hit.Offset} is outside "
                + $"the {streamLength}-byte stream.");
        }

        byte[] header = BodyRead.ReadExactlyAt(
            stream, hit.Offset, SkeletonHead.HeaderSize, source, cancellationToken);
        SkeletonHead head = SkeletonHead.Parse(header, source);
        if (head.NameHash != hit.NameHash)
        {
            throw new InvalidDataException(
                $"{source}: header does not match the scan record.");
        }

        if (head.TotalSize != hit.TotalSize)
        {
            throw new InvalidDataException(
                $"{source}: body total {head.TotalSize} does not match scan total "
                + $"{hit.TotalSize}; the declared hit extent is outside the body.");
        }

        if (head.BodySize != hit.BodySize
            || head.StoredSize != hit.StoredSize
            || head.LinkSize != hit.LinkSize
            || head.Version != hit.Version)
        {
            throw new InvalidDataException(
                $"{source}: header does not match the scan record.");
        }

        long payloadAt = hit.Offset + head.PayloadOffset;
        byte[] frame = BodyRead.ReadExactlyAt(stream, payloadAt, 8, source, cancellationToken);
        uint unpacked = BinaryPrimitives.ReadUInt32LittleEndian(frame);
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
        if (unpacked != head.BodySize || stored != head.StoredSize)
        {
            throw new InvalidDataException(
                $"{source}: LZ4 prefix {unpacked}/{stored} != header {head.BodySize}/{head.StoredSize}.");
        }

        if (unpacked > int.MaxValue)
        {
            throw new InvalidDataException($"{source}: unpacked size {unpacked} is too large.");
        }

        byte[] body = BodyRead.ReadLz4Frame(
            stream, payloadAt, unpacked, stored, source, cancellationToken);
        return new SkeletonBodyContent(head, body, source);
    }
}
