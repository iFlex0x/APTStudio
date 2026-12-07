// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Collections;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;

namespace AptStudio.Core.Textures;

public sealed record CatalogArchive
{
    private IReadOnlyList<TextureEntry> _textures;

    public CatalogArchive(
        string Path,
        bool IsExternal,
        IReadOnlyList<TextureEntry> Textures,
        bool FromCache,
        int ExternalBitmapReferences)
        : this(Path, IsExternal, Textures, FromCache, ExternalBitmapReferences, owned: false)
    {
    }

    private CatalogArchive(
        string path,
        bool isExternal,
        IReadOnlyList<TextureEntry> textures,
        bool fromCache,
        int externalBitmapReferences,
        bool owned)
    {
        Path = path;
        IsExternal = isExternal;
        _textures = owned
            ? PublishedList<TextureEntry>.Take(textures)
            : PublishedList<TextureEntry>.Copy(textures);
        FromCache = fromCache;
        ExternalBitmapReferences = externalBitmapReferences;
    }

    public string Path { get; init; }

    public bool IsExternal { get; init; }

    public IReadOnlyList<TextureEntry> Textures
    {
        get => _textures;
        init => _textures = PublishedList<TextureEntry>.Copy(value);
    }

    public bool FromCache { get; init; }

    public int ExternalBitmapReferences { get; init; }

    public int TextureCount => _textures.Count;

    public void Deconstruct(
        out string Path,
        out bool IsExternal,
        out IReadOnlyList<TextureEntry> Textures,
        out bool FromCache,
        out int ExternalBitmapReferences)
    {
        Path = this.Path;
        IsExternal = this.IsExternal;
        Textures = this.Textures;
        FromCache = this.FromCache;
        ExternalBitmapReferences = this.ExternalBitmapReferences;
    }

    internal static CatalogArchive FromOwned(
        string path,
        bool isExternal,
        IReadOnlyList<TextureEntry> textures,
        bool fromCache,
        int externalBitmapReferences) =>
        new(path, isExternal, textures, fromCache, externalBitmapReferences, owned: true);

}

/// <summary>
/// Classification for a catalog diagnostic. A two-argument
/// <see cref="CatalogFailure"/> keeps <see cref="Unknown"/> because not every
/// failure producer has a specific classification yet.
/// </summary>
public enum CatalogFailureKind
{
    Unknown = 0,
    Read = 1,
    Unavailable = 2,
    Conflict = 3,
    Unsupported = 4,
    Stale = 5,
    Ambiguous = 6,
    Skipped = 7
}

public sealed record CatalogFailure(string Path, string Message)
{
    /// <summary>
    /// Classification of this diagnostic. Defaults to
    /// <see cref="CatalogFailureKind.Unknown"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="CatalogFailure"/> is a positional record; this non-positional
    /// init property participates in record equality, <c>GetHashCode</c> and
    /// <c>ToString</c>/<c>PrintMembers</c>.
    /// </remarks>
    public CatalogFailureKind Kind { get; init; } = CatalogFailureKind.Unknown;
}

public sealed record CatalogProgress(int Index, int Total, string ArchivePath);

public sealed record TextureCatalog
{
    private const int CancellationRowChunk = 4096;

    private IReadOnlyList<CatalogArchive> _archives;
    private IReadOnlyList<TextureEntry> _textures;
    private IReadOnlyList<CatalogFailure> _failures;

    public TextureCatalog(
        IReadOnlyList<CatalogArchive> Archives,
        IReadOnlyList<TextureEntry> Textures,
        IReadOnlyList<CatalogFailure> Failures,
        int FileCount)
        : this(Archives, Textures, Failures, FileCount, owned: false)
    {
    }

    private TextureCatalog(
        IReadOnlyList<CatalogArchive> archives,
        IReadOnlyList<TextureEntry> textures,
        IReadOnlyList<CatalogFailure> failures,
        int fileCount,
        bool owned)
    {
        _archives = owned
            ? PublishedList<CatalogArchive>.Take(archives)
            : PublishedList<CatalogArchive>.Copy(archives);
        _textures = owned
            ? PublishedList<TextureEntry>.Take(textures)
            : PublishedList<TextureEntry>.Copy(textures);
        _failures = owned
            ? PublishedList<CatalogFailure>.Take(failures)
            : PublishedList<CatalogFailure>.Copy(failures);
        FileCount = fileCount;
    }

