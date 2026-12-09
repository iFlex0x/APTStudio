// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Audio;
using AptStudio.Core.Games;
using AptStudio.Core.Links;
using AptStudio.Core.Materials;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Textures;
using AptStudio.Desktop;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

[Flags]
internal enum AssetTypes
{
    Texture = 1,
    Mesh = 2,
    Skin = 4,
    Material = 8,
    Animation = 16,
    Skeleton = 32,
    Audio = 64,
    All = Texture | Mesh | Skin | Material | Animation | Skeleton | Audio,
}

internal sealed record TextureFilter(
    TextureCodec? Codec = null,
    int? Width = null,
    int? Height = null,
    int? MipCount = null,
    bool PreviewableOnly = false)
{
    internal static TextureFilter All { get; } = new();

    internal bool IsAll =>
        Codec is null && Width is null && Height is null && MipCount is null && !PreviewableOnly;

    internal bool Matches(ResearchAsset asset)
    {
        if (asset.Type != AssetTypes.Texture)
        {
            return true;
        }

        if (PreviewableOnly && asset.Texture is null)
        {
            return false;
        }

        BitmapHead? head = asset.Entry?.Bitmap;
        return (Codec is null || head?.Format.Codec == Codec)
            && (Width is null || head?.Width == Width)
            && (Height is null || head?.Height == Height)
            && (MipCount is null || head?.MipCount == MipCount);
    }
}

internal readonly record struct ResearchAsset(
    AssetEntry? Entry,
    MaterialEntry? Material = null,
    AudioEntry? Audio = null,
    SkeletonEntry? Skeleton = null)
{
    internal AssetTypes Type => Entry?.ClassHash switch
    {
        AssetClass.Bitmap => AssetTypes.Texture,
        AssetClass.Mesh => AssetTypes.Mesh,
        AssetClass.Skin => AssetTypes.Skin,
        AssetClass.Animation => AssetTypes.Animation,
        _ => Audio is not null
            ? AssetTypes.Audio
            : Skeleton is not null ? AssetTypes.Skeleton : AssetTypes.Material,
    };

    internal ulong Hash => Entry?.NameHash ?? Material?.NameHash
        ?? Skeleton?.NameHash ?? Audio?.Id ?? 0;

    internal string HashText => Audio is { } audio
        ? $"0x{audio.Id:X8}"
        : $"0x{Hash:X16}";

    internal string Path => Entry?.ArchivePath ?? Material?.ArchivePath
        ?? Skeleton?.ArchivePath ?? Audio?.PackPath ?? "";

    internal string Archive => Audio is { } audio
        ? audio.PackName
        : System.IO.Path.GetFileName(Path);

    internal string Body => Entry?.BodyArchivePath ?? Material?.ArchivePath
        ?? Skeleton?.ArchivePath ?? Audio?.PackPath ?? "";

    internal long Offset => Entry?.Row.BodyOffset ?? Material?.Offset
        ?? Skeleton?.Offset ?? Audio?.Offset ?? 0;

    internal TextureEntry? Texture =>
        Entry is { IsPreviewable: true, Texture: { } texture } ? texture : null;

    internal string Status => Type switch
    {
        AssetTypes.Audio => "Available",
        AssetTypes.Skeleton => "Indexed",
        AssetTypes.Animation => Entry?.BodyAvailable == false ? "Unavailable" : "Available",
        _ => Entry switch
        {
            { BodyAvailable: false } => "Unavailable",
            { IsBitmap: true, IsPreviewable: false } => "Unsupported",
            null => "Indexed",
            _ => "Available",
        },
    };

    internal string TypeName => Type switch
    {
        AssetTypes.Texture => "Texture",
        AssetTypes.Mesh => "Mesh",
        AssetTypes.Skin => "Skin",
        AssetTypes.Material => "Material",
        AssetTypes.Animation => "Animation",
        AssetTypes.Skeleton => "Skeleton",
        AssetTypes.Audio => "Audio",
        _ => "Asset",
    };

    internal string Summary => Audio is { } audio
        ? $"{audio.Info.Codec} · {audio.Info.Channels} ch · {audio.Info.SampleRate:N0} Hz · " +
          $"{audio.DurationSeconds:0.###} s"
        : Skeleton is { } skeleton
            ? $"{System.IO.Path.GetFileName(skeleton.ArchivePath)} · 0x{skeleton.Offset:X} · skeleton"
            : Entry?.Bitmap is { } image
                ? $"{image.Width} × {image.Height} · {image.Format.DisplayName} · {image.MipCount} mips"
                : Entry is not null ? $"{Entry.Row.CompressedSize:N0} bytes"
                : $"{Material!.TotalSize:N0} bytes";

    internal bool BodyAvailable => Type switch
    {
        AssetTypes.Audio or AssetTypes.Skeleton or AssetTypes.Material => true,
        _ => Entry?.BodyAvailable == true,
    };

    internal (AssetTypes Type, ulong Hash, string Path, string Body, long Offset, uint Language,
        uint Bank) Identity => (Type, Hash, Path, Body, Offset, Audio?.LanguageId ?? 0, Audio?.BankId ?? 0);
}

