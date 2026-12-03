// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.IO;

/// <summary>
/// Decoded-body budgets measured against the installed corpus (314 DPC
/// archives). The largest declared uncompressed body observed per type was
/// 192.00 MiB texture, 200.72 MiB mesh, 24.56 MiB animation and 16.69 MiB
/// skin; the caps keep roughly 1.25x or more headroom over those maxima.
/// These are corpus-derived policies, not format limits, and they bound the
/// declared body only; decoded pixel/output arrays are allocated on top.
/// </summary>
internal static class ResourceLimits
{
    public const uint TextureBodyBytes = 256u * 1024 * 1024;
    public const uint MeshBodyBytes = 256u * 1024 * 1024;
    public const uint AnimationBodyBytes = 32u * 1024 * 1024;

    // Animation link blocks are capped separately. Across 64,203 measured
    // headers the link block was 26 / 1,013 / 1,989 / 7,722 bytes at
    // p50 / p95 / p99 / max; 12 KiB keeps 1.59x headroom. This is corpus
    // policy inference, not a format maximum.
    public const uint AnimationLinkBytes = 12u * 1024;

    public const uint SkinBodyBytes = 32u * 1024 * 1024;

    /// <summary>
    /// Covers the stored LZ4 block plus the decoded body held at the same time.
    /// 512 MiB is policy headroom above the 256 MiB decoded-body cap, not a
    /// measured pair maximum; the stored chain adds to the transient peak.
    /// </summary>
    public const long MaxLz4TransientBytes = 512L * 1024 * 1024;

    // Material is deliberately absent: the installed corpus contains zero
    // material rows, so there is no measured cap. MaterialDecoder keeps its
    // existing int.MaxValue guards until corpus evidence justifies a budget.
}
