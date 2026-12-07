// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Containers;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Assets;

public sealed record AssetEntry(
    string ArchivePath,
    string BodyArchivePath,
    bool IsExternal,
    DpcEntry Row,
    BitmapHead? Bitmap,
    string? BodyError)
{
    /// <summary>
    /// Change detector captured from the opened body source when this row was
    /// cataloged; null when no body was opened or capture failed, which means
    /// unverified rather than unchanged. It is not re-statted after the catalog
    /// scan and is not content identity: same-length, timestamp-preserving
    /// replacement is not detected.
    /// </summary>
    /// <remarks>
    /// <see cref="AssetEntry"/> is a positional record; this non-positional init
    /// property participates in record equality, <c>GetHashCode</c> and
    /// <c>ToString</c>/<c>PrintMembers</c>. Two entries with identical positional
    /// values but different revisions are not equal.
    /// </remarks>
    public SourceRevision? Revision { get; init; }

    public ulong NameHash => Row.NameHash;

    public ulong ClassHash => Row.ClassHash;

    public ulong LinkHash => Row.LinkHash;

    public string ClassName => AssetClass.Name(Row.ClassHash);

    public bool IsBitmap => Row.ClassHash == AssetClass.Bitmap;

    /// <summary>
    /// True when the catalog resolved a nominal physical source and the
    /// recorded row extent fits it. This is not proof of object identity,
    /// class/name match or decodability; bitmap rows additionally validate
    /// their header, name and payload in the catalog.
    /// </summary>
    public bool BodyAvailable => BodyError is null;

    public TextureEntry? Texture =>
        BodyAvailable && Bitmap is not null
            ? new TextureEntry(BodyArchivePath, Row, Bitmap) { Revision = Revision }
            : null;

    public bool IsPreviewable =>
        BodyAvailable && Bitmap is not null && TextureDecoder.CanDecodeMip0(Bitmap);
}
