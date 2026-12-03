// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.ExceptionServices;
using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;

namespace AptStudio.Desktop.Browser;

internal sealed record MeshPreviewData(
    AssetEntry Entry,
    string Key,
    string SourceKey,
    MeshSurface Surface);

internal sealed record SkinPreviewData(
    AssetEntry Entry,
    string Key,
    SkinData Skin,
    SkinBinding? Binding,
    string? BindingError,
    SkinPartRow[] Parts,
    MeshGeometry?[] Geometries,
    MeshSurface?[] Surfaces,
    IReadOnlyList<ulong>[] Packets);

internal sealed record SkeletonPreviewData(
    SkeletonEntry Entry,
    string Key,
    SkeletonData Data);

internal enum PreviewLoadStatus
{
    Loaded,
    Reused,
    Canceled,
    Failed,
}

internal sealed record PreviewLoad<T>(
    PreviewLoadStatus Status,
    T? Value,
    Exception? Error)
{
    internal bool IsCurrent => Status is PreviewLoadStatus.Loaded or PreviewLoadStatus.Reused;
}

internal sealed record PreviewTextureOutcome(
    bool IsCurrent,
    bool Resolved,
    ModelTextureSet? Textures,
    Exception? Error);

/// <summary>
/// Owner-thread-affine lifecycle for the three detail previews. It owns request authority,
/// cancellation scopes, the last accepted preview data and mesh/skin texture request state; the
/// form supplies the model-texture provider, WinForms controls, navigation and presentation.
/// Public members and result application are expected on the UI thread. Authority changes
/// precede cancellation callbacks, which may synchronously enter the pipeline again.
/// </summary>
internal sealed class PreviewPipeline : IDisposable
{
    private readonly Func<AssetEntry, CancellationToken, Task<MeshSurface>> _meshLoader;
    private readonly Func<
        AssetEntry,
        string,
        IReadOnlyDictionary<ulong, AssetEntry>,
        CancellationToken,
        Task<SkinPreviewData>> _skinLoader;
    private readonly Func<SkeletonEntry, CancellationToken, Task<SkeletonData>> _skeletonLoader;
    private readonly Func<Task<ModelTextures?>> _ensureModelTextures;
    private CancellationScope? _meshScope;
    private MeshPreviewData? _mesh;
    private CancellationScope? _meshTextureScope;
    private string? _meshTexturePendingKey;
    private string? _meshTextureResolvedKey;
    private ModelTextureSet? _meshTextureSet;

    private CancellationScope? _skinScope;
    private SkinPreviewData? _skin;
    private CancellationScope? _skinTextureScope;
    private string? _skinTexturePendingKey;
    private string? _skinTextureResolvedKey;
    private ModelTextureSet? _skinTextureSet;

    private CancellationScope? _skeletonScope;
    private SkeletonPreviewData? _skeleton;

    private bool _disposed;

