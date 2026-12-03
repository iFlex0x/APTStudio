// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;

namespace AptStudio.Cli;

internal static class CliBodies
{
    // A requested logical row can have several physical occurrences. Report each
    // distinct catalog body error and return how many messages were printed;
    // callers process only BodyAvailable occurrences and return 2 for a partial
    // or fully unavailable requested body.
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