    public IReadOnlyList<CatalogArchive> Archives
    {
        get => _archives;
        init => _archives = PublishedList<CatalogArchive>.Copy(value);
    }

    public IReadOnlyList<TextureEntry> Textures
    {
        get => _textures;
        init => _textures = PublishedList<TextureEntry>.Copy(value);
    }

    public IReadOnlyList<CatalogFailure> Failures
    {
        get => _failures;
        init => _failures = PublishedList<CatalogFailure>.Copy(value);
    }

    public int FileCount { get; init; }

    public int PreviewableCount => _textures.Count(TextureDecoder.CanDecodeMip0);

    public void Deconstruct(
        out IReadOnlyList<CatalogArchive> Archives,
        out IReadOnlyList<TextureEntry> Textures,
        out IReadOnlyList<CatalogFailure> Failures,
        out int FileCount)
    {
        Archives = this.Archives;
        Textures = this.Textures;
        Failures = this.Failures;
        FileCount = this.FileCount;
    }

    internal static TextureCatalog FromOwned(
        IReadOnlyList<CatalogArchive> archives,
        IReadOnlyList<TextureEntry> textures,
        IReadOnlyList<CatalogFailure> failures,
        int fileCount) =>
        new(archives, textures, failures, fileCount, owned: true);

    /// <summary>
    /// Scans every archive under the profile's asset roots, including optional
    /// RTC/RTE folders when present. A missing required root is reported as an
    /// unavailable root; an optional root that disappeared after detection is
    /// ignored. Each archive is scanned strictly: one malformed bitmap row
    /// records one archive failure and contributes no rows from that archive.
    /// Callers that need per-row tolerance use <see cref="AssetCatalog"/>.
    /// </summary>
    public static TextureCatalog Load(
        GameProfile profile,
        bool rebuildCache = false,
        string? cacheRoot = null,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Load(
            profile,
            rebuildCache,
            cacheRoot,
            progress,
            cancellationToken,
            directoryEntered: null);

    internal static TextureCatalog Load(
        GameProfile profile,
        bool rebuildCache,
        string? cacheRoot,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken,
        Action<string>? directoryEntered)
    {
        ArgumentNullException.ThrowIfNull(profile);

        List<CatalogFailure> failures = new();
        List<string> files = AssetFileEnumeration.EnumerateDpcFiles(
            profile.Root,
            profile.AssetRoots,
            failures,
            cancellationToken,
            directoryEntered,
            requiredRoots: profile.DataRoots);
        List<CatalogArchive> archives = new(files.Count);
        List<TextureEntry> textures = new();
        for (int i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[i];
            progress?.Report(new CatalogProgress(i + 1, files.Count, file));
            try
            {
                DpcArchive archive = DpcArchive.Open(file, cancellationToken);
                if (archive.BodyLocation != BodyLocation.Local)
                {
                    int externalRows = 0;
                    void CountBitmapRows(IReadOnlyList<DpcEntry> rows)
                    {
                        for (int index = 0; index < rows.Count; index++)
                        {
                            if ((index & (CancellationRowChunk - 1)) == 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                            }

                            if (rows[index].ClassHash == BitmapHead.ClassHash)
                            {
                                externalRows++;
                            }
                        }
                    }

                    CountBitmapRows(archive.Entries);
                    CountBitmapRows(archive.SecondaryEntries);
                    archives.Add(CatalogArchive.FromOwned(
                        file, true, Array.Empty<TextureEntry>(), false, externalRows));
                    continue;
                }

                IReadOnlyList<TextureEntry> found = TextureCache.LoadOrScan(
                    archive,
                    rebuildCache,
                    out bool fromCache,
                    cacheRoot,
                    cancellationToken,
                    gameRoot: profile.Root);
                archives.Add(CatalogArchive.FromOwned(file, false, found, fromCache, 0));
                textures.AddRange(found);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                failures.Add(new CatalogFailure(file, ex.Message));
            }
        }

        return TextureCatalog.FromOwned(archives, textures, failures, files.Count);
    }
}
