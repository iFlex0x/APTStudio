// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.IO;

namespace AptStudio.Core.Textures;

/// <summary>
/// Currency of a texture source relative to its captured revision. <see cref="Unverified"/>
/// is the only state produced by a null revision: no detector exists, so the bytes are read
/// best effort and must never authorize reuse of previously decoded data.
/// </summary>
public enum TextureSourceState
{
    /// <summary>No revision was captured; the source cannot be classified.</summary>
    Unverified,

    /// <summary>A captured revision still matches the source length and timestamp.</summary>
    VerifiedCurrent,

    /// <summary>A captured revision no longer matches the current source metadata.</summary>
    Changed,

    /// <summary>A captured revision cannot be checked because the path is missing or unreadable.</summary>
    Unavailable,
}

/// <summary>
/// Shared weak source-change policy for texture preview and export. The revision is a
/// length plus last-write-time detector captured from the body file, not content identity.
/// A null revision means the detector was unavailable; it is not evidence that the source
/// is unchanged, and no caller may treat it as an identity claim. Reusing decoded bytes
/// requires <see cref="TextureSourceState.VerifiedCurrent"/>; a first read may proceed
/// best effort from <see cref="TextureSourceState.Unverified"/>.
/// </summary>
public static class TextureSource
{
    /// <summary>
    /// Classifies the source. A null revision is <see cref="TextureSourceState.Unverified"/>
    /// without touching the path. A captured revision is re-statted; a missing or unreadable
    /// path is <see cref="TextureSourceState.Unavailable"/> and a metadata mismatch is
    /// <see cref="TextureSourceState.Changed"/>.
    /// </summary>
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

    /// <summary>
    /// True only when the entry carries a captured revision that still matches. This is the
    /// reuse authority for decoded bytes; <see cref="IsCurrent"/> is only a negative check.
    /// </summary>
    public static bool IsVerifiedCurrent(string path, SourceRevision? revision) =>
        Classify(path, revision) == TextureSourceState.VerifiedCurrent;

    public static bool IsVerifiedCurrent(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return IsVerifiedCurrent(texture.ArchivePath, texture.Revision);
    }

    /// <summary>
    /// True when no captured detector exists or the captured revision still matches.
    /// A null revision is best-effort <see cref="TextureSourceState.Unverified"/>; callers
    /// that reuse cached bytes must use <see cref="IsVerifiedCurrent"/> instead.
    /// </summary>
    public static bool IsCurrent(string path, SourceRevision? revision) =>
        Classify(path, revision) is TextureSourceState.Unverified
            or TextureSourceState.VerifiedCurrent;

    public static bool IsCurrent(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return IsCurrent(texture.ArchivePath, texture.Revision);
    }

    /// <summary>
    /// Throws an <see cref="IOException"/> subtype when the texture has a captured revision
    /// that no longer matches its source. A null revision is not checked because there is no
    /// detector to compare.
    /// </summary>
    public static void RequireCurrent(TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (!IsCurrent(texture))
        {
            ThrowNotCurrent(texture);
        }
    }

    /// <summary>
    /// Revalidates the body header on an already-open decode/export stream before payload bytes are
    /// read. This is a structural body check, not content identity: it detects a changed header or
    /// row extent, but not an index-row-only change, a payload-only change, or a same-length,
    /// timestamp-preserving replacement that preserves the header. It adds one bounded header read
    /// to each operation and must not be called from paint or cached-thumbnail lookup paths.
    /// Entries without a parsed body-header offset (synthetic or crafted records) are outside this
    /// structural contract and remain governed by the decoder's own extent checks.
    /// </summary>
    public static void RequireOpenedHeader(Stream stream, TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(texture);

        string source = $"{Path.GetFileName(texture.ArchivePath)} 0x{texture.Row.NameHash:X16}";
        uint rowBytes = texture.Row.CompressedSize;

        // Scanner and cache entries always carry the parsed body header offset and a row large
        // enough to hold it. Synthetic or crafted entries without those fields have no parsed
        // header to compare; the decoder's own extent checks still apply to their payload read.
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
            // The complete declared row must fit the opened stream, not only the
            // header and selected mip. This closes the truncation path that a
            // header-only comparison would leave open.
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

    // The exact subtype stays internal: callers outside Core only need IOException semantics.
    // The message classifies a missing/unreadable path separately from a changed file, but
    // the classification is a diagnostic re-stat, not an atomic proof.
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
