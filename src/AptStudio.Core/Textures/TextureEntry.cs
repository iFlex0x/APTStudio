// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;

namespace AptStudio.Core.Textures;

public sealed record TextureEntry(string ArchivePath, DpcEntry Row, BitmapHead Head)
{
    // Null means no revision was captured, not that the source is unchanged.
    public SourceRevision? Revision { get; init; }

    public long PayloadOffset => Row.BodyOffset + Head.PayloadOffset;
}
