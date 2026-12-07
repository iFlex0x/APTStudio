// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Core.Materials;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// One lazy material catalog per session. Model texture building and material browsing share
/// the same decode; loading is owner-thread affine and cancellation belongs to the source.
/// </summary>
internal sealed class MaterialCatalogSource : IDisposable
{
    private readonly Func<
        GameProfile,
        IProgress<CatalogProgress>?,
        CancellationToken,
        Task<MaterialCatalog>> _loadCatalog;
    private GameSession? _session;
    private MaterialCatalog? _catalog;
    private Task<MaterialCatalog>? _task;
    private CancellationScope? _scope;
    private IProgress<CatalogProgress>? _progress;
    private int _generation;
    private bool _disposed;

    internal MaterialCatalogSource(
        Func<
            GameProfile,
            IProgress<CatalogProgress>?,
            CancellationToken,
            Task<MaterialCatalog>>? catalogLoader = null)
    {
        _loadCatalog = catalogLoader ?? LoadCatalogOnWorker;
    }

    internal MaterialCatalog? Catalog => _catalog;

    internal string? CatalogError { get; private set; }

    internal async Task<MaterialCatalog?> EnsureAsync(
        GameSession session,
        IProgress<CatalogProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (_disposed)
        {
            return null;
        }

        if (_session is null)
        {
            _session = session;
        }
        else if (!ReferenceEquals(_session, session))
        {
            return null;
        }

        if (_catalog is not null)
        {
            return _catalog;
        }

        if (progress is not null)
        {
            _progress = progress;
        }

        Task<MaterialCatalog> task = _task ??= Start(session);
        try
        {
            return await task;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal void Reset()
    {
        if (_disposed)
        {
            return;
        }

        CancellationScope? scope = _scope;
        _scope = null;
        _generation++;
        _session = null;
        _catalog = null;
        _task = null;
        _progress = null;
        CatalogError = null;
        if (scope is null)
        {
            return;
        }

        scope.Cancel();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            Reset();
        }
        finally
        {
            _disposed = true;
        }
    }

    private Task<MaterialCatalog> Start(GameSession session)
    {
        CatalogError = null;
        CancellationScope scope = new();
        _scope = scope;
        int generation = _generation;
        return LoadAsync(session, scope, generation);
    }

    private async Task<MaterialCatalog> LoadAsync(
        GameSession session,
        CancellationScope scope,
        int generation)
    {
        try
        {
            Progress<CatalogProgress> progress = new(value =>
            {
                if (IsCurrent(generation, scope))
                {
                    _progress?.Report(value);
                }
            });
            MaterialCatalog catalog = await _loadCatalog(session.Profile, progress, scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            if (_disposed || generation != _generation || !ReferenceEquals(_session, session))
            {
                throw new OperationCanceledException(scope.Token);
            }

            _catalog = catalog;
            return catalog;
        }
        catch (Exception error) when (error is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            if (IsCurrent(generation, scope))
            {
                CatalogError = error.Message;
            }

            throw;
        }
        finally
        {
            if (IsCurrent(generation, scope))
            {
                _scope = null;
                _task = null;
                _progress = null;
            }

            scope.Release();
        }
    }

    private bool IsCurrent(int generation, CancellationScope scope) =>
        !_disposed && generation == _generation && ReferenceEquals(_scope, scope);

    private static Task<MaterialCatalog> LoadCatalogOnWorker(
        GameProfile profile,
        IProgress<CatalogProgress>? progress,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => MaterialCatalog.Load(profile, false, progress, cancellationToken),
            cancellationToken);
}
