// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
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
    ImmutableArray<SkinPreviewPart> Parts)
{
    public IReadOnlyList<string> Diagnostics { get; init; } = Array.Empty<string>();
}

internal sealed record SkinPreviewPart(
    SkinPartRow Row, SkinMeshPart Mesh, ImmutableArray<ulong> Packets);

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
/// cancellation scopes, the last accepted preview data and mesh/skin texture request state;
/// callers supply the model-texture provider, controls, navigation and presentation.
/// Public members and result application are expected on the UI thread. Authority changes
/// precede cancellation callbacks, which may synchronously enter the pipeline again.
/// </summary>
internal sealed class PreviewPipeline : IDisposable
{
    private readonly Func<AssetEntry, CancellationToken, Task<MeshSurface>> _meshLoader;
    private readonly Func<
        AssetEntry,
        string,
        MeshBodyResolver,
        CancellationToken,
        Task<SkinPreviewData>> _skinLoader;
    private readonly Func<SkeletonEntry, CancellationToken, Task<SkeletonData>> _skeletonLoader;
    private readonly Func<Task<ModelTextures?>> _ensureModelTextures;
    private readonly PreviewSlot<MeshPreviewData> _mesh = new();
    private readonly TextureRequest _meshTextures = new();
    private readonly PreviewSlot<SkinPreviewData> _skin = new();
    private readonly TextureRequest _skinTextures = new();
    private readonly PreviewSlot<SkeletonPreviewData> _skeleton = new();
    private bool _disposed;

    internal PreviewPipeline(
        Func<Task<ModelTextures?>>? ensureModelTextures = null,
        Func<AssetEntry, CancellationToken, Task<MeshSurface>>? meshLoader = null,
        Func<
            AssetEntry,
            string,
            MeshBodyResolver,
            CancellationToken,
            Task<SkinPreviewData>>? skinLoader = null,
        Func<SkeletonEntry, CancellationToken, Task<SkeletonData>>? skeletonLoader = null)
    {
        _ensureModelTextures = ensureModelTextures
            ?? (static () => Task.FromResult<ModelTextures?>(null));
        _meshLoader = meshLoader
            ?? (static (entry, token) => Task.Run(
                () => MeshBodyLoader.ReadSurface(entry, token), token));
        _skinLoader = skinLoader
            ?? SkinPreviewReader.ReadAsync;
        _skeletonLoader = skeletonLoader
            ?? (static (entry, token) => Task.Run(
                () =>
                {
                    using FileStream stream = new(
                        entry.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    return SkeletonDecoder.Read(stream, entry.ArchivePath, entry.Hit, token);
                },
                token));
    }

    internal MeshPreviewData? CurrentMesh => _mesh.Current;

    internal SkinPreviewData? CurrentSkin => _skin.Current;

    internal bool TryGetMesh(string key, string sourceKey, out MeshPreviewData mesh)
    {
        if (!_disposed
            && _mesh.TryGet(
                current => current.Key.Equals(key, StringComparison.Ordinal)
                    && current.SourceKey.Equals(sourceKey, StringComparison.Ordinal)
                    && ModelSource.IsCurrent(current.Entry),
                out mesh))
        {
            return true;
        }

        mesh = null!;
        return false;
    }

    internal bool TryGetSkin(string key, out SkinPreviewData skin)
    {
        if (!_disposed
            && _skin.TryGet(current => current.Key.Equals(key, StringComparison.Ordinal)
                && ModelSource.IsCurrent(current.Entry)
                && current.Parts.All(part => part.Mesh.Entry is not { } mesh || ModelSource.IsCurrent(mesh)),
                out skin))
        {
            return true;
        }

        skin = null!;
        return false;
    }

    internal bool TryGetSkeleton(string key, out SkeletonPreviewData skeleton)
    {
        if (!_disposed
            && _skeleton.TryGet(
                current => current.Key.Equals(key, StringComparison.Ordinal), out skeleton))
        {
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
        return _mesh.TryStartReplacement(scope, previous)
            ? LoadCoreAsync(_mesh, scope, async token => new MeshPreviewData(
                entry, key, sourceKey, await _meshLoader(entry, token)))
            : CanceledLoad<MeshPreviewData>();
    }

    internal Task<PreviewLoad<SkinPreviewData>> LoadSkinAsync(
        AssetEntry entry,
        MeshBodyResolver meshBodies)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(meshBodies);

        string key = BrowserKeys.Skin(entry);
        if (TryGetSkin(key, out SkinPreviewData skin))
        {
            return Task.FromResult(new PreviewLoad<SkinPreviewData>(
                PreviewLoadStatus.Reused, skin, null));
        }

        CancellationScope scope = new();
        CancellationScope? previous = DetachSkin();
        return _skin.TryStartReplacement(scope, previous)
            ? LoadCoreAsync(_skin, scope,
                token => _skinLoader(entry, key, meshBodies, token))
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
        return _skeleton.TryStartReplacement(scope, previous)
            ? LoadCoreAsync(_skeleton, scope, async token =>
                new SkeletonPreviewData(entry, key, await _skeletonLoader(entry, token)))
            : CanceledLoad<SkeletonPreviewData>();
    }

    internal bool NeedsMeshTextures(string textureKey)
    {
        ArgumentNullException.ThrowIfNull(textureKey);
        return _mesh.Current is not null
            && _mesh.IsRunning
            && _meshTextures.Needs(textureKey);
    }

    internal bool NeedsSkinTextures(string textureKey)
    {
        ArgumentNullException.ThrowIfNull(textureKey);
        return _skin.Current is not null
            && _skin.IsRunning
            && _skinTextures.Needs(textureKey);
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

        if (!ReferenceEquals(_mesh.Current, mesh) || _mesh.Scope is not { } owner)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }

        return await ResolveTexturesAsync(_meshTextures, owner, textureKey, async token =>
            await contextFactory(token) is { } context ? [context] : [], reuse: true);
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

        if (!ReferenceEquals(_skin.Current, skin) || _skin.Scope is not { } owner)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }

