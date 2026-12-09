// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;

namespace AptStudio.Core.Textures;

// A null revision is Unverified and never authorizes reuse of decoded bytes.
public enum TextureSourceState
{
    Unverified,
    VerifiedCurrent,
    Changed,
    Unavailable,
}

// Change detection uses length and last-write time, not content identity.
public static class TextureSource
{
    public static TextureSourceState Classify(string path, SourceRevision? revision)
    {
        if (revision is not { } captured)
        {
            return TextureSourceState.Unverified;
        }

        if (!captured.IsUsable || string.IsNullOrEmpty(path))
        {
            return TextureSourceState.Unavailable;
        }

        try
        {
            FileInfo info = new(path);
            if (!info.Exists)
            {
                return TextureSourceState.Unavailable;
            }

            return info.Length == captured.Length
                && info.LastWriteTimeUtc == captured.LastWriteTimeUtc
                ? TextureSourceState.VerifiedCurrent
                : TextureSourceState.Changed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return TextureSourceState.Unavailable;
        }
    }

    public static TextureSourceState Classify(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return Classify(texture.ArchivePath, texture.Revision);
    }

    public static bool IsVerifiedCurrent(string path, SourceRevision? revision) =>
        Classify(path, revision) == TextureSourceState.VerifiedCurrent;

    public static bool IsVerifiedCurrent(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return IsVerifiedCurrent(texture.ArchivePath, texture.Revision);
    }

    public static bool IsCurrent(string path, SourceRevision? revision) =>
        Classify(path, revision) is TextureSourceState.Unverified
            or TextureSourceState.VerifiedCurrent;

    public static bool IsCurrent(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return IsCurrent(texture.ArchivePath, texture.Revision);
    }

    public static void RequireCurrent(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (!IsCurrent(texture))
        {
            ThrowNotCurrent(texture);
        }
    }

    // Revalidates the body header on an open stream. This detects a changed header
    // or row extent, not a timestamp-preserving replacement.
    public static void RequireOpenedHeader(Stream stream, TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(texture);

        string source = $"{Path.GetFileName(texture.ArchivePath)} 0x{texture.Row.NameHash:X16}";
        uint rowBytes = texture.Row.CompressedSize;

        if (texture.Head.PayloadOffset < BitmapHead.HeaderSize
            || rowBytes < BitmapHead.HeaderSize)
        {
            return;
        }

        if (texture.Row.BodyOffset < 0)
        {
            throw TextureSourceChangedException.Changed(texture.ArchivePath);
        }

        try
        {
            RowExtent.Check(stream, source, texture.Row, BitmapHead.HeaderSize);
        }
        catch (InvalidDataException ex)
        {
            throw TextureSourceChangedException.Changed(texture.ArchivePath, ex);
        }

        byte[] header;
        try
        {
            header = BodyRead.ReadExactlyAt(
                stream, texture.Row.BodyOffset, BitmapHead.HeaderSize, source);
        }
        catch (InvalidDataException ex)
        {
            throw TextureSourceChangedException.Changed(texture.ArchivePath, ex);
        }

        BitmapHead parsed;
        try
        {
            parsed = BitmapHead.Parse(header, source);
        }
        catch (InvalidDataException ex)
        {
            throw TextureSourceChangedException.Changed(texture.ArchivePath, ex);
        }

        if (parsed != texture.Head)
        {
            throw TextureSourceChangedException.Changed(texture.ArchivePath);
        }

        long payloadBytes = parsed.Storage == BitmapStorage.Raw
            ? parsed.BodySize
            : parsed.CompressedSize;
        if (parsed.PayloadOffset > rowBytes || payloadBytes != rowBytes - parsed.PayloadOffset)
        {
            throw TextureSourceChangedException.Changed(texture.ArchivePath);
        }
    }

    // The subtype stays internal; callers outside Core see IOException.
    internal static void ThrowNotCurrent(TextureEntry texture)
    {
        string path = texture.ArchivePath;
        throw File.Exists(path)
            ? TextureSourceChangedException.Changed(path)
            : TextureSourceChangedException.Unavailable(path);
    }
}

internal sealed class TextureSourceChangedException : IOException
{
    private TextureSourceChangedException(string message, Exception? inner)
        : base(message, inner)
    {
    }

    internal static TextureSourceChangedException Changed(string path, Exception? inner = null) =>
        new($"The texture source changed on disk: '{path}'.", inner);

    internal static TextureSourceChangedException Unavailable(string path) =>
        new($"The texture source is unavailable: '{path}'.", inner: null);
}
