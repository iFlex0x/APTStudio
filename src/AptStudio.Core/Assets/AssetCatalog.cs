// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Collections;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Assets;

public sealed record AssetArchive(
    string Path,
    bool IsExternal,
    int EntryCount,
    int BitmapCount);

public sealed record AssetClassCount(ulong Hash, string Name, int Count);

/// <summary>
/// Published scan results. The scanner transfers its completed lists; callers
/// that supply collections get a detached snapshot. <see cref="FileCount"/>
/// includes enumerated archives that failed to open.
/// </summary>
public sealed class AssetCatalog
{
    private const int CancellationRowChunk = 4096;

    public AssetCatalog(
        IReadOnlyList<AssetArchive> archives,
        IReadOnlyList<AssetEntry> entries,
        IReadOnlyList<CatalogFailure> failures,
        IReadOnlyList<AssetClassCount> classes,
        int fileCount)
        : this(
            PublishedList<AssetArchive>.Copy(archives),
            PublishedList<AssetEntry>.Copy(entries),
            PublishedList<CatalogFailure>.Copy(failures),
            PublishedList<AssetClassCount>.Copy(classes),
            fileCount)
    {
    }

    private AssetCatalog(
        PublishedList<AssetArchive> archives,
        PublishedList<AssetEntry> entries,
        PublishedList<CatalogFailure> failures,
        PublishedList<AssetClassCount> classes,
        int fileCount)
    {
        Archives = archives;
        Entries = entries;
        Failures = failures;
        Classes = classes.Count == 0 && entries.Count > 0 ? DeriveClasses(entries) : classes;
        FileCount = fileCount;
    }

    public IReadOnlyList<AssetArchive> Archives { get; }

    public IReadOnlyList<AssetEntry> Entries { get; }

    public IReadOnlyList<CatalogFailure> Failures { get; }

    public IReadOnlyList<AssetClassCount> Classes { get; }

    public int FileCount { get; }

    public int BitmapCount => Entries.Count(entry => entry.IsBitmap);

    public int PreviewableCount => Entries.Count(entry => entry.IsPreviewable);

    public int BodyErrorCount => Entries.Count(entry => entry.BodyError is not null);

