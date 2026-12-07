// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;

namespace AptStudio.Cli;

internal static class CliBodies
{
    // A request can span readable and unreadable bodies; report the latter
    // even when the caller can process some occurrences.
    internal static int ReportUnavailableBodies(
        CliContext context,
        IReadOnlyCollection<AssetEntry> entries)
    {
        List<string> errors = entries
            .Where(entry => !entry.BodyAvailable)
            .Select(entry => entry.BodyError)
            .OfType<string>()
            .Where(error => !string.IsNullOrWhiteSpace(error))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (string error in errors)
        {
            context.Error.WriteLine(error);
        }

        return errors.Count;
    }
}
