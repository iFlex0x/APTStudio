// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;

namespace AptStudio.Desktop.Browser;

// Audio conversion is already off the UI thread; this keeps the destination
// revalidation and atomic commit on a worker too. A token cancelled after
// AtomicFile grants the move can still publish the complete file.
internal static class AudioExportJob
{
    public static Task RunAuthorizedAsync(
        OutputDestination destination,
        byte[] oggBytes,
        GameSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(oggBytes);
        ArgumentNullException.ThrowIfNull(session);
        return Task.Run(
            () => WriteAuthorized(destination, oggBytes, session, cancellationToken),
            cancellationToken);
    }

    public static void WriteAuthorized(
        OutputDestination destination,
        byte[] oggBytes,
        GameSession session,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(oggBytes);
        ArgumentNullException.ThrowIfNull(session);
        RequireLive(session);
        destination.WriteAllBytes(
            oggBytes,
            beforeCommit: () => RequireLive(session),
            cancellationToken: cancellationToken,
            beforeMove: () =>
            {
                if (!session.TryBeginCommit(out GameSessionCommit? commit))
                {
                    throw new IOException(BrowserMessages.SessionClosed);
                }

                return commit;
            });
    }

    private static void RequireLive(GameSession session)
    {
        if (session.IsDisposed)
        {
            throw new IOException(BrowserMessages.SessionClosed);
        }
    }
}
