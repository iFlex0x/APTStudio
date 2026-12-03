// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace AptStudio.Desktop.Tests;

public sealed class ExportNamesTests
{
    [Fact]
    public void SuffixesWithinTheSameBatch()
    {
        WithFolder(folder =>
        {
            HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);
            string first = ExportNames.Unique(folder, @"C:\game\DATAS\COMMON.DPC", 0x141D914EDBC2BBAC, used);
            string second = ExportNames.Unique(folder, @"C:\game\DATAS\COMMON.DPC", 0x141D914EDBC2BBAC, used);
            Assert.Equal("COMMON_141D914EDBC2BBAC.png", first);
            Assert.Equal("COMMON_141D914EDBC2BBAC_2.png", second);
        });
    }

    [Fact]
    public void SuffixesWhenTheFileExists()
    {
        WithFolder(folder =>
        {
            HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);
            string first = ExportNames.Unique(folder, @"C:\game\DATAS\COMMON.DPC", 0x50532C6A40E48002, used);
            File.WriteAllText(Path.Combine(folder, first), "");
            string second = ExportNames.Unique(
                folder, @"C:\game\DATAS\COMMON.DPC", 0x50532C6A40E48002, new HashSet<string>());
            Assert.Equal("COMMON_50532C6A40E48002_2.png", second);
        });
    }

    [Fact]
    public void StopsAfterTheCandidateLimit()
    {
        WithFolder(folder =>
        {
            const string archive = @"C:\game\DATAS\COMMON.DPC";
            const ulong hash = 0x141D914EDBC2BBAC;
            string stem = $"COMMON_{hash:X16}";
            HashSet<string> used = new(StringComparer.OrdinalIgnoreCase)
            {
                stem + ".png",
            };
            for (int suffix = 2; suffix <= ExportNames.MaxCandidates; suffix++)
            {
                used.Add($"{stem}_{suffix}.png");
            }

            IOException error = Assert.Throws<IOException>(
                () => ExportNames.Unique(folder, archive, hash, used));

            Assert.Contains("free export name", error.Message);
            Assert.Contains(
                ExportNames.MaxCandidates.ToString("N0", CultureInfo.InvariantCulture),
                error.Message);
            Assert.Equal(ExportNames.MaxCandidates, used.Count);
        });
    }

    [Fact]
    public void KeepsArchivesApart()
    {
        WithFolder(folder =>
        {
            HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);
            string common = ExportNames.Unique(folder, @"C:\game\DATAS\COMMON.DPC", 0x141D914EDBC2BBAC, used);
            string shared = ExportNames.Unique(folder, @"C:\game\DATAS\SHARED.DPC", 0x141D914EDBC2BBAC, used);
            Assert.Equal("COMMON_141D914EDBC2BBAC.png", common);
            Assert.Equal("SHARED_141D914EDBC2BBAC.png", shared);
        });
    }

    private static void WithFolder(Action<string> action)
    {
        string folder = Path.Combine(
            Path.GetTempPath(), "aptstudio-names-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            action(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