        // A geometry-only selection replaces an earlier painted result even for the same key.
        return await ResolveTexturesAsync(_skinTextures, owner, textureKey,
            _ => Task.FromResult(contexts), reuse: contexts.Count != 0);
    }

    private async Task<PreviewTextureOutcome> ResolveTexturesAsync(
        TextureRequest request,
        CancellationScope owner,
        string textureKey,
        Func<CancellationToken, Task<IReadOnlyList<ModelSurfaceContext>>> getContexts,
        bool reuse)
    {
        if (owner.Token.IsCancellationRequested)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }

        if (reuse && request.Pending is { } pending && pending.Key == textureKey)
        {
            return new PreviewTextureOutcome(true, false, null, null);
        }

        CancellationScope scope = new();
        CancellationScope? previous = request.Detach();
        request.Pending = (textureKey, scope);
        request.ResolvedKey = null;
        bool IsCurrent() =>
            ReferenceEquals(request.Pending?.Scope, scope) && !owner.Token.IsCancellationRequested;
        owner.Retain();
        try
        {
            using CancellationTokenRegistration registration = LinkTexture(owner, scope);
            previous?.Cancel();
            if (!IsCurrent())
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            IReadOnlyList<ModelSurfaceContext> contexts = await getContexts(scope.Token);
            if (!IsCurrent())
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            if (contexts.Count == 0)
            {
                request.ResolvedKey = textureKey;
                return new PreviewTextureOutcome(true, true, null, null);
            }

            ModelTextures? resolver = await _ensureModelTextures();
            if (!IsCurrent())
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
            if (!IsCurrent())
            {
                return new PreviewTextureOutcome(false, false, null, null);
            }

            request.ResolvedKey = textureKey;
            return new PreviewTextureOutcome(true, true, set, null);
        }
        catch (OperationCanceledException)
        {
            return new PreviewTextureOutcome(false, false, null, null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            bool current = IsCurrent();
            return new PreviewTextureOutcome(current, false, null, current ? ex : null);
        }
        finally
        {
            if (ReferenceEquals(request.Pending?.Scope, scope))
            {
                request.Detach();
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

    internal void PauseMesh()
    {
        if (_mesh.Current is null)
        {
            CancelAndRelease(DetachMesh());
        }
        else
        {
            _meshTextures.Pause();
        }
    }

    internal void PauseSkin()
    {
        if (_skin.Current is null)
        {
            CancelAndRelease(DetachSkin());
        }
        else
        {
            _skinTextures.Pause();
        }
    }

    internal void PauseSkeleton()
    {
        if (_skeleton.Current is null)
        {
            CancelAndRelease(DetachSkeleton());
        }
    }

    /// <summary>Cancels the preview scopes present at entry without dropping loaded data.</summary>
    internal void CancelAll()
    {
        CancellationScope? mesh = _mesh.Scope;
        CancellationScope? skin = _skin.Scope;
        CancellationScope? skeleton = _skeleton.Scope;
        _meshTextures.Detach();
        _skinTextures.Detach();

        Exception? firstFault = null;
        CancelDetached(mesh, ref firstFault);
        CancelDetached(skin, ref firstFault);
        CancelDetached(skeleton, ref firstFault);
        ThrowFirst(firstFault);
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
        ThrowFirst(firstFault);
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

    private async Task<PreviewLoad<T>> LoadCoreAsync<T>(
        PreviewSlot<T> slot,
        CancellationScope scope,
        Func<CancellationToken, Task<T>> load)
        where T : class
    {
        bool keepOwner = false;
        try
        {
            T value = await load(scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            if (_disposed || !slot.IsCurrent(scope))
            {
                return new PreviewLoad<T>(PreviewLoadStatus.Canceled, null, null);
            }

            slot.Publish(value);
            keepOwner = true;
            return new PreviewLoad<T>(PreviewLoadStatus.Loaded, value, null);
        }
        catch (OperationCanceledException)
        {
            return new PreviewLoad<T>(PreviewLoadStatus.Canceled, null, null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            bool current = slot.IsCurrent(scope);
            return new PreviewLoad<T>(
                current ? PreviewLoadStatus.Failed : PreviewLoadStatus.Canceled,
                null,
                current ? ex : null);
        }
        finally
        {
            scope.Release();
            if (!keepOwner && slot.Owns(scope))
            {
                slot.Clear();
                scope.Release();
            }
        }
    }

    // The request owns the child and its registration. Route both cancellation paths through
    // CancellationScope so inline completion cannot dispose a source while Cancel is active.
    private static CancellationTokenRegistration LinkTexture(
        CancellationScope owner, CancellationScope scope) =>
        owner.Token.UnsafeRegister((_, _) => scope.Cancel(), null);

    private CancellationScope? DetachMesh()
    {
        CancellationScope? scope = _mesh.Detach();
        _meshTextures.Detach();
        _meshTextures.ResolvedKey = null;
        return scope;
    }

    private CancellationScope? DetachSkin()
    {
        CancellationScope? scope = _skin.Detach();
        _skinTextures.Detach();
        _skinTextures.ResolvedKey = null;
        return scope;
    }

    private CancellationScope? DetachSkeleton() => _skeleton.Detach();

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
            or NotSupportedException
            or AmbiguousBodyException;

    private static void CancelAndRelease(CancellationScope? scope)
    {
        Exception? firstFault = null;
        CancelDetached(scope, ref firstFault);
        ReleaseDetached(scope, ref firstFault);
        ThrowFirst(firstFault);
    }

    private static void ThrowFirst(Exception? fault)
    {
        if (fault is not null)
        {
            ExceptionDispatchInfo.Capture(fault).Throw();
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

    private sealed class PreviewSlot<T>
        where T : class
    {
        private CancellationScope? _scope;
        private T? _current;

        public T? Current => _current;

        public CancellationScope? Scope => _scope;

        public bool IsRunning => _scope is { Token.IsCancellationRequested: false };

        public bool TryGet(Func<T, bool> matches, out T value)
        {
            T? current = _current;
            if (current is not null && IsRunning && matches(current))
            {
                value = current;
                return true;
            }

            value = null!;
            return false;
        }

        // The slot owns the creator reference. A reentrant change can retire it before the
        // loader starts. Only acquire a worker reference once cancellation callbacks return.
        public bool TryStartReplacement(
            CancellationScope replacement,
            CancellationScope? previous)
        {
            _scope = replacement;
            bool started = false;
            try
            {
                CancelAndRelease(previous);
                if (!ReferenceEquals(_scope, replacement)
                    || replacement.Token.IsCancellationRequested)
                {
                    return false;
                }

                replacement.Retain();
                started = true;
                return true;
            }
            finally
            {
                if (!started && ReferenceEquals(_scope, replacement))
                {
                    _scope = null;
                    replacement.Release();
                }
            }
        }

        public bool IsCurrent(CancellationScope scope) =>
            Owns(scope) && !scope.Token.IsCancellationRequested;

        public bool Owns(CancellationScope scope) => ReferenceEquals(_scope, scope);

        public void Publish(T value) => _current = value;

        public void Clear()
        {
            _scope = null;
            _current = null;
        }

        public CancellationScope? Detach()
        {
            CancellationScope? scope = _scope;
            Clear();
            return scope;
        }
    }

    private sealed class TextureRequest
    {
        public (string Key, CancellationScope Scope)? Pending { get; set; }
        public string? ResolvedKey { get; set; }

        public bool Needs(string key) => Pending?.Key != key && ResolvedKey != key;

        public void Pause() => Detach()?.Cancel();

        public CancellationScope? Detach()
        {
            CancellationScope? scope = Pending?.Scope;
            Pending = null;
            return scope;
        }
    }
}
