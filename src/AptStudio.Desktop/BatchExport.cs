// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Core.IO;

namespace AptStudio.Desktop;

// Batch exports choose a free name and then commit with overwrite disabled, so
// a file another writer creates after the name check is never replaced. A lost
// race retries with the next suffix instead of overwriting.
internal static class BatchExport
{
    // Each retry takes the next free suffix. The bound stops a writer that keeps
    // winning the same names from spinning the batch forever.
    internal const int MaxAttempts = 16;

    // The caller owns the atomic write through the shared OutputDestination and
    // AtomicFile path. This method only selects a collision-free name and retries
    // a no-overwrite name collision; it never writes the file itself. Decode,
    // encode and storage failures propagate unchanged. Cancellation before the
    // caller's commit point leaves the target untouched.
    public static string Write(
        string gameRoot,
        string folder,
        string archivePath,
        ulong nameHash,
        ISet<string> used,
        Action<OutputDestination> write,
        CancellationToken cancellationToken,
        string extension = ".png")
    {
        ArgumentNullException.ThrowIfNull(write);

        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            string name = ExportNames.Unique(folder, archivePath, nameHash, used, extension);
            string path = Path.Combine(folder, name);
            OutputDestination destination = OutputDestination.Create(
                gameRoot, path, overwrite: false);

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                write(destination);
                return path;
            }
            catch (AtomicFileCollisionException)
            {
                // Another writer committed this name after ExportNames.Unique
                // checked it. Unique already recorded the name, so the next
                // attempt takes the following suffix without overwriting.
            }
        }

        throw new IOException(
            $"Could not find a free export name in '{folder}' after " +
            $"{MaxAttempts} attempts.");
    }
}
