// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Audio;

public sealed record AudioEntry(
    string PackPath,
    string PackName,
    uint BankId,
    uint Id,
    long Offset,
    uint Size,
    uint LanguageId,
    string Language,
    WemInfo Info,
    string? Name)
{
    public double DurationSeconds => Info.DurationSeconds;

    public string IdText => $"0x{Id:X8}";
}

public sealed record AudioArchive(string Path, int Media);

public sealed record AudioCatalog(
    IReadOnlyList<AudioEntry> Entries,
    IReadOnlyList<AudioArchive> Archives,
    IReadOnlyList<CatalogFailure> Failures,
    int Packs,
    int Previews,
    int Plugins)
{
    /// <summary>
    /// Music previews live in MUS_STRUCTURE with truncated bodies and stale
    /// RIFF sizes; the full tracks are in MUS_MEDIA and MUS_MEDIA_CHUNK0.
    /// </summary>
    private const string PreviewPack = "MUS_STRUCTURE.PC.PCK";

    public static IReadOnlyList<string> DiscoverPacks(
        GameProfile profile, CancellationToken cancellationToken = default) =>
        ListPacks(profile, cancellationToken)
            .Where(path => !string.Equals(Path.GetFileName(path), PreviewPack, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    private static List<string> ListPacks(GameProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.Combine(profile.Root, "SOUNDBANKS");
        if (!Directory.Exists(root))
        {
            throw new InvalidDataException("SOUNDBANKS was not found in the game folder.");
        }

        try
        {
            return Directory.EnumerateFiles(root, "*.PCK", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(path => path, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"SOUNDBANKS cannot be listed: {ex.Message}", ex);
        }
    }

    public static AudioCatalog Load(
        GameProfile profile,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        List<string> files = ListPacks(profile, cancellationToken);
        List<AudioEntry> entries = new();
        List<AudioArchive> archives = new();
        List<CatalogFailure> failures = new();
        int previews = 0;
        int plugins = 0;
        for (int index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[index];
            progress?.Report(new CatalogProgress(index + 1, files.Count, Path.GetFileName(file)));
            try
            {
                AudioPack pack = AudioPack.Read(file, cancellationToken);
                if (string.Equals(pack.Name, PreviewPack, StringComparison.OrdinalIgnoreCase))
                {
                    previews += pack.Media.Count;
                    continue;
                }

                if (pack.Media.Count == 0)
                {
                    continue;
                }

                List<AudioEntry> packEntries = new();
                Dictionary<(long Offset, uint Size), WemInfo?> wemByExtent = new();
                HashSet<(long Offset, uint Size)> failedExtents = new();
                long scannedBytes = 0;
                int packPlugins = 0;
                int unreadable = 0;
                uint firstBadId = 0;
                long firstBadOffset = 0;
                string firstBadError = string.Empty;
                using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                for (int mediaIndex = 0; mediaIndex < pack.Media.Count; mediaIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AudioMediaRef media = pack.Media[mediaIndex];
                    (long Offset, uint Size) extent = (media.Offset, media.Size);
                    if (failedExtents.Contains(extent))
                    {
                        // A duplicate reference to a failed extent reuses the
                        // first result. Rescanning would charge the pack budget
                        // again and add a second diagnostic for one bad body.
                        unreadable++;
                        continue;
                    }

                    if (!wemByExtent.TryGetValue(extent, out WemInfo? info))
                    {
                        // Every unique extent is charged against one file-length
                        // budget; duplicate references reuse this scan result.
                        if (media.Size > stream.Length - scannedBytes)
                        {
                            failures.Add(new CatalogFailure(
                                file,
                                $"{pack.Name}: WEM scan budget exhausted after {scannedBytes} of "
                                + $"{stream.Length} bytes; uninspected media rows: "
                                + $"{pack.Media.Count - mediaIndex}."));
                            break;
                        }

                        scannedBytes += media.Size;
                        try
                        {
                            info = WemInfo.TryRead(
                                stream,
                                media.Offset,
                                media.Size,
                                $"{pack.Name} 0x{media.Id:X8}",
                                cancellationToken);
                        }
                        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                        {
                            // The pack table is structurally sound; keep its healthy media and
                            // report one bounded diagnostic for the unreadable items. File I/O
                            // can fail per body after the pack itself was read successfully.
                            if (unreadable == 0)
                            {
                                firstBadId = media.Id;
                                firstBadOffset = media.Offset;
                                firstBadError = ex.Message;
                            }

                            unreadable++;
                            failedExtents.Add(extent);
                            continue;
                        }

                        wemByExtent[extent] = info;
                    }

                    if (info is null)
                    {
                        packPlugins++;
                        continue;
                    }

                    packEntries.Add(new AudioEntry(
                        file,
                        pack.Name,
                        media.BankId,
                        media.Id,
                        media.Offset,
                        media.Size,
                        media.LanguageId,
                        pack.LanguageName(media.LanguageId),
                        info,
                        info.Cue));
                }

                entries.AddRange(packEntries);
                plugins += packPlugins;
                if (unreadable > 0)
                {
                    string noun = unreadable == 1 ? "item" : "items";
                    failures.Add(new CatalogFailure(
                        file,
                        $"{pack.Name}: {unreadable} media {noun} could not be read; "
                        + $"first 0x{firstBadId:X8} at offset {firstBadOffset}: {firstBadError}"));
                }

                if (packEntries.Count > 0)
                {
                    archives.Add(new AudioArchive(file, packEntries.Count));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                failures.Add(new CatalogFailure(file, ex.Message));
            }
        }

        return new AudioCatalog(entries, archives, failures, files.Count, previews, plugins);
    }
}
