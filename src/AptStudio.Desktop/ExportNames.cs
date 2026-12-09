// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace AptStudio.Desktop;

internal static class ExportNames
{
    internal const int MaxCandidates = 10_000;

    public static string Unique(string folder, string archivePath, ulong nameHash, ISet<string> used) =>
        Unique(folder, archivePath, nameHash, used, ".png");

    public static string Unique(
        string folder,
        string archivePath,
        ulong nameHash,
        ISet<string> used,
        string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        string stem = $"{Path.GetFileNameWithoutExtension(archivePath)}_{nameHash:X16}";
        for (int suffix = 1; suffix <= MaxCandidates; suffix++)
        {
            string name = suffix == 1 ? stem + extension : $"{stem}_{suffix}{extension}";
            if (used.Contains(name) || File.Exists(Path.Combine(folder, name)))
            {
                continue;
            }

            used.Add(name);
            return name;
        }

        throw new IOException(
            $"Could not find a free export name in '{folder}' after " +
            $"{MaxCandidates.ToString("N0", CultureInfo.InvariantCulture)} attempts.");
    }
}
