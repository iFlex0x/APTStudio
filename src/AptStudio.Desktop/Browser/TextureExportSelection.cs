// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal sealed record TextureExportSelection(
    GameSession Session,
    TextureEntry Texture)
{
    public static TextureExportSelection Capture(
        GameSession session,
        TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(texture);
        return new TextureExportSelection(session, texture);
    }
}
