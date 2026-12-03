// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;

namespace AptStudio.Core.Textures;

public sealed record TextureEntry(string ArchivePath, DpcEntry Row, BitmapHead Head)
{
    /// <summary>
    /// Weak source change detector captured from the body file when the entry was created
    /// (catalog open or cache envelope validation); null when capture failed or the scan raced a
    /// source change, which means unverified rather than unchanged. Preview validation re-stats
    /// this revision before and after a decode and gates whether decoding runs and whether its
    /// result is published. Published-image reuse requires a captured revision that still
    /// matches. It is not content identity: same-length, timestamp-preserving replacement is
    /// undetected, and the capture is not atomic with the bytes read. The value participates in
    /// record equality.
    /// </summary>
    public SourceRevision? Revision { get; init; }

    public long PayloadOffset => Row.BodyOffset + Head.PayloadOffset;
}
