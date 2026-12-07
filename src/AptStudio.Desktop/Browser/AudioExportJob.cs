// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;

namespace AptStudio.Desktop.Browser;

// Audio conversion is already off the UI thread; this keeps the destination
// revalidation and atomic commit on a worker too. Cancellation is cooperative:
// a token cancelled after AtomicFile grants the move can still publish the
// complete file, but no success status is reported after the form is gone.
internal static class AudioExportJob
{
    /// <summary>
    /// Audio export does not read the session after conversion, but the same one-way commit
    /// authority as texture export keeps a reload from disposing the session while the file is
    /// being published. The permit is acquired immediately before the atomic move.
    /// </summary>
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
                    throw new IOException(TextureExportMessages.ClosedSession);
                }

                return commit;
            });
    }

    private static void RequireLive(GameSession session)
    {
        if (session.IsDisposed)
        {
            throw new IOException(TextureExportMessages.ClosedSession);
        }
    }
}