internal sealed record ResearchTarget(ResearchAsset Asset, SkinPreviewData? Owner = null, int Part = -1);

internal sealed class ResearchAssets : IDisposable
{
    private readonly MaterialCatalogSource _materials = new();
    private readonly Lazy<Task<ModelTextures?>> _textures;
    private readonly List<PreviewPipeline> _previews = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _token;
    private readonly Dictionary<string, TextureFacets> _textureFacets = new(StringComparer.Ordinal);
    private readonly object _textureFacetGate = new();
    private readonly LazyIndex<MaterialTextureIndex> _textureUses;
    private readonly LazyIndex<MaterialCodeIndex> _materialCodes;
    private readonly LazyIndex<SkinLinkIndex> _skinLinks;
    private readonly LazyIndex<SkinSkeletonIndex> _skinSkeletons;
    private Task<AudioCatalog?>? _audioTask;
    private Task? _audioDiscovery;
    private Task<SkeletonCatalog?>? _skeletonTask;
    private AudioCatalog? _audio;
    private SkeletonCatalog? _skeletons;
    private SkeletonBodyResolver? _skeletonBodies;
    private bool _audioAttempted;
    private bool _skeletonsAttempted;
    private bool _disposed;

    internal ResearchAssets(GameSession game)
    {
        Game = game;
        _token = _lifetime.Token;
        _textureUses = new LazyIndex<MaterialTextureIndex>(_token);
        _materialCodes = new LazyIndex<MaterialCodeIndex>(_token);
        _skinLinks = new LazyIndex<SkinLinkIndex>(_token);
        _skinSkeletons = new LazyIndex<SkinSkeletonIndex>(_token);
        _textures = new Lazy<Task<ModelTextures?>>(CreateModelTexturesAsync);
    }

    internal GameSession Game { get; }

    internal int LivePreviewCount => _previews.Count;

