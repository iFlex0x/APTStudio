// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Images;
using AptStudio.Core.IO;

namespace AptStudio.Core.Textures;

public static class TextureExport
{
    // The header and extent are checked on the open stream. Commit rechecks only
    // the path revision, which cannot detect a replacement preserving length and timestamp.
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

    // Hold the decode lease through encoding to bound overlapping image buffers.
    // beforeMove grants the caller's publication permit after the final source check.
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

    public static byte[] EncodePng(TextureEntry texture) => EncodePng(texture, default);

    internal static byte[] EncodePng(TextureEntry texture, CancellationToken cancellationToken)
    {
        return EncodePng(texture, cancellationToken, out _);
    }

    internal static byte[] EncodePng(
        TextureEntry texture,
        CancellationToken cancellationToken,
        out bool opaqueWhite)
    {
        ArgumentNullException.ThrowIfNull(texture);
        using TextureWorkLimiter.Lease lease =
            TextureWorkLimiter.Shared.Acquire(cancellationToken);
        DecodedTexturePixels image = ReadPixels(
            texture, TextureSource.IsCurrent, cancellationToken: cancellationToken);
        opaqueWhite = image.IsOpaqueWhite();
        byte[] png = EncodePng(image, cancellationToken);
        TextureSource.RequireCurrent(texture);
        return png;
    }

    internal static DecodedTexturePixels ReadPixels(
        TextureEntry texture,
        CancellationToken cancellationToken)
    {
        using TextureWorkLimiter.Lease lease =
            TextureWorkLimiter.Shared.Acquire(cancellationToken);
        return ReadPixels(texture, TextureSource.IsCurrent, cancellationToken: cancellationToken);
    }

    internal static byte[] EncodePng(
        DecodedTexturePixels image,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        using MemoryStream output = new();
        PngWriter.WriteRgbaRows(output, image.Width, image.Height, (row, destination) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            image.CopyRow(row, destination);
        });
        return output.ToArray();
    }

    internal static byte[] EncodePngWithAlpha(
        DecodedTexturePixels image,
        DecodedTexturePixels alpha,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(alpha);
        if (image.Width != alpha.Width || image.Height != alpha.Height)
        {
            throw new InvalidDataException(
                $"opacity map {alpha.Width}x{alpha.Height} does not match "
                + $"base color {image.Width}x{image.Height}.");
        }

        byte[] source = new byte[image.Width * 4];
        byte[] opacity = new byte[alpha.Width * 4];
        using MemoryStream output = new();
        PngWriter.WriteRgbaRows(output, image.Width, image.Height, (row, destination) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            image.CopyRow(row, source);
            alpha.CopyRow(row, opacity);
            source.CopyTo(destination);
            for (int x = 0; x < image.Width; x++)
            {
                destination[x * 4 + 3] = opacity[x * 4];
            }
        });
        return output.ToArray();
    }

    internal static void WritePng(
        TextureEntry texture,
        OutputDestination destination,
        Func<TextureEntry, bool> isCurrent,
        Func<string, FileStream>? openFile = null)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(isCurrent);
        using TextureWorkLimiter.Lease lease = TextureWorkLimiter.Shared.Acquire();
        DecodedTexturePixels image = ReadPixels(texture, isCurrent, openFile);
        WritePixels(image, destination, texture, isCurrent);
    }

    private static DecodedTexture Read(
        TextureEntry texture,
        Func<TextureEntry, bool> isCurrent,
        Func<string, FileStream>? openFile = null)
    {
        FileStream stream = OpenCurrent(texture, isCurrent, openFile);
        try
        {
            DecodedTexture image = TextureDecoder.DecodeMip0(stream, texture);
            stream.Dispose();
            return image;
        }
        catch (Exception primary)
        {
            // Decode failure and close failure are separate faults. The decoder
            // exception must remain primary even when a close also throws.
            if (!IsClosed(stream))
            {
                DisposePreservingPrimary(stream, primary);
            }

            throw;
        }
    }

    private static DecodedTexturePixels ReadPixels(
        TextureEntry texture,
        Func<TextureEntry, bool> isCurrent,
        Func<string, FileStream>? openFile = null,
        CancellationToken cancellationToken = default)
    {
        FileStream stream = OpenCurrent(texture, isCurrent, openFile);
        try
        {
            DecodedTexturePixels image = TextureDecoder.DecodeMip0Pixels(stream, texture, cancellationToken);
            stream.Dispose();
            return image;
        }
        catch (Exception primary)
        {
            if (!IsClosed(stream))
            {
                DisposePreservingPrimary(stream, primary);
            }

            throw;
        }
    }

    private static bool IsClosed(FileStream stream)
    {
        try
        {
            return stream.SafeFileHandle.IsClosed;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private static void DisposePreservingPrimary(FileStream stream, Exception primary)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception cleanupFailure)
        {
            AtomicFile.RecordCleanupFailure(primary, cleanupFailure);
        }
    }

    private static FileStream OpenCurrent(
        TextureEntry texture,
        Func<TextureEntry, bool> isCurrent,
        Func<string, FileStream>? openFile)
    {
        RequireCurrent(texture, isCurrent);
        FileStream stream = (openFile ?? OpenFile)(texture.ArchivePath);
        try
        {
            RequireOpenedHandleCurrent(texture, stream);
            TextureSource.RequireOpenedHeader(stream, texture);
            return stream;
        }
        catch (Exception primary)
        {
            DisposePreservingPrimary(stream, primary);
            throw;
        }
    }

    private static FileStream OpenFile(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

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
