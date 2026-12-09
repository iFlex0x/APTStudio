// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Animations;
using AptStudio.Core.Assets;

namespace AptStudio.Desktop.Browser;

internal static class AnimationBodyReader
{
    public static AnimationBody Read(
        AssetEntry animation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!animation.BodyAvailable)
        {
            throw PoseScene.BodyUnavailable(animation);
        }

        using FileStream stream = new(
            animation.BodyArchivePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        AnimationBody body = AnimationDecoder.ReadBody(
            stream, animation.BodyArchivePath, animation.Row);
        cancellationToken.ThrowIfCancellationRequested();
        return body;
    }
}
