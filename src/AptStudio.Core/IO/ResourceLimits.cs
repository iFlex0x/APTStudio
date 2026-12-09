// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.IO;

// Decoded-body caps: policy limits, not format limits. They bound the declared
// body only; decoded pixel and output arrays are allocated on top.
internal static class ResourceLimits
{
    public const uint TextureBodyBytes = 256u * 1024 * 1024;
    public const uint MeshBodyBytes = 256u * 1024 * 1024;
    public const uint AnimationBodyBytes = 32u * 1024 * 1024;

    public const uint AnimationLinkBytes = 12u * 1024;

    public const uint SkinBodyBytes = 32u * 1024 * 1024;

    // Covers the stored LZ4 block and the decoded body held at the same time;
    // 512 MiB is headroom above the 256 MiB decoded-body cap.
    public const long MaxLz4TransientBytes = 512L * 1024 * 1024;
}