    public static AssetCatalog Load(
        GameProfile profile,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Load(profile, progress, cancellationToken, beforeCommonOpen: null);

    internal static AssetCatalog Load(
        GameProfile profile,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken,
        Action<string>? beforeCommonOpen,
        Action<int>? rowChunkEntering = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        List<CatalogFailure> failures = new();
        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            profile.Root,
            profile.AssetRoots,
            failures,
            cancellationToken,
            requiredRoots: profile.DataRoots);

        string commonPath = profile.CommonArchivePath;
        beforeCommonOpen?.Invoke(commonPath);
        using FileStream? common = OpenCommon(
            commonPath, out string? commonError, out bool commonUnavailable);
        if (commonUnavailable)
        {
            failures.Add(new CatalogFailure(
                commonPath,
                commonError ?? "COMMON.DPC could not be opened.")
            {
                Kind = CatalogFailureKind.Unavailable,
            });
        }

        SourceRevision? commonRevision = common is null
            ? null
            : CaptureRevision(common, commonPath);

        List<AssetArchive> archives = new(files.Count);
        List<AssetEntry> entries = new();
        Dictionary<ulong, int> classCounts = new();
        Dictionary<(string Path, uint Offset, ulong Name, uint Size), TextureProbeResult> probes = new();
        Dictionary<string, string> staleBodies = new(StringComparer.Ordinal);

        for (int i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[i];
            progress?.Report(new CatalogProgress(i + 1, files.Count, file));
            cancellationToken.ThrowIfCancellationRequested();
            if (common is null
                && string.Equals(file, commonPath, StringComparison.Ordinal))
            {
                // COMMON was already classified as optional/unavailable. Opening
                // it again would duplicate the diagnostic or turn an optional
                // body into a generic archive read failure.
                continue;
            }

            FileStream? localBody = null;
            bool ownsLocalBody = false;
            try
            {
                bool isCommon = string.Equals(
                    file, commonPath, StringComparison.Ordinal);
                if (isCommon)
                {
                    // Reuse the one COMMON handle opened before the loop for both
                    // the map and every body read.
                    localBody = common;
                }
                else
                {
                    localBody = OpenRead(file);
                    ownsLocalBody = true;
                }

                DpcArchive archive = DpcArchive.Open(localBody!, file, cancellationToken);
                bool external = archive.BodyLocation == BodyLocation.External;
                string bodyPath = external ? commonPath : file;
                FileStream? bodyStream = external ? common : localBody;

                // One capture per physical body stream. COMMON keeps the revision
                // captured before the loop even when the local COMMON rows are
                // visited, so external aliases and local rows agree.
                SourceRevision? bodyRevision = external || isCommon
                    ? commonRevision
                    : CaptureRevision(localBody!, file);
                int bitmapCount = 0;

                AddRows(archive.Entries, "row");
                AddRows(archive.SecondaryEntries, "resources2 row");

                archives.Add(new AssetArchive(
                    file,
                    external,
                    archive.Entries.Count + archive.SecondaryEntries.Count,
                    bitmapCount));

                if (bodyStream is not null && bodyRevision is { } captured)
                {
                    // The map and rows were read from this same opened handle.
                    // If the path's length or timestamp moved during the pass,
                    // the published revision no longer describes one stable
                    // source. Reject the affected evidence rather than pairing
                    // old labels with changed bytes.
                    bool changed = !SourceRevision.TryCapture(
                            bodyStream, bodyPath, out SourceRevision observed)
                        || observed != captured;
                    string staleMessage =
                        $"{Path.GetFileName(bodyPath)} changed while cataloging; "
                        + "body evidence was rejected.";
                    if (changed && staleBodies.TryAdd(bodyPath, staleMessage))
                    {
                        failures.Add(new CatalogFailure(bodyPath, staleMessage)
                        {
                            Kind = CatalogFailureKind.Stale,
                        });
                        for (int entryIndex = 0; entryIndex < entries.Count; entryIndex++)
                        {
                            AssetEntry existing = entries[entryIndex];
                            if (string.Equals(
                                    existing.BodyArchivePath,
                                    bodyPath,
                                    StringComparison.Ordinal)
                                && existing.BodyError is null)
                            {
                                entries[entryIndex] = existing with { BodyError = staleMessage };
                            }
                        }
                    }
                }

                void AddRows(IReadOnlyList<DpcEntry> rows, string label)
                {
                    for (int index = 0; index < rows.Count; index++)
                    {
                        if ((index & (CancellationRowChunk - 1)) == 0)
                        {
                            // Deterministic test boundary for cancellation inside
                            // one large archive; production passes null.
                            rowChunkEntering?.Invoke(index);
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        DpcEntry row = rows[index];
                        BitmapHead? bitmap = null;
                        string? bodyError = null;
                        string rowSource =
                            $"{Path.GetFileName(file)} {label} {index} name 0x{row.NameHash:X16}";
                        // Validate every row against the body stream opened for
                        // this catalog pass, not the length DpcArchive.Open saw
                        // earlier. A local archive truncated after enumeration
                        // must not remain nominally available.
                        bodyError = bodyStream is null
                            ? $"{rowSource}: {commonError ?? "COMMON.DPC was not found."}"
                            : ValidateBodyRow(bodyStream, row, bodyPath, rowSource);

                        if (row.ClassHash == AssetClass.Bitmap)
                        {
                            bitmapCount++;
                            if (bodyError is null && bodyStream is not null)
                            {
                                (string Path, uint Offset, ulong Name, uint Size) key =
                                    (bodyPath, row.Offset, row.NameHash, row.CompressedSize);
                                TextureProbeResult probe;
                                if (probes.TryGetValue(key, out TextureProbeResult cached))
                                {
                                    probe = cached;
                                }
                                else
                                {
                                    probe = TextureProbe.Read(bodyStream, row, bodyPath, rowSource);
                                    probes[key] = probe;
                                }

                                bitmap = probe.Head;
                                bodyError = probe.Error;
                            }
                        }

                        if (bodyError is null
                            && staleBodies.TryGetValue(bodyPath, out string? staleMessage))
                        {
                            bodyError = staleMessage;
                        }

                        entries.Add(new AssetEntry(
                            file,
                            bodyPath,
                            external,
                            row,
                            bitmap,
                            bodyError)
                        {
                            Revision = bodyRevision,
                        });
                        classCounts[row.ClassHash] = classCounts.GetValueOrDefault(row.ClassHash) + 1;
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                failures.Add(new CatalogFailure(file, ex.Message));
            }
            finally
            {
                if (ownsLocalBody)
                {
                    localBody?.Dispose();
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        List<AssetClassCount> classes = classCounts
            .Select(pair => new AssetClassCount(pair.Key, AssetClass.Name(pair.Key), pair.Value))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToList();

        cancellationToken.ThrowIfCancellationRequested();
        return new AssetCatalog(
            PublishedList<AssetArchive>.Take(archives),
            PublishedList<AssetEntry>.Take(entries),
            PublishedList<CatalogFailure>.Take(failures),
            PublishedList<AssetClassCount>.Take(classes),
            files.Count);
    }

    private static string? ValidateBodyRow(
        FileStream body,
        DpcEntry row,
        string bodyPath,
        string source)
    {
        long length = body.Length;
        if (row.BodyOffset > length || row.CompressedSize > length - row.BodyOffset)
        {
            return $"{source}: body {Path.GetFileName(bodyPath)} is {length} bytes; " +
                $"row {row.BodyOffset}+{row.CompressedSize} is outside it.";
        }

        return null;
    }

    private static FileStream? OpenCommon(string path, out string? error, out bool unavailable)
    {
        unavailable = false;
        try
        {
            error = null;
            return OpenRead(path);
        }
        catch (FileNotFoundException)
        {
            error = "COMMON.DPC was not found.";
        }
        catch (DirectoryNotFoundException)
        {
            error = "COMMON.DPC was not found.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"COMMON.DPC could not be opened: {ex.Message}";
            unavailable = true;
        }

        return null;
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    private static SourceRevision? CaptureRevision(FileStream stream, string path) =>
        SourceRevision.TryCapture(stream, path, out SourceRevision revision) ? revision : null;

    private static IReadOnlyList<AssetClassCount> DeriveClasses(IReadOnlyList<AssetEntry> entries)
    {
        Dictionary<ulong, int> counts = new();
        for (int index = 0; index < entries.Count; index++)
        {
            ulong hash = entries[index].ClassHash;
            counts[hash] = counts.GetValueOrDefault(hash) + 1;
        }

        return PublishedList<AssetClassCount>.Take(counts
            .Select(pair => new AssetClassCount(pair.Key, AssetClass.Name(pair.Key), pair.Value))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToArray());
    }
}
