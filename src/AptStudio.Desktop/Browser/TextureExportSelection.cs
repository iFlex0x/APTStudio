// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal static class TextureExportMessages
{
    internal const string ClosedSession = "The game session is closed.";
}

/// <summary>
/// Session and texture captured before the save dialog.
/// </summary>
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

    internal static bool SameMultiset(
        IReadOnlyList<AssetEntry> expected,
        IEnumerable<AssetEntry> current) =>
        ExportSelection.SameMultiset(expected, current);
}
