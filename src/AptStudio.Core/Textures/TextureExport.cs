// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Images;

namespace AptStudio.Core.Textures;

public static class TextureExport
{
    // The destination must come from OutputDestination.Create, so the game
    // folder boundary check already ran before the source is read. The weak
    // path revision is checked before the open and against the opened handle;
    // the body header and full row extent are then checked before payload
    // reads. The atomic commit rechecks only the weak path revision, not the
    // header or payload. Decode finishes before AtomicFile touches the disk; the PNG is then
    // streamed into its exclusively opened temp file, so the compressed image is
    // never buffered whole. A failed write may leave an empty directory, but
    // never a partial PNG and never a replaced destination. This is a weak
    // change detector: a same-length replacement that also preserves the
    // timestamp and body header is not detected. A null revision means no
    // detector was captured.
    public static DecodedTexture ExportPng(TextureEntry texture, OutputDestination destination)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ArgumentNullException.ThrowIfNull(destination);
        using TextureWorkLimiter.Lease lease = TextureWorkLimiter.Shared.Acquire();
        DecodedTexture image = Read(texture, TextureSource.IsCurrent);
        Write(image, destination, texture, TextureSource.IsCurrent);
        return image;
    }

    public static void WritePng(TextureEntry texture, OutputDestination destination) =>
        WritePng(texture, destination, beforeCommit: null);

    // Caller-owned commit authority for an export that already holds a session
    // lease. beforeCommit runs before the source check at both atomic commit
    // points; beforeMove is the one-way publication permit. The PNG is decoded
    // before the temp is created and then streamed row by row, so a decode
    // failure leaves no temp or directory. The shared AtomicFile path owns
    // cleanup and the move. The permit covers decode and write so a second
    // image-sized operation cannot overlap this one after decode returns.
    public static void WritePng(
        TextureEntry texture,
        OutputDestination destination,
        Action? beforeCommit,
        Func<IDisposable?>? beforeMove = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ArgumentNullException.ThrowIfNull(destination);
        using TextureWorkLimiter.Lease lease =
            TextureWorkLimiter.Shared.Acquire(cancellationToken);
        DecodedTexturePixels image = ReadPixels(texture, TextureSource.IsCurrent);
        WritePixels(
            image,
            destination,
            texture,
            TextureSource.IsCurrent,
            beforeCommit,
            beforeMove,
            cancellationToken);
    }

    // Byte-returning convenience API retained for callers that need the encoded
    // PNG in memory. Product Desktop exports use WritePng's streaming path.
    public static byte[] EncodePng(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        using TextureWorkLimiter.Lease lease = TextureWorkLimiter.Shared.Acquire();
        DecodedTexturePixels image = ReadPixels(texture, TextureSource.IsCurrent);
        using MemoryStream output = new();
        PngWriter.WriteRgbaRows(output, image.Width, image.Height, image.CopyRow);
        return output.ToArray();
    }

    // The predicate is a test seam for staging a source change at each boundary;
    // production passes the shared TextureSource policy.
    internal static void WritePng(
        TextureEntry texture,
        OutputDestination destination,
        Func<TextureEntry, bool> isCurrent)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(isCurrent);
        using TextureWorkLimiter.Lease lease = TextureWorkLimiter.Shared.Acquire();
        DecodedTexturePixels image = ReadPixels(texture, isCurrent);
        WritePixels(image, destination, texture, isCurrent);
    }

    private static DecodedTexture Read(
        TextureEntry texture, Func<TextureEntry, bool> isCurrent)
    {
        using FileStream stream = OpenCurrent(texture, isCurrent);
        return TextureDecoder.DecodeMip0(stream, texture);
    }

    private static DecodedTexturePixels ReadPixels(
        TextureEntry texture, Func<TextureEntry, bool> isCurrent)
    {
        using FileStream stream = OpenCurrent(texture, isCurrent);
        return TextureDecoder.DecodeMip0Pixels(stream, texture);
    }

    private static FileStream OpenCurrent(
        TextureEntry texture, Func<TextureEntry, bool> isCurrent)
    {
        RequireCurrent(texture, isCurrent);
        FileStream stream = new(
            texture.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            RequireOpenedHandleCurrent(texture, stream);
            TextureSource.RequireOpenedHeader(stream, texture);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void RequireOpenedHandleCurrent(TextureEntry texture, FileStream stream)
    {
        if (texture.Revision is not { } captured)
        {
            // A null revision is unavailable detection. The export still reads the
            // bytes that are open now, but it makes no identity claim about them.
            return;
        }

        if (!SourceRevision.TryCapture(stream, texture.ArchivePath, out SourceRevision opened))
        {
            throw TextureSourceChangedException.Unavailable(texture.ArchivePath);
        }

        if (opened != captured)
        {
            throw TextureSourceChangedException.Changed(texture.ArchivePath);
        }
    }

    private static void Write(
        DecodedTexture image,
        OutputDestination destination,
        TextureEntry texture,
        Func<TextureEntry, bool> isCurrent,
        Action? beforeCommit = null,
        Func<IDisposable?>? beforeMove = null,
        CancellationToken cancellationToken = default) =>
        WriteCore(
            stream => PngWriter.WriteRgba(stream, image.Rgba, image.Width, image.Height),
            destination,
            texture,
            isCurrent,
            beforeCommit,
            beforeMove,
            cancellationToken);

    private static void WritePixels(
        DecodedTexturePixels image,
        OutputDestination destination,
        TextureEntry texture,
        Func<TextureEntry, bool> isCurrent,
        Action? beforeCommit = null,
        Func<IDisposable?>? beforeMove = null,
        CancellationToken cancellationToken = default) =>
        WriteCore(
            stream => PngWriter.WriteRgbaRows(
                stream, image.Width, image.Height, image.CopyRow),
            destination,
            texture,
            isCurrent,
            beforeCommit,
            beforeMove,
            cancellationToken);

    private static void WriteCore(
        Action<Stream> write,
        OutputDestination destination,
        TextureEntry texture,
        Func<TextureEntry, bool> isCurrent,
        Action? beforeCommit,
        Func<IDisposable?>? beforeMove,
        CancellationToken cancellationToken) =>
        destination.WriteStream(
            write,
            beforeCommit: () =>
            {
                beforeCommit?.Invoke();
                RequireCurrent(texture, isCurrent);
            },
            cancellationToken: cancellationToken,
            beforeMove: beforeMove);

    private static void RequireCurrent(
        TextureEntry texture, Func<TextureEntry, bool> isCurrent)
    {
        if (!isCurrent(texture))
        {
            TextureSource.ThrowNotCurrent(texture);
        }
    }
}
