// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Core.IO;

namespace AptStudio.Desktop;

internal static class BatchExport
{
    internal const int MaxAttempts = 16;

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
                // Unique reserved this name locally; the next attempt takes a new suffix.
            }
        }

        throw new IOException(
            $"Could not find a free export name in '{folder}' after " +
            $"{MaxAttempts} attempts.");
    }
}