    internal PreviewPipeline(
        Func<Task<ModelTextures?>>? ensureModelTextures = null,
        Func<AssetEntry, CancellationToken, Task<MeshSurface>>? meshLoader = null,
        Func<
            AssetEntry,
            string,
            IReadOnlyDictionary<ulong, AssetEntry>,
            CancellationToken,
            Task<SkinPreviewData>>? skinLoader = null,
        Func<SkeletonEntry, CancellationToken, Task<SkeletonData>>? skeletonLoader = null)
    {
        _ensureModelTextures = ensureModelTextures
            ?? (static () => Task.FromResult<ModelTextures?>(null));
        _meshLoader = meshLoader
            ?? (static (entry, token) => Task.Run(
                () => MeshBodyLoader.ReadSurface(entry), token));
        _skinLoader = skinLoader
            ?? SkinPreviewReader.ReadAsync;
        _skeletonLoader = skeletonLoader
            ?? (static (entry, token) => Task.Run(
                () =>
                {
                    using FileStream stream = new(
                        entry.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    return SkeletonDecoder.Read(stream, entry.ArchivePath, entry.Hit);
                },
                token));
    }

    internal MeshPreviewData? CurrentMesh => _mesh;

    internal SkinPreviewData? CurrentSkin => _skin;

    internal bool TryGetMesh(string key, string sourceKey, out MeshPreviewData mesh)
    {
        MeshPreviewData? current = _mesh;
        CancellationScope? scope = _meshScope;
        if (!_disposed
            && current is not null
            && scope is not null
            && !scope.Token.IsCancellationRequested
            && current.Key.Equals(key, StringComparison.Ordinal)
            && current.SourceKey.Equals(sourceKey, StringComparison.Ordinal))
        {
            mesh = current;
            return true;
        }

        mesh = null!;
        return false;
    }

    internal bool TryGetSkin(string key, out SkinPreviewData skin)
    {
        SkinPreviewData? current = _skin;
        CancellationScope? scope = _skinScope;
        if (!_disposed
            && current is not null
            && scope is not null
            && !scope.Token.IsCancellationRequested
            && current.Key.Equals(key, StringComparison.Ordinal))
        {
            skin = current;
            return true;
        }

        skin = null!;
        return false;
    }

    internal bool TryGetSkeleton(string key, out SkeletonPreviewData skeleton)
    {
        SkeletonPreviewData? current = _skeleton;
        CancellationScope? scope = _skeletonScope;
        if (!_disposed
            && current is not null
            && scope is not null
            && !scope.Token.IsCancellationRequested
            && current.Key.Equals(key, StringComparison.Ordinal))
        {
            skeleton = current;
            return true;
        }

        skeleton = null!;
        return false;
    }

    internal Task<PreviewLoad<MeshPreviewData>> LoadMeshAsync(
        AssetEntry entry,
        string sourceKey)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(sourceKey);

        string key = BrowserKeys.Mesh(entry);
        if (TryGetMesh(key, sourceKey, out MeshPreviewData mesh))
        {
            return Task.FromResult(new PreviewLoad<MeshPreviewData>(
                PreviewLoadStatus.Reused, mesh, null));
        }

        CancellationScope scope = new();
        CancellationScope? previous = DetachMesh();
        return TryStartReplacement(ref _meshScope, scope, previous)
            ? LoadMeshCoreAsync(entry, key, sourceKey, scope)
            : CanceledLoad<MeshPreviewData>();
    }

    internal Task<PreviewLoad<SkinPreviewData>> LoadSkinAsync(
        AssetEntry entry,
        IReadOnlyDictionary<ulong, AssetEntry> meshRows)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(meshRows);

        string key = BrowserKeys.Skin(entry);
        if (TryGetSkin(key, out SkinPreviewData skin))
        {
            return Task.FromResult(new PreviewLoad<SkinPreviewData>(
                PreviewLoadStatus.Reused, skin, null));
        }

