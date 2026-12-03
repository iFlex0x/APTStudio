// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Exact single-export authority captured before the save dialog. The session is compared by
/// reference, the occurrence and texture by value, and the source revision by the shared weak
/// detector. A null revision means unavailable detection, not identity. A null session is never
/// valid authority; the form already requires the current session before capture.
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

    public bool IsSessionCurrent(GameSession? session) =>
        session is not null && ReferenceEquals(Session, session) && !Session.IsDisposed;

    public bool IsSelectionCurrent(TextureInspector inspector)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        return ReferenceEquals(Session, inspector.Session)
            && Occurrence == inspector.Occurrence
            && Texture == inspector.Texture
            && inspector.CanExport;
    }

    /// <summary>
    /// Read permission, not a verification result: an unavailable detector still permits a
    /// best-effort export. Use <see cref="SourceState"/> for the three-state evidence.
    /// </summary>
    public bool IsSourceReadPermitted() =>
        TextureSource.IsCurrent(Texture.ArchivePath, Revision);

    public TextureSourceState SourceState =>
        TextureSource.Classify(Texture.ArchivePath, Revision);
}
