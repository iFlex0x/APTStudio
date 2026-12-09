// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;

namespace AptStudio.Core.Textures;

public sealed record TextureEntry(string ArchivePath, DpcEntry Row, BitmapHead Head)
{
    /// <summary>
    /// Weak source-change evidence captured when the entry was created; null
    /// means unverified, not unchanged. Preview validation re-stats it around
    /// decode and gates publication; reuse requires a matching revision. It is
    /// not content identity and is not atomic with the bytes read.
    /// </summary>
    public SourceRevision? Revision { get; init; }

    public long PayloadOffset => Row.BodyOffset + Head.PayloadOffset;
}