    /// <summary>
    /// One preview owner per inspection window. Each owner keeps its mesh/skin/skeleton caches
    /// across selections; the decoded model texture source remains shared by all owners. A main
    /// window and a detached preview therefore cannot cancel each other's current request.
    /// </summary>
    internal PreviewPipeline CreatePreview()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PreviewPipeline preview = new(() => _textures.Value);
        _previews.Add(preview);
        return preview;
    }

    internal void ReleasePreview(PreviewPipeline preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (_previews.Remove(preview))
        {
            preview.Dispose();
        }
    }

    internal MaterialCatalog? Materials => _materials.Catalog;
    internal string? MaterialError => _materials.CatalogError;
    internal AudioCatalog? Audio => _audio;
    internal IReadOnlyList<string> AudioPacks { get; private set; } = [];
    internal string? AudioError { get; private set; }
    internal SkeletonCatalog? Skeletons => _skeletons;
    internal string? SkeletonError { get; private set; }
    internal string? TextureUsesError => _textureUses.Error
        ?? TotalFailure(_textureUses.Value?.Failures, _textureUses.Value?.Materials ?? 0)
        ?? TotalFailure(Materials?.Failures, Materials?.Entries.Count ?? 0);
    internal string? MaterialSearchError(bool includeModels) => TextureUsesError
        ?? CatalogDiagnostic("material catalog", Materials?.Failures)
        ?? CatalogDiagnostic("material texture index", _textureUses.Value?.Failures)
        ?? (includeModels
            ? _materialCodes.Error ?? SkinLinksError
                ?? CatalogDiagnostic("material relationship index", _materialCodes.Value?.Failures)
            : null);
    internal SkinLinkIndex? SkinLinks => _skinLinks.Value;
    internal string? SkinLinksError => _skinLinks.Error
        ?? TotalFailure(_skinLinks.Value?.Failures, _skinLinks.Value?.Entries.Count ?? 0);
    internal string? SkinSkeletonsError => _skinSkeletons.Error
        ?? TotalFailure(_skinSkeletons.Value?.Failures, _skinSkeletons.Value?.Entries.Count ?? 0);

    internal IEnumerable<string> BrowseDiagnostics(AssetTypes types)
    {
        if (CatalogDiagnostic("archive catalog", Game.Catalog.Failures) is { } archives)
        {
            yield return archives;
        }

        if (types.HasFlag(AssetTypes.Material)
            && (MaterialError ?? CatalogDiagnostic("material catalog", Materials?.Failures)) is { } materials)
        {
            yield return materials;
        }

        if (types.HasFlag(AssetTypes.Skeleton)
            && (SkeletonError ?? CatalogDiagnostic("skeleton catalog", Skeletons?.Failures)) is { } skeletons)
        {
            yield return skeletons;
        }

        if (types.HasFlag(AssetTypes.Audio)
            && (AudioError ?? CatalogDiagnostic("audio catalog", Audio?.Failures)) is { } audio)
        {
            yield return audio;
        }
    }

    internal static string? CatalogDiagnostic(
        string catalog, IReadOnlyList<CatalogFailure>? failures)
    {
        CatalogFailure? first = null;
        int count = 0;
        if (failures is not null)
        {
            foreach (CatalogFailure failure in failures)
            {
                if (failure.Kind != CatalogFailureKind.Skipped)
                {
                    first ??= failure;
                    count++;
                }
            }
        }

        return first is null ? null : $"{catalog} incomplete ({count:N0}): {first.Message}";
    }

    private static string? TotalFailure(
        IReadOnlyList<CatalogFailure>? failures,
        int loaded) =>
        loaded == 0 ? CatalogDiagnostic("dependency index", failures) : null;

    internal TextureFacets GetTextureFacets(string? scope)
    {
        string key = scope ?? string.Empty;
        lock (_textureFacetGate)
        {
            if (_textureFacets.TryGetValue(key, out TextureFacets? cached))
            {
                return cached;
            }
        }

        TextureFacets built = TextureFacets.Build(Game.Catalog.Entries, scope);
        lock (_textureFacetGate)
        {
            if (_textureFacets.TryGetValue(key, out TextureFacets? raced))
            {
                return raced;
            }

            _textureFacets.Add(key, built);
            return built;
        }
    }

    internal Task<MaterialCatalog?> LoadMaterialsAsync(IProgress<CatalogProgress>? progress = null) =>
        _materials.EnsureAsync(Game, progress);

    internal Task<AudioCatalog?> LoadAudioAsync(IProgress<CatalogProgress>? progress = null) =>
        _audioTask ??= LoadAudioCoreAsync(progress);

    internal Task DiscoverAudioAsync() => _audioDiscovery ??= DiscoverAudioCoreAsync();

    private async Task DiscoverAudioCoreAsync()
    {
        try
        {
            IReadOnlyList<string> paths = await Task.Run(
                () => AudioCatalog.DiscoverPacks(Game.Profile, _token), _token);
            if (!_disposed)
            {
                AudioPacks = paths;
            }
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (ReadFault(error))
        {
            // The audio index reports discovery failures through the usual catalog diagnostics.
        }
    }

    internal Task<SkeletonCatalog?> LoadSkeletonsAsync(IProgress<CatalogProgress>? progress = null) =>
        _skeletonTask ??= LoadSkeletonsCoreAsync(progress);

    internal async Task<SkeletonBodyResolution?> ResolveSkeletonAsync(
        ulong root,
        CancellationToken cancellationToken)
    {
        SkeletonCatalog? catalog = await LoadSkeletonsAsync();
        if (catalog is null || _disposed)
        {
            return null;
        }

        SkeletonBodyResolver resolver = _skeletonBodies ??= new SkeletonBodyResolver(catalog.Entries);
        return await Task.Run(() => resolver.Resolve(root, cancellationToken), cancellationToken);
    }

    internal Task<MaterialTextureIndex?> LoadTextureUsesAsync(
        IProgress<CatalogProgress>? progress = null) =>
        _textureUses.EnsureAsync(() => LoadTextureUsesCoreAsync(progress));

    internal Task<MaterialCodeIndex?> LoadMaterialCodesAsync() =>
        _materialCodes.EnsureAsync(LoadMaterialCodesCoreAsync);

    internal Task<SkinLinkIndex?> LoadSkinLinksAsync(IProgress<CatalogProgress>? progress = null) =>
        _skinLinks.EnsureAsync(() => LoadSkinLinksCoreAsync(progress));

    internal Task<SkinSkeletonIndex?> LoadSkinSkeletonsAsync(
        IProgress<CatalogProgress>? progress = null) =>
        _skinSkeletons.EnsureAsync(() => LoadSkinSkeletonsCoreAsync(progress));

    internal async Task PrepareAsync(AssetTypes types, IProgress<CatalogProgress>? progress = null)
    {
        if (types.HasFlag(AssetTypes.Material))
        {
            await LoadMaterialsAsync(progress);
        }

        if (types.HasFlag(AssetTypes.Audio))
        {
            await LoadAudioAsync(progress);
        }

        if (types.HasFlag(AssetTypes.Skeleton))
        {
            await LoadSkeletonsAsync(progress);
        }
    }

    internal bool IsPrepared(AssetTypes types) =>
        (!types.HasFlag(AssetTypes.Material) || Materials is not null)
        && (!types.HasFlag(AssetTypes.Audio) || _audioAttempted)
        && (!types.HasFlag(AssetTypes.Skeleton) || _skeletonsAttempted);

    private async Task<ModelTextures?> CreateModelTexturesAsync()
    {
        MaterialCatalog? catalog = await LoadMaterialsAsync();
        return catalog is null || _disposed ? null : await Task.Run(
            () => new ModelTextures(Game.Catalog, catalog, Game.BitmapBodies), _token);
    }

    private async Task<AudioCatalog?> LoadAudioCoreAsync(IProgress<CatalogProgress>? progress)
    {
        try
        {
            AudioCatalog? catalog = await Task.Run(
                () => AudioCatalog.Load(Game.Profile, progress, _token), _token);
            if (_disposed)
            {
                return null;
            }

            _audio = catalog;
            return catalog;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (ReadFault(error))
        {
            AudioError = error.Message;
            return null;
        }
        finally
        {
            _audioAttempted = true;
        }
    }

    private async Task<SkeletonCatalog?> LoadSkeletonsCoreAsync(IProgress<CatalogProgress>? progress)
    {
        try
        {
            SkeletonCatalog? catalog = await Task.Run(
                () => SkeletonCatalog.Load(Game.Profile, false, progress, _token),
                _token);
            if (_disposed)
            {
                return null;
            }

            _skeletons = catalog;
            return catalog;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (ReadFault(error))
        {
            SkeletonError = error.Message;
            return null;
        }
        finally
        {
            _skeletonsAttempted = true;
        }
    }

    private async Task<MaterialTextureIndex?> LoadTextureUsesCoreAsync(
        IProgress<CatalogProgress>? progress)
    {
        MaterialCatalog? catalog = await LoadMaterialsAsync(progress);
        if (_disposed)
        {
            return null;
        }

        if (catalog is null)
        {
            throw new IOException(MaterialError ?? "Material index unavailable.");
        }

        MaterialTextureIndex index = await Task.Run(
            () => MaterialTextureIndex.Load(catalog, progress, _token),
            _token);
        return _disposed ? null : index;
    }

    private async Task<MaterialCodeIndex?> LoadMaterialCodesCoreAsync()
    {
        MaterialTextureIndex? textures = await LoadTextureUsesAsync();
        if (_disposed || textures is null || Materials is not { } materials)
        {
            return null;
        }

        SkinLinkIndex? skins = textures.Codes.Count == 0 ? null : await LoadSkinLinksAsync();
        MaterialCodeIndex index = await Task.Run(
            () => MaterialCodeIndex.Build(Game.Catalog, materials, textures, skins, _token), _token);
        return _disposed ? null : index;
    }

    private async Task<SkinLinkIndex?> LoadSkinLinksCoreAsync(IProgress<CatalogProgress>? progress)
    {
        SkinLinkIndex index = await Task.Run(
            () => SkinLinkIndex.Load(Game.Catalog, progress, _token), _token);
        return _disposed ? null : index;
    }

    private async Task<SkinSkeletonIndex?> LoadSkinSkeletonsCoreAsync(
        IProgress<CatalogProgress>? progress)
    {
        SkinSkeletonIndex index = await Task.Run(
            () => SkinSkeletonIndex.Load(Game.Catalog, progress, _token),
            _token);
        return _disposed ? null : index;
    }

    internal Func<string?, string, AssetTypes, TextureFilter, ResearchAsset[]>? FindForTest
    {
        get;
        set;
    }

    internal ResearchAsset[] Find(string? scope, string query, AssetTypes types, TextureFilter filter)
    {
        if (FindForTest is { } find)
        {
            return find(scope, query, types, filter);
        }

        AssetSearchQuery search = AssetSearchQuery.Parse(query);
        MaterialCodeSlots[] codeSlots = search.CanMatchMaterialCode && _textureUses.Value is { } references
            && (types & (AssetTypes.Material | AssetTypes.Texture)) != 0
            ? references.ByCode.Where(pair => MatchesCode(pair.Key)).Select(pair => pair.Value).ToArray() : [];
        HashSet<MaterialEntry> materialMatches = codeSlots.SelectMany(match => match.Materials).ToHashSet();
        HashSet<ulong> textureMatches = codeSlots.SelectMany(match => match.TextureHashes).ToHashSet();
        HashSet<AssetEntry> modelMatches = search.CanMatchMaterialCode && _materialCodes.Value is { } index
            && (types & (AssetTypes.Mesh | AssetTypes.Skin)) != 0
            ? index.ByCode.Where(pair => MatchesCode(pair.Key)).SelectMany(pair => pair.Value).ToHashSet() : [];

        bool MatchesCode(string code) => code.Contains(search.Text, StringComparison.OrdinalIgnoreCase);
        AssetCatalog data = Game.Catalog;
        MaterialCatalog? materials = Materials;
        IEnumerable<ResearchAsset> entries = data.Entries
            .Where(entry => entry.ClassHash is AssetClass.Bitmap or AssetClass.Mesh
                or AssetClass.Skin or AssetClass.Animation)
            .Select(entry => new ResearchAsset(entry));
        if (types.HasFlag(AssetTypes.Material) && materials is not null)
        {
            entries = entries.Concat(materials.Entries.Select(entry => new ResearchAsset(null, entry)));
        }

        if (types.HasFlag(AssetTypes.Audio) && _audio is { } audio)
        {
            entries = entries.Concat(audio.Entries.Select(entry => new ResearchAsset(null, null, entry)));
        }

        if (types.HasFlag(AssetTypes.Skeleton) && _skeletons is { } skeletons)
        {
            entries = entries.Concat(skeletons.Entries.Select(entry => new ResearchAsset(
                null, null, null, entry)));
        }

        return entries.Where(asset => types.HasFlag(asset.Type) &&
                filter.Matches(asset) &&
                ArchiveScope.Contains(asset.Path, scope) &&
                (asset.Entry is { } row && (row.IsBitmap ? textureMatches.Contains(row.NameHash) : modelMatches.Contains(row))
                    || asset.Material is { } material && materialMatches.Contains(material)
                    || search.Matches(asset)))
            .DistinctBy(asset => asset.Identity)
            .ToArray();
    }

    internal IReadOnlyList<MaterialTextureUse> TextureUsedBy(ulong textureHash) =>
        _textureUses.Value?.ByTexture.GetValueOrDefault(textureHash) ?? [];

    internal IReadOnlyList<SkinLinkEntry> MeshUsedBy(ulong meshHash) =>
        _skinLinks.Value?.ByMesh.GetValueOrDefault(meshHash) ?? [];

    internal IReadOnlyList<SkinSkeletonUse> SkeletonUsedBy(ulong skeletonRoot) =>
        _skinSkeletons.Value?.BySkeleton.GetValueOrDefault(skeletonRoot) ?? [];

    internal int CountTextureCandidates(ulong hash) =>
        Game.AssetLookup.TextureCopies(hash).Count;

    internal async Task<MaterialSlotResolution> ResolveSlotAsync(
        MaterialSlot slot,
        TextureOccurrence? chosen,
        CancellationToken cancellationToken)
    {
        TextureOccurrence[] candidates = Game.AssetLookup.TextureCopies(slot.TextureHash)
            .Select(row => new TextureOccurrence(
                row.NameHash, row.ArchivePath, row.BodyArchivePath, row.Row.BodyOffset,
                row.Bitmap!, row.Revision)
            {
                Extent = row.Row.CompressedSize,
            })
            .ToArray();
        MaterialCopyEvidence? evidence = null;
        if (candidates.Length > 1)
        {
            // Body equivalence can decompress and compare several bitmaps.
            // Keep it off the UI thread and verify revisions before the
            // chooser is allowed to auto-select an equivalence representative.
            (BodyOccurrenceResolution Resolution, bool Verified) resolved =
                await Task.Run(
                    () =>
                    {
                        BodyOccurrenceResolution resolution =
                            Game.BitmapBodies.Resolve(slot.TextureHash, cancellationToken);
                        bool verified = resolution.Kind == BodyOccurrenceKind.Equivalent
                            && !resolution.HasRejectedCandidates
                            && resolution.AcceptedRows.Count > 0
                            && resolution.AcceptedRows.All(
                                row => row.Revision is { } revision
                                    && TextureSource.IsVerifiedCurrent(
                                        row.BodyArchivePath, revision));
                        return (resolution, verified);
                    },
                    cancellationToken);
            evidence = new MaterialCopyEvidence(
                resolved.Resolution, resolved.Verified);
        }

        return MaterialCopyResolver.Resolve(
            slot,
            candidates,
            chosen is null ? null : BrowserKeys.Texture(chosen),
            chosen is not null,
            evidence);
    }

    internal AssetEntry? FindTexture(TextureOccurrence target) =>
        Game.AssetLookup.FindTexture(target.Hash, target.ArchivePath, target.BodyArchivePath, target.BodyOffset);

    internal AssetEntry? FindSkin(ulong hash, string archivePath, string bodyArchivePath, long offset) =>
        Game.AssetLookup.FindSkin(hash, archivePath, bodyArchivePath, offset);

    /// <summary>
    /// One bounded material thumbnail. A diffuse/albedo slot is preferred; if
    /// none resolves, slots are tried in index order. A hash with differing
    /// physical bodies or a rejected equivalence set publishes nothing rather
    /// than choosing an occurrence by archive order.
    /// </summary>
    internal Bitmap? RenderMaterialThumbnail(MaterialEntry entry, Action<string> diagnostic)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(diagnostic);
        try
        {
            using FileStream stream = new(
                entry.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            MaterialData material = MaterialDecoder.Read(stream, entry);
            foreach (MaterialSlot slot in ThumbnailSlots(material))
            {
                if (!TryThumbnailOccurrence(slot.TextureHash, diagnostic, out AssetEntry? row)
                    || row is not { Bitmap: { } head })
                {
                    continue;
                }

                if (!TextureDecoder.CanDecodeMip0(head))
                {
                    string reason = TextureDecoder.PreviewLimitation(head)
                        ?? "the texture layout is not previewable";
                    diagnostic(
                        $"slot {slot.Index} texture 0x{slot.TextureHash:X16}: {reason}");
                    continue;
                }

                TextureEntry texture = new(row.BodyArchivePath, row.Row, head)
                {
                    Revision = row.Revision,
                };
                Bitmap? image = null;
                try
                {
                    image = TextureThumbnails.Produce(texture, 128, 96);
                    MaterialDecoder.RequireCurrent(entry);
                    return image;
                }
                catch (Exception error) when (error is InvalidDataException
                    or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    image?.Dispose();
                    diagnostic(
                        $"slot {slot.Index} texture 0x{slot.TextureHash:X16}: {error.Message}");
                }
            }

            diagnostic("No supported texture occurrence could be decoded for this material.");
            return null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            diagnostic(error.Message);
            return null;
        }
    }

    private bool TryThumbnailOccurrence(
        ulong hash,
        Action<string> diagnostic,
        out AssetEntry? row)
    {
        row = null;
        IReadOnlyList<AssetEntry> copies = Game.AssetLookup.TextureCopies(hash);
        if (copies.Count == 0)
        {
            diagnostic($"texture 0x{hash:X16} is not in the catalog.");
            return false;
        }

        if (copies.Count == 1)
        {
            row = copies[0];
            return Available(row, hash, diagnostic);
        }

        BodyOccurrenceResolution resolution = Game.BitmapBodies.Resolve(hash, Game.Token);
        if (resolution.Kind == BodyOccurrenceKind.Equivalent
            && !resolution.HasRejectedCandidates
            && resolution.RepresentativeRow is { } equivalent)
        {
            row = equivalent;
            return Available(row, hash, diagnostic);
        }

        if (resolution.Kind == BodyOccurrenceKind.Single
            && !resolution.IsFallback
            && resolution.RepresentativeRow is { } single)
        {
            row = single;
            return Available(row, hash, diagnostic);
        }

        diagnostic(
            resolution.Kind == BodyOccurrenceKind.Ambiguous
                ? $"texture 0x{hash:X16} has differing physical bodies; no occurrence was selected."
                : $"texture 0x{hash:X16} has no fully verified body.");
        return false;
    }

    private static bool Available(
        AssetEntry row,
        ulong hash,
        Action<string> diagnostic)
    {
        if (row.BodyAvailable && row.Bitmap is not null)
        {
            return true;
        }

        diagnostic(
            $"texture 0x{hash:X16} is unavailable: "
            + (row.BodyError ?? "no parsed bitmap header."));
        return false;
    }

    private static IEnumerable<MaterialSlot> ThumbnailSlots(MaterialData material) =>
        material.Slots
            .Where(slot => IsColorRole(slot.Role.Binding))
            .OrderBy(slot => slot.Index)
            .Concat(material.Slots
                .Where(slot => !IsColorRole(slot.Role.Binding))
                .OrderBy(slot => slot.Index))
            .DistinctBy(slot => slot.Index);

    private static bool IsColorRole(string binding) =>
        binding.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)
        || binding.Contains("Albedo", StringComparison.OrdinalIgnoreCase);

    internal static Bitmap Decode(TextureEntry texture, int mip, CancellationToken token)
    {
        TextureSource.RequireCurrent(texture);
        Bitmap bitmap = PreviewBitmap.Decode(texture, mip, token).Bitmap;
        try
        {
            TextureSource.RequireCurrent(texture);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal static bool ReadFault(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException;

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _lifetime.Cancel();
            foreach (PreviewPipeline preview in _previews)
            {
                preview.Dispose();
            }

            _previews.Clear();
            _materials.Dispose();
            _lifetime.Dispose();
        }
    }
}
