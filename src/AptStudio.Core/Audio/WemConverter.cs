// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using Ww2Ogg.Core;

namespace AptStudio.Core.Audio;

public static class WemConverter
{
    /// <summary>
    /// Largest WEM this application retains for conversion. The largest measured
    /// shipped body is 14,815,555 bytes; 16 MiB is a resource policy with modest
    /// headroom, not a format limit. Callers should read through
    /// <see cref="ReadWem"/> so an untrusted uint extent cannot become a huge or
    /// negative managed allocation.
    /// </summary>
    public const int MaxWemBytes = 16 * 1024 * 1024;

    private const int ReadChunkSize = 64 * 1024;

    /// <summary>
    /// Converts a packed Wwise Vorbis WEM to an Ogg stream. The AoTuV codebook
    /// covers the shipped game; the default table is the fallback for other
    /// Wwise builds. The conversion library has no cancellation callback, so the
    /// token is observed before and after conversion only.
    /// </summary>
    public static byte[] ToOgg(byte[] wem) => ToOgg(wem, CancellationToken.None);

    public static byte[] ToOgg(byte[] wem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wem);
        cancellationToken.ThrowIfCancellationRequested();
        if (wem.Length == 0)
        {
            throw new ArgumentException("WEM is empty.", nameof(wem));
        }

        if (wem.Length > MaxWemBytes)
        {
            throw new InvalidDataException(
                $"WEM is {wem.Length} bytes; the retained limit is {MaxWemBytes} bytes.");
        }

        try
        {
            byte[] ogg = Convert(wem, CodebookLibrary.AoTuV);
            cancellationToken.ThrowIfCancellationRequested();
            return ogg;
        }
        catch (WemException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                byte[] ogg = Convert(wem, CodebookLibrary.Default);
                cancellationToken.ThrowIfCancellationRequested();
                return ogg;
            }
            catch (WemException ex)
            {
                throw new InvalidDataException($"WEM conversion failed: {ex.Message}", ex);
            }
        }
    }

    /// <summary>
    /// Reads exactly one WEM extent after validating the uint size against the
    /// measured retained limit and the stream's physical length. The allocation
    /// is made only after those checks. Reads are chunked so cancellation is
    /// observed during a large copy; the conversion library itself is not
    /// cancellable.
    /// </summary>
    public static byte[] ReadWem(
        Stream stream,
        long offset,
        uint size,
        string source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException(
                $"{source}: WEM source must be readable and seekable.",
                nameof(stream));
        }

        if (offset < 0)
        {
            throw new InvalidDataException($"{source}: WEM offset {offset} is negative.");
        }

        if (size == 0)
        {
            throw new InvalidDataException($"{source}: WEM size is zero.");
        }

        if (size > MaxWemBytes)
        {
            throw new InvalidDataException(
                $"{source}: WEM size {size} exceeds the {MaxWemBytes}-byte retained limit.");
        }

        long length = stream.Length;
        if (offset > length || size > length - offset)
        {
            throw new InvalidDataException(
                $"{source}: WEM extent {size} at {offset} is outside the {length}-byte stream.");
        }

        byte[] wem = new byte[(int)size];
        stream.Position = offset;
        int written = 0;
        while (written < wem.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(
                wem, written, Math.Min(ReadChunkSize, wem.Length - written));
            if (read <= 0)
            {
                throw new InvalidDataException(
                    $"{source}: WEM short read after {written} of {wem.Length} bytes.");
            }

            written += read;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return wem;
    }

    /// <summary>
    /// Reads a bounded WEM extent and converts it. Use this overload when the
    /// caller has an archive stream and a catalog <c>uint</c> size; the read is
    /// checked before allocation and conversion.
    /// </summary>
    public static byte[] ToOgg(
        Stream stream,
        long offset,
        uint size,
        string source,
        CancellationToken cancellationToken = default) =>
        ToOgg(ReadWem(stream, offset, size, source, cancellationToken), cancellationToken);

    private static byte[] Convert(byte[] wem, CodebookLibrary codebooks)
    {
        using MemoryStream input = new(wem, writable: false);
        using MemoryStream output = new();
        new WwiseRiffVorbis(input, codebooks).GenerateOgg(output);
        return output.ToArray();
    }
}
