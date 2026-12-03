// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.IO;

namespace AptStudio.Core.Tests.IO;

public sealed class ResourceLimitsTests
{
    [Fact]
    public void DecodedBodyCapsMatchTheMeasuredPolicy()
    {
        Assert.Equal(256u * 1024 * 1024, ResourceLimits.TextureBodyBytes);
        Assert.Equal(256u * 1024 * 1024, ResourceLimits.MeshBodyBytes);
        Assert.Equal(32u * 1024 * 1024, ResourceLimits.AnimationBodyBytes);
        Assert.Equal(12u * 1024, ResourceLimits.AnimationLinkBytes);
        Assert.Equal(32u * 1024 * 1024, ResourceLimits.SkinBodyBytes);
        Assert.Equal(512L * 1024 * 1024, ResourceLimits.MaxLz4TransientBytes);
    }
}
