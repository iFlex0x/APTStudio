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
    /// Weak source-change evidence captured when the row was cataloged; null
    /// means unverified, not unchanged. It is not re-statted and does not detect
    /// a same-length, timestamp-preserving replacement.
    /// </summary>
    /// <remarks>
    /// This init property participates in record equality and formatting.
    /// </remarks>
    public SourceRevision? Revision { get; init; }

    public ulong NameHash => Row.NameHash;

    public ulong ClassHash => Row.ClassHash;

    public ulong LinkHash => Row.LinkHash;

    public string ClassName => AssetClass.Name(Row.ClassHash);

    public bool IsBitmap => Row.ClassHash == AssetClass.Bitmap;

    /// <summary>
    /// The catalog resolved a nominal body and the row extent fits it; not proof
    /// of object identity or decodability.
    /// </summary>
    public bool BodyAvailable => BodyError is null;

    public TextureEntry? Texture =>
        BodyAvailable && Bitmap is not null
            ? new TextureEntry(BodyArchivePath, Row, Bitmap) { Revision = Revision }
            : null;

    public bool IsPreviewable =>
        BodyAvailable && Bitmap is not null && TextureDecoder.CanDecodeMip0(Bitmap);
}
