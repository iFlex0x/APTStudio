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
/// Session, occurrence and source revision captured before the save dialog.
/// A null revision means change detection is unavailable.
/// </summary>
internal sealed record TextureExportSelection(
    GameSession Session,
    TextureOccurrence Occurrence,
    TextureEntry Texture,
    SourceRevision? Revision)
{
    public static TextureExportSelection Capture(
        GameSession session,
        TextureOccurrence occurrence,
        TextureEntry texture)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(texture);
        return new TextureExportSelection(session, occurrence, texture, texture.Revision);
    }

    internal static bool SameMultiset(
        IReadOnlyList<AssetEntry> expected,
        IEnumerable<AssetEntry> current) =>
        ExportSelection.SameMultiset(expected, current);
}