        CancellationScope scope = new();
        CancellationScope? previous = DetachSkin();
        return TryStartReplacement(ref _skinScope, scope, previous)
            ? LoadSkinCoreAsync(entry, key, meshRows, scope)
            : CanceledLoad<SkinPreviewData>();
    }

    internal Task<PreviewLoad<SkeletonPreviewData>> LoadSkeletonAsync(SkeletonEntry entry)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(entry);

        string key = BrowserKeys.Skeleton(entry);
        if (TryGetSkeleton(key, out SkeletonPreviewData skeleton))
        {
            return Task.FromResult(new PreviewLoad<SkeletonPreviewData>(
                PreviewLoadStatus.Reused, skeleton, null));
        }

        CancellationScope scope = new();
        CancellationScope? previous = DetachSkeleton();
        return TryStartReplacement(ref _skeletonScope, scope, previous)
            ? LoadSkeletonCoreAsync(entry, key, scope)
            : CanceledLoad<SkeletonPreviewData>();
    }

    internal bool NeedsMeshTextures(string textureKey)
    {
        ArgumentNullException.ThrowIfNull(textureKey);
        return _mesh is not null
            && _meshScope is { Token.IsCancellationRequested: false }
            && !textureKey.Equals(_meshTextureResolvedKey, StringComparison.Ordinal)
            && !textureKey.Equals(_meshTexturePendingKey, StringComparison.Ordinal);
    }

    internal bool NeedsSkinTextures(string textureKey)
    {
        ArgumentNullException.ThrowIfNull(textureKey);
        return _skin is not null
            && _skinScope is { Token.IsCancellationRequested: false }
            && !textureKey.Equals(_skinTextureResolvedKey, StringComparison.Ordinal)
            && !textureKey.Equals(_skinTexturePendingKey, StringComparison.Ordinal);
    }

    internal async Task<PreviewTextureOutcome> ResolveMeshTexturesAsync(
        MeshPreviewData mesh,
        string textureKey,
        Func<CancellationToken, Task<ModelSurfaceContext?>> contextFactory)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(textureKey);
        ArgumentNullException.ThrowIfNull(contextFactory);

        if (!ReferenceEquals(_mesh, mesh) || _meshScope is null)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }

        CancellationScope owner = _meshScope;
        if (owner.Token.IsCancellationRequested)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }

        if (textureKey.Equals(_meshTexturePendingKey, StringComparison.Ordinal))
        {
            return new PreviewTextureOutcome(true, false, null, null);
        }

        if (textureKey.Equals(_meshTextureResolvedKey, StringComparison.Ordinal))
        {
            return new PreviewTextureOutcome(true, true, _meshTextureSet, null);
        }

        CancellationScope scope = new();
        CancellationScope? previous = _meshTextureScope;
        _meshTextureScope = scope;
        _meshTexturePendingKey = textureKey;
        _meshTextureResolvedKey = null;
        _meshTextureSet = null;
        owner.Retain();
        try
        {
            using CancellationTokenRegistration registration = LinkTexture(owner, scope);
            previous?.Cancel();
            if (!IsCurrentMeshTexture(owner, scope))
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            ModelSurfaceContext? context = await contextFactory(scope.Token);
            if (!IsCurrentMeshTexture(owner, scope))
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            if (context is null)
            {
                _meshTextureResolvedKey = textureKey;
                _meshTextureSet = null;
                return new PreviewTextureOutcome(true, true, null, null);
            }

            ModelTextures? resolver = await _ensureModelTextures();
            if (!IsCurrentMeshTexture(owner, scope))
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            if (resolver is null)
            {
                return new PreviewTextureOutcome(true, false, null, null);
            }

            ModelTextureSet set = await Task.Run(
                () => resolver.ResolveAll([context], scope.Token),
                scope.Token);
            if (!IsCurrentMeshTexture(owner, scope))
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            _meshTextureResolvedKey = textureKey;
            _meshTextureSet = set;
            return new PreviewTextureOutcome(true, true, set, null);
        }
        catch (OperationCanceledException)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            bool current = IsCurrentMeshTexture(owner, scope);
            return new PreviewTextureOutcome(current, false, null, current ? ex : null);
        }
        finally
        {
            if (ReferenceEquals(_meshTextureScope, scope))
            {
                DetachMeshTextures();
            }

            try
            {
                scope.Release();
            }
            finally
            {
                owner.Release();
            }
        }
    }

    internal async Task<PreviewTextureOutcome> ResolveSkinTexturesAsync(
        SkinPreviewData skin,
        string textureKey,
        IReadOnlyList<ModelSurfaceContext> contexts)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(skin);
        ArgumentNullException.ThrowIfNull(textureKey);
        ArgumentNullException.ThrowIfNull(contexts);

        bool hasContexts = contexts.Count != 0;
        if (!ReferenceEquals(_skin, skin) || _skinScope is null)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }

        CancellationScope owner = _skinScope;
        if (owner.Token.IsCancellationRequested)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }

        if (hasContexts && textureKey.Equals(_skinTexturePendingKey, StringComparison.Ordinal))
        {
            return new PreviewTextureOutcome(true, false, null, null);
        }

        if (hasContexts && textureKey.Equals(_skinTextureResolvedKey, StringComparison.Ordinal))
        {
            return new PreviewTextureOutcome(true, true, _skinTextureSet, null);
        }

        CancellationScope scope = new();
        CancellationScope? previous = _skinTextureScope;
        _skinTextureScope = scope;
        _skinTexturePendingKey = textureKey;
        _skinTextureResolvedKey = null;
        _skinTextureSet = null;
        owner.Retain();
        try
        {
            using CancellationTokenRegistration registration = LinkTexture(owner, scope);
            previous?.Cancel();
            if (!IsCurrentSkinTexture(owner, scope))
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            if (!hasContexts)
            {
                _skinTextureResolvedKey = textureKey;
                return new PreviewTextureOutcome(true, true, null, null);
            }

            ModelTextures? resolver = await _ensureModelTextures();
            if (!IsCurrentSkinTexture(owner, scope))
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            if (resolver is null)
            {
                return new PreviewTextureOutcome(true, false, null, null);
            }

            ModelTextureSet set = await Task.Run(
                () => resolver.ResolveAll(contexts, scope.Token),
                scope.Token);
            if (!IsCurrentSkinTexture(owner, scope))
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            _skinTextureResolvedKey = textureKey;
            _skinTextureSet = set;
            return new PreviewTextureOutcome(true, true, set, null);
        }
        catch (OperationCanceledException)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            bool current = IsCurrentSkinTexture(owner, scope);
            return new PreviewTextureOutcome(current, false, null, current ? ex : null);
        }
        finally
        {
            if (ReferenceEquals(_skinTextureScope, scope))
            {
                DetachSkinTextures();
            }

            try
            {
                scope.Release();
            }
            finally
            {
                owner.Release();
            }
        }
    }

    internal Task<IReadOnlyList<ulong>?> ReadSkinPartPacketsAsync(
        AssetEntry entry,
        int part,
        IReadOnlyDictionary<ulong, AssetEntry> meshRows)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(meshRows);
        return SkinPreviewReader.ReadPartPacketsAsync(entry, part, meshRows);
    }

    internal void PauseMesh()
    {
        if (_mesh is null)
        {
            CancelAndRelease(DetachMesh());
        }
        else
        {
            DetachMeshTextures()?.Cancel();
        }
    }

    internal void PauseSkin()
    {
        if (_skin is null)
        {
            CancelAndRelease(DetachSkin());
        }
        else
        {
            DetachSkinTextures()?.Cancel();
        }
    }

    internal void PauseSkeleton()
    {
        if (_skeleton is null)
        {
            CancellationScope? scope = DetachSkeleton();
            CancelAndRelease(scope);
        }
    }

    /// <summary>Cancels the preview scopes present at entry without dropping loaded data.</summary>
    internal void CancelAll()
    {
        CancellationScope? mesh = _meshScope;
        CancellationScope? skin = _skinScope;
        CancellationScope? skeleton = _skeletonScope;
        DetachMeshTextures();
        DetachSkinTextures();

        Exception? firstFault = null;
        CancelDetached(mesh, ref firstFault);
        CancelDetached(skin, ref firstFault);
        CancelDetached(skeleton, ref firstFault);
        if (firstFault is not null)
        {
            ExceptionDispatchInfo.Capture(firstFault).Throw();
        }
    }

    /// <summary>
    /// Detaches every preview authority, then cancels it. Detaching first keeps a cancellation
    /// callback from observing the old request as current. Idempotent.
    /// </summary>
    internal void Reset()
    {
        CancellationScope? mesh = DetachMesh();
        CancellationScope? skin = DetachSkin();
        CancellationScope? skeleton = DetachSkeleton();

        Exception? firstFault = null;
        CancelDetached(mesh, ref firstFault);
        ReleaseDetached(mesh, ref firstFault);
        CancelDetached(skin, ref firstFault);
        ReleaseDetached(skin, ref firstFault);
        CancelDetached(skeleton, ref firstFault);
        ReleaseDetached(skeleton, ref firstFault);

        if (firstFault is not null)
        {
            ExceptionDispatchInfo.Capture(firstFault).Throw();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Reset();
    }

    private async Task<PreviewLoad<MeshPreviewData>> LoadMeshCoreAsync(
        AssetEntry entry,
        string key,
        string sourceKey,
        CancellationScope scope)
    {
        bool keepOwner = false;
        try
        {
            MeshSurface surface = await _meshLoader(entry, scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            if (_disposed || !ReferenceEquals(_meshScope, scope))
            {
                return new PreviewLoad<MeshPreviewData>(
                    PreviewLoadStatus.Canceled, null, null);
            }

            MeshPreviewData mesh = new(entry, key, sourceKey, surface);
            _mesh = mesh;
            keepOwner = true;
            return new PreviewLoad<MeshPreviewData>(
                PreviewLoadStatus.Loaded, mesh, null);
        }
        catch (OperationCanceledException)
        {
            return new PreviewLoad<MeshPreviewData>(
                PreviewLoadStatus.Canceled, null, null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            bool current = ReferenceEquals(_meshScope, scope) && !scope.Token.IsCancellationRequested;
            return new PreviewLoad<MeshPreviewData>(
                current ? PreviewLoadStatus.Failed : PreviewLoadStatus.Canceled,
                null,
                current ? ex : null);
        }
        finally
        {
            scope.Release();
            if (!keepOwner && ReferenceEquals(_meshScope, scope))
            {
                _meshScope = null;
                _mesh = null;
                scope.Release();
            }
        }
    }

    private async Task<PreviewLoad<SkinPreviewData>> LoadSkinCoreAsync(
        AssetEntry entry,
        string key,
        IReadOnlyDictionary<ulong, AssetEntry> meshRows,
        CancellationScope scope)
    {
        bool keepOwner = false;
        try
        {
            SkinPreviewData skin = await _skinLoader(entry, key, meshRows, scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            if (_disposed || !ReferenceEquals(_skinScope, scope))
            {
                return new PreviewLoad<SkinPreviewData>(
                    PreviewLoadStatus.Canceled, null, null);
            }

            _skin = skin;
            keepOwner = true;
            return new PreviewLoad<SkinPreviewData>(
                PreviewLoadStatus.Loaded, skin, null);
        }
        catch (OperationCanceledException)
        {
            return new PreviewLoad<SkinPreviewData>(
                PreviewLoadStatus.Canceled, null, null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            bool current = ReferenceEquals(_skinScope, scope) && !scope.Token.IsCancellationRequested;
            return new PreviewLoad<SkinPreviewData>(
                current ? PreviewLoadStatus.Failed : PreviewLoadStatus.Canceled,
                null,
                current ? ex : null);
        }
        finally
        {
            scope.Release();
            if (!keepOwner && ReferenceEquals(_skinScope, scope))
            {
                _skinScope = null;
                _skin = null;
                scope.Release();
            }
        }
    }

    private async Task<PreviewLoad<SkeletonPreviewData>> LoadSkeletonCoreAsync(
        SkeletonEntry entry,
        string key,
        CancellationScope scope)
    {
        bool keepOwner = false;
        try
        {
            SkeletonData data = await _skeletonLoader(entry, scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            if (_disposed || !ReferenceEquals(_skeletonScope, scope))
            {
                return new PreviewLoad<SkeletonPreviewData>(
                    PreviewLoadStatus.Canceled, null, null);
            }

            SkeletonPreviewData skeleton = new(entry, key, data);
            _skeleton = skeleton;
            keepOwner = true;
            return new PreviewLoad<SkeletonPreviewData>(
                PreviewLoadStatus.Loaded, skeleton, null);
        }
        catch (OperationCanceledException)
        {
            return new PreviewLoad<SkeletonPreviewData>(
                PreviewLoadStatus.Canceled, null, null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            bool current = ReferenceEquals(_skeletonScope, scope)
                && !scope.Token.IsCancellationRequested;
            return new PreviewLoad<SkeletonPreviewData>(
                current ? PreviewLoadStatus.Failed : PreviewLoadStatus.Canceled,
                null,
                current ? ex : null);
        }
        finally
        {
            scope.Release();
            if (!keepOwner && ReferenceEquals(_skeletonScope, scope))
            {
                _skeletonScope = null;
                _skeleton = null;
                scope.Release();
            }
        }
    }

    private bool IsCurrentMeshTexture(CancellationScope owner, CancellationScope scope) =>
        ReferenceEquals(_meshTextureScope, scope)
        && !owner.Token.IsCancellationRequested
        && ReferenceEquals(_meshScope, owner);

    private bool IsCurrentSkinTexture(CancellationScope owner, CancellationScope scope) =>
        ReferenceEquals(_skinTextureScope, scope)
        && !owner.Token.IsCancellationRequested
        && ReferenceEquals(_skinScope, owner);

    // The request owns the child and its registration. Route both cancellation paths through
    // CancellationScope so inline completion cannot dispose a source while Cancel is active.
    private static CancellationTokenRegistration LinkTexture(
        CancellationScope owner, CancellationScope scope) =>
        owner.Token.UnsafeRegister((_, _) => scope.Cancel(), null);

    private CancellationScope? DetachMesh()
    {
        CancellationScope? scope = _meshScope;
        _meshScope = null;
        _mesh = null;
        DetachMeshTextures();
        _meshTextureResolvedKey = null;
        _meshTextureSet = null;
        return scope;
    }

    private CancellationScope? DetachSkin()
    {
        CancellationScope? scope = _skinScope;
        _skinScope = null;
        _skin = null;
        DetachSkinTextures();
        _skinTextureResolvedKey = null;
        _skinTextureSet = null;
        return scope;
    }

    private CancellationScope? DetachSkeleton()
    {
        CancellationScope? scope = _skeletonScope;
        _skeletonScope = null;
        _skeleton = null;
        return scope;
    }

    private CancellationScope? DetachMeshTextures()
    {
        CancellationScope? scope = _meshTextureScope;
        _meshTextureScope = null;
        _meshTexturePendingKey = null;
        return scope;
    }

    private CancellationScope? DetachSkinTextures()
    {
        CancellationScope? scope = _skinTextureScope;
        _skinTextureScope = null;
        _skinTexturePendingKey = null;
        return scope;
    }

    // The field owns the creator reference. A reentrant change can retire it before the loader
    // starts. Only acquire a worker reference once cancellation callbacks have returned.
    private static bool TryStartReplacement(
        ref CancellationScope? current, CancellationScope replacement, CancellationScope? previous)
    {
        current = replacement;
        bool started = false;
        try
        {
            CancelAndRelease(previous);
            if (!ReferenceEquals(current, replacement) || replacement.Token.IsCancellationRequested)
            {
                return false;
            }

            replacement.Retain();
            started = true;
            return true;
        }
        finally
        {
            if (!started && ReferenceEquals(current, replacement))
            {
                current = null;
                replacement.Release();
            }
        }
    }

    private static Task<PreviewLoad<T>> CanceledLoad<T>() =>
        Task.FromResult(new PreviewLoad<T>(PreviewLoadStatus.Canceled, default, null));

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(PreviewPipeline));
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException;

    private static void CancelAndRelease(CancellationScope? scope)
    {
        Exception? firstFault = null;
        CancelDetached(scope, ref firstFault);
        ReleaseDetached(scope, ref firstFault);
        if (firstFault is not null)
        {
            ExceptionDispatchInfo.Capture(firstFault).Throw();
        }
    }

    private static void CancelDetached(CancellationScope? scope, ref Exception? firstFault)
    {
        if (scope is null)
        {
            return;
        }

        try
        {
            scope.Cancel();
        }
        catch (Exception ex)
        {
            firstFault ??= ex;
        }
    }

    private static void ReleaseDetached(CancellationScope? scope, ref Exception? firstFault)
    {
        if (scope is null)
        {
            return;
        }

        try
        {
            scope.Release();
        }
        catch (Exception ex)
        {
            firstFault ??= ex;
        }
    }
}
