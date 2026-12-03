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
    public static Task RunAsync(
        OutputDestination destination,
        byte[] oggBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(oggBytes);
        return Task.Run(
            () => destination.WriteAllBytes(oggBytes, cancellationToken),
            cancellationToken);
    }
}
