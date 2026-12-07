// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Shared selection comparison for batch export authority. The exact entries and their
/// multiplicity must both remain the same; reordering is harmless, replacement is not.
/// </summary>
internal static class ExportSelection
{
    internal static bool SameMultiset<T>(IReadOnlyList<T> expected, IEnumerable<T> current)
        where T : notnull
    {
        Dictionary<T, int> counts = [];
        foreach (T entry in expected)
        {
            counts[entry] = counts.GetValueOrDefault(entry) + 1;
        }

        foreach (T entry in current)
        {
            if (!counts.TryGetValue(entry, out int count) || count == 0)
            {
                return false;
            }

            counts[entry] = count - 1;
        }

        return counts.Values.All(count => count == 0);
    }
}
