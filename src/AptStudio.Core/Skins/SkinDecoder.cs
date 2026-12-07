// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;
using AptStudio.Core.Meshes;

namespace AptStudio.Core.Skins;

public sealed record SkinBody(SkinData Skin, SkinBinding Binding);

/// <summary>
/// One skin body read for preview: the body is parsed even when the link block
/// is not a valid binding, because the preview reports that binding error next
/// to the decoded parts instead of discarding the skin.
/// </summary>
public sealed record SkinPreviewBody(
    SkinData Skin,
    SkinBinding? Binding,
    string? BindingError);

internal sealed record SkinBodyContent(
    SkinHead Head,
    byte[] LinkBlock,
    byte[] Body,
    string Source);

public static class SkinDecoder
{
    public static SkinData Read(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        Func<ulong, int?> vertexCount) =>
        Read(stream, bodyArchivePath, row, vertexCount, default);

    public static SkinData Read(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        Func<ulong, int?> vertexCount,
        CancellationToken cancellationToken) =>
        Read(stream, bodyArchivePath, row, vertexCount, cancellationToken, meshShape: null);

    public static SkinData Read(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        Func<ulong, int?> vertexCount,
        CancellationToken cancellationToken,
        Func<ulong, MeshSkinShape?>? meshShape)
    {
        (SkinHead head, string source) = ReadHeader(
            stream, bodyArchivePath, row, cancellationToken);
        byte[] body = ReadPayloadBytes(
            stream, row, head, source, cancellationToken);
        return SkinData.ParseOwned(head, body, source, vertexCount, cancellationToken, meshShape);
    }

    /// <summary>
    /// Reads the link block and body once for preview. A rejected link block is
    /// returned as <see cref="SkinPreviewBody.BindingError"/>; the skin body is
    /// still parsed because preview presentation does not require a skeleton.
    /// </summary>
    public static SkinPreviewBody ReadPreview(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        Func<ulong, int?> vertexCount,
        CancellationToken cancellationToken = default) =>
        ReadPreview(stream, bodyArchivePath, row, vertexCount, cancellationToken, meshShape: null);

    public static SkinPreviewBody ReadPreview(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        Func<ulong, int?> vertexCount,
        CancellationToken cancellationToken,
        Func<ulong, MeshSkinShape?>? meshShape)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(vertexCount);
        (SkinHead head, string source) = ReadHeader(
            stream, bodyArchivePath, row, cancellationToken);
        SkinBinding? binding = null;
        string? bindingError = null;
        if (head.LinkSize is >= SkinBinding.MinLinkSize and <= SkinBinding.MaxLinkSize)
        {
            try
            {
                byte[] link = BodyRead.ReadExactlyAt(
                    stream,
                    row.BodyOffset + SkinHead.HeaderSize,
                    (int)head.LinkSize,
                    source,
                    cancellationToken);
                binding = SkinBinding.Parse(link, head.LinkSize, source);
            }
            catch (InvalidDataException ex)
            {
                bindingError = ex.Message;
            }
        }
        else
        {
            bindingError = $"{source}: link size {head.LinkSize} does not fit in the row.";
        }

        byte[] body = ReadPayloadBytes(
            stream, row, head, source, cancellationToken);
        return new SkinPreviewBody(
            SkinData.ParseOwned(head, body, source, vertexCount, cancellationToken, meshShape),
            binding,
            bindingError);
    }

    /// <summary>
    /// Reads a skin and its required binding using one opened body and one header.
    /// </summary>
    public static SkinBody ReadWithBinding(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        Func<ulong, int?> vertexCount) =>
        ReadWithBinding(stream, bodyArchivePath, row, vertexCount, default);

    public static SkinBody ReadWithBinding(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        Func<ulong, int?> vertexCount,
        CancellationToken cancellationToken) =>
        ReadWithBinding(stream, bodyArchivePath, row, vertexCount, cancellationToken, meshShape: null);

    public static SkinBody ReadWithBinding(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        Func<ulong, int?> vertexCount,
        CancellationToken cancellationToken,
        Func<ulong, MeshSkinShape?>? meshShape)
    {
        SkinBodyContent content = ReadRaw(
            stream, bodyArchivePath, row, cancellationToken);
        SkinBinding binding = SkinBinding.Parse(
            content.LinkBlock, content.Head.LinkSize, content.Source);
        return new SkinBody(
            SkinData.ParseOwned(
                content.Head,
                content.Body,
                content.Source,
                vertexCount,
                cancellationToken,
                meshShape),
            binding);
    }

    internal static SkinBodyContent ReadRaw(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        CancellationToken cancellationToken = default)
    {
        (SkinHead head, string source) = ReadHeader(
            stream, bodyArchivePath, row, cancellationToken);
        if (head.LinkSize is < SkinBinding.MinLinkSize or > SkinBinding.MaxLinkSize)
        {
            throw new InvalidDataException(
                $"{source}: link size {head.LinkSize} does not fit in the row.");
        }

        byte[] link = BodyRead.ReadExactlyAt(
            stream,
            row.BodyOffset + SkinHead.HeaderSize,
            (int)head.LinkSize,
            source,
            cancellationToken);
        byte[] body = ReadPayloadBytes(
            stream, row, head, source, cancellationToken);
        return new SkinBodyContent(head, link, body, source);
    }

    private static (SkinHead Head, string Source) ReadHeader(
        Stream stream,
        string bodyArchivePath,
        DpcEntry row,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(row);
        cancellationToken.ThrowIfCancellationRequested();
        if (row.ClassHash != SkinHead.SkinClass)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}: class is not Skin_Z.");
        }

        string source = $"{Path.GetFileName(bodyArchivePath)} 0x{row.NameHash:X16}";
        RowExtent.Check(stream, source, row, SkinHead.HeaderSize);
        byte[] header = BodyRead.ReadExactlyAt(
            stream,
            row.BodyOffset,
            SkinHead.HeaderSize,
            source,
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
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
        return (head, source);
    }

    private static byte[] ReadPayloadBytes(
        Stream stream,
        DpcEntry row,
        SkinHead head,
        string source,
        CancellationToken cancellationToken)
    {
        if (head.StoredSize < 8)
        {
            throw new InvalidDataException(
                $"{source}: stored size {head.StoredSize} is below the 8-byte LZ4 frame.");
        }

        long payloadAt = row.BodyOffset + head.PayloadOffset;
        byte[] frame = BodyRead.ReadExactlyAt(
            stream, payloadAt, 8, source, cancellationToken);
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

        return BodyRead.ReadLz4Frame(
            stream, payloadAt, unpacked, stored, source, cancellationToken);
    }
}
