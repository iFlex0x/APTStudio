// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Assets;

internal delegate IReadOnlyList<TRow> ArchiveRowLoader<TRow>(
    string archivePath,
    bool rebuild,
    out bool fromCache,
    string? cacheRoot,
    CancellationToken cancellationToken,
    string? gameRoot);

internal sealed record ArchiveCatalogLoad<TEntry, TArchive>(
    List<TEntry> Entries,
    List<TArchive> Archives,
    List<CatalogFailure> Failures,
    int Scanned,
    int Cached);

/// <summary>
/// Shared archive enumeration and row collection for the material and skeleton
/// catalogs. The per-format cache remains responsible for its envelope and row
/// codec; this helper only owns the loop that reports progress, counts cache
/// hits and scans, and turns one archive failure into a catalog diagnostic.
/// Texture keeps its external-body handling and is not part of this loop.
/// </summary>
internal static class ArchiveCatalogLoader
{
    public static ArchiveCatalogLoad<TEntry, TArchive> Load<TRow, TEntry, TArchive>(
        GameProfile profile,
        bool rebuild,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken,
        Action<string>? directoryEntered,
        ArchiveRowLoader<TRow> loader,
        Func<string, TRow, TEntry> entryFactory,
        Func<string, int, TArchive> archiveFactory)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(entryFactory);
        ArgumentNullException.ThrowIfNull(archiveFactory);

        List<CatalogFailure> failures = new();
        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            profile.Root,
            profile.AssetRoots,
            failures,
            cancellationToken,
            directoryEntered,
            requiredRoots: profile.DataRoots);
        List<TEntry> entries = new();
        List<TArchive> archives = new();
        int scanned = 0;
        int cached = 0;
        for (int index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[index];
            progress?.Report(new CatalogProgress(index + 1, files.Count, file));
            try
            {
                IReadOnlyList<TRow> rows = loader(
                    file,
                    rebuild,
                    out bool fromCache,
                    cacheRoot: null,
                    cancellationToken,
                    profile.Root);
                if (fromCache)
                {
                    cached++;
                }
                else
                {
                    scanned++;
                }

                if (rows.Count == 0)
                {
                    continue;
                }

                archives.Add(archiveFactory(file, rows.Count));
                for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
                {
                    if ((rowIndex & 4095) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    entries.Add(entryFactory(file, rows[rowIndex]));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException)
            {
                failures.Add(new CatalogFailure(file, ex.Message));
            }
        }

        return new ArchiveCatalogLoad<TEntry, TArchive>(
            entries, archives, failures, scanned, cached);
    }
}
