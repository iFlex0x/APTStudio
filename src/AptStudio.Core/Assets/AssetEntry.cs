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
    // Null means no revision was captured, not that the source is unchanged.
    public SourceRevision? Revision { get; init; }

    public ulong NameHash => Row.NameHash;

    public ulong ClassHash => Row.ClassHash;

    public ulong LinkHash => Row.LinkHash;

    public string ClassName => AssetClass.Name(Row.ClassHash);

    public bool IsBitmap => Row.ClassHash == AssetClass.Bitmap;

    public bool BodyAvailable => BodyError is null;

    public TextureEntry? Texture =>
        BodyAvailable && Bitmap is not null
            ? new TextureEntry(BodyArchivePath, Row, Bitmap) { Revision = Revision }
            : null;

    public bool IsPreviewable =>
        BodyAvailable && Bitmap is not null && TextureDecoder.CanDecodeMip0(Bitmap);
}
