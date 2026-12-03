// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using AptStudio.Core.Assets;
using AptStudio.Core.Skeletons;

namespace AptStudio.Desktop.Browser;

internal sealed record TextureListRequest(
    int Revision,
    string ArchivePath,
    string Query,
    TextureFilter Filter,
    TextureSort Sort,
    bool SortDescending);

internal sealed record AllRowsRequest(
    int Revision,
    BrowserView View,
    string Query);

internal sealed record AllRowsSource(
    IReadOnlyList<AssetEntry> Assets,
    IReadOnlyDictionary<ulong, int> AnimationOccurrences,
    IReadOnlyList<SkeletonEntry> Skeletons);

/// <summary>
/// Owner-thread-affine lifecycle for the texture list and the all-archives occurrence lists.
/// The collaborator owns the query generation, cancellation scopes, scheduling and the all-rows
/// cache. It publishes only the current result through the caller's result callback; navigation
/// and control application stay with the form. Calls and callbacks are expected on the UI thread.
/// </summary>
internal sealed class BrowserListQueries : IDisposable
{
    private readonly Func<
        Func<IReadOnlyList<AssetRow>>,
        CancellationToken,
        Task<IReadOnlyList<AssetRow>>> _textureScheduler;

    private readonly Func<
        Func<IReadOnlyList<AssetRow>>,
        CancellationToken,
        Task<IReadOnlyList<AssetRow>>> _allRowsScheduler;

    private readonly LoadGeneration _operationIds = new();
    private QueryState? _texture;
    private QueryState? _allRows;
    private AllRowsCache? _allRowsCache;
    private bool _resetting;
    private bool _disposed;

    internal BrowserListQueries(
        Func<
            Func<IReadOnlyList<AssetRow>>,
            CancellationToken,
            Task<IReadOnlyList<AssetRow>>>? textureScheduler = null,
        Func<
            Func<IReadOnlyList<AssetRow>>,
            CancellationToken,
            Task<IReadOnlyList<AssetRow>>>? allRowsScheduler = null)
    {
        // The scheduler contracts are the same as the session loader: the returned task must not
        // complete before the scheduled delegate ends. Production always uses Task.Run.
        _textureScheduler = textureScheduler
            ?? (static (work, token) => Task.Run(work, token));
        _allRowsScheduler = allRowsScheduler
            ?? (static (work, token) => Task.Run(work, token));
    }

    internal bool IsTextureBuilding => _texture is { Settled: false };

    internal bool IsAllRowsBuilding => _allRows is { Settled: false };

    /// <summary>
    /// Diagnostic observation of the most recently started texture query. It does not own the
    /// task; the form still observes faults through <see cref="AsyncFaults"/>.
    /// </summary>
    internal Task? LastTextureCompletion { get; private set; }

    internal bool TryGetAllRows(
        int revision,
        BrowserView view,
        string query,
        out IReadOnlyList<AssetRow> rows)
    {
        AllRowsCache? cache = _allRowsCache;
        if (cache is not null
            && cache.Revision == revision
            && cache.View == view
            && cache.Query.Equals(query, StringComparison.Ordinal))
        {
            rows = cache.Rows;
            return true;
        }

        rows = Array.Empty<AssetRow>();
        return false;
    }

    internal bool IsAllRowsBuildingFor(int revision, BrowserView view, string query)
    {
        QueryState? queryState = _allRows;
        return queryState is { Settled: false }
            && queryState.Revision == revision
            && queryState.View == view
            && queryState.Query.Equals(query, StringComparison.Ordinal);
    }

    internal Task StartTexture(
        TextureListRequest request,
        IReadOnlyList<AssetEntry> assets,
        Action<int>? progress,
        Action<IReadOnlyList<AssetRow>> apply,
        Action<Exception> failed)
    {
        ThrowIfUnavailable();
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(failed);

        CancelTexture();
        QueryState query = new(
            _operationIds.Begin(),
            request.Revision,
            request.Query,
            BrowserView.Textures,
            new CancellationScope());
        _texture = query;
        Stopwatch watch = Stopwatch.StartNew();
        long firstMilliseconds = -1;
        BrowserTiming.Write(
            $"list op={query.OperationId} start kind=texture rev={request.Revision} " +
            $"scope={(request.ArchivePath.Length == 0 ? "all" : "archive")} " +
            $"sort={request.Sort} desc={request.SortDescending}");

        IProgress<int>? gatedProgress = progress is null
            ? null
            : new Progress<int>(count =>
            {
                if (!IsCurrentTexture(query) || query.Settled)
                {
                    return;
                }

                if (firstMilliseconds < 0)
                {
                    firstMilliseconds = watch.ElapsedMilliseconds;
                    BrowserTiming.Write(
                        $"list op={query.OperationId} first elapsed={firstMilliseconds}ms " +
                        $"rows={count}");
                }

                progress(count);
            });

        Task completion = RunTextureAsync(
            query, request, assets, watch, gatedProgress, apply, failed);
        LastTextureCompletion = completion;
        return completion;
    }

    internal Task StartAllRows(
        AllRowsRequest request,
        AllRowsSource source,
        Func<bool> isStillWanted,
        Action<IReadOnlyList<AssetRow>> apply)
    {
        ThrowIfUnavailable();
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(isStillWanted);
        ArgumentNullException.ThrowIfNull(apply);

        CancelAllRows();
        QueryState query = new(
            _operationIds.Begin(),
            request.Revision,
            request.Query,
            request.View,
            new CancellationScope());
        _allRows = query;
        _allRowsCache = null;
        BrowserTiming.Write(
            $"list op={query.OperationId} start kind=allrows rev={request.Revision} " +
            $"view={request.View}");
        return RunAllRowsAsync(query, request, source, isStillWanted, apply);
    }

    internal void CancelTexture()
    {
        QueryState? query = _texture;
        _texture = null;
        if (query is null)
        {
            return;
        }

        query.Settled = true;
        query.Scope.Cancel();
    }

    internal void CancelAllRows()
    {
        QueryState? query = _allRows;
        _allRows = null;
        if (query is null)
        {
            return;
        }

        query.Settled = true;
        query.Scope.Cancel();
    }

    internal void CancelAll()
    {
        QueryState? texture = _texture;
        QueryState? allRows = _allRows;
        _texture = null;
        _allRows = null;

        Exception? firstFault = null;
        CancelDetached(texture, ref firstFault);
        CancelDetached(allRows, ref firstFault);
        if (firstFault is not null)
        {
            ExceptionDispatchInfo.Capture(firstFault).Throw();
        }
    }

    /// <summary>
    /// Detaches and cancels both query lifecycles and clears the per-session all-rows cache.
    /// Detaching first ensures a cancellation callback cannot observe the old query as current.
    /// </summary>
    internal void Reset()
    {
        QueryState? texture = _texture;
        QueryState? allRows = _allRows;
        _texture = null;
        _allRows = null;
        _allRowsCache = null;
        _resetting = true;

        Exception? firstFault = null;
        try
        {
            CancelDetached(texture, ref firstFault);
            CancelDetached(allRows, ref firstFault);
        }
        finally
        {
            _resetting = false;
        }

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

    private async Task RunTextureAsync(
        QueryState query,
        TextureListRequest request,
        IReadOnlyList<AssetEntry> assets,
        Stopwatch watch,
        IProgress<int>? progress,
        Action<IReadOnlyList<AssetRow>> apply,
        Action<Exception> failed)
    {
        CancellationToken token = query.Scope.Token;
        try
        {
            IReadOnlyList<AssetRow> rows = await _textureScheduler(
                () => TextureListBuilder.Build(
                    assets,
                    request.ArchivePath,
                    request.Query,
                    request.Filter,
                    request.Sort,
                    request.SortDescending,
                    token,
                    progress),
                token);

            if (!IsCurrentTexture(query))
            {
                BrowserTiming.Write(
                    $"list op={query.OperationId} discard kind=texture");
                return;
            }

            query.Settled = true;
            BrowserTiming.Write(
                $"list op={query.OperationId} settled kind=texture " +
                $"elapsed={watch.ElapsedMilliseconds}ms rows={rows.Count}");
            apply(rows);
        }
        catch (OperationCanceledException)
        {
            BrowserTiming.Write(
                $"list op={query.OperationId} canceled kind=texture");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidDataException)
        {
            if (IsCurrentTexture(query))
            {
                query.Settled = true;
                failed(ex);
            }
            else
            {
                BrowserTiming.Write(
                    $"list op={query.OperationId} discard kind=texture failed={ex.GetType().Name}");
            }
        }
        finally
        {
            if (ReferenceEquals(_texture, query))
            {
                _texture = null;
            }

            query.Settled = true;
            query.Scope.Release();
        }
    }

    private async Task RunAllRowsAsync(
        QueryState query,
        AllRowsRequest request,
        AllRowsSource source,
        Func<bool> isStillWanted,
        Action<IReadOnlyList<AssetRow>> apply)
    {
        CancellationToken token = query.Scope.Token;
        try
        {
            IReadOnlyList<AssetRow> rows = await _allRowsScheduler(
                () => BuildAllRows(request, source, token),
                token);
            if (!IsCurrentAllRows(query) || !isStillWanted())
            {
                BrowserTiming.Write(
                    $"list op={query.OperationId} discard kind=allrows");
                return;
            }

            query.Settled = true;
            _allRowsCache = new AllRowsCache(
                request.Revision, request.View, request.Query, rows);
            BrowserTiming.Write(
                $"list op={query.OperationId} settled kind=allrows rows={rows.Count}");
            apply(rows);
        }
        catch (OperationCanceledException)
        {
            BrowserTiming.Write(
                $"list op={query.OperationId} canceled kind=allrows");
        }
        finally
        {
            if (ReferenceEquals(_allRows, query))
            {
                _allRows = null;
            }

            query.Settled = true;
            query.Scope.Release();
        }
    }

    private bool IsCurrentTexture(QueryState query) =>
        !_disposed && ReferenceEquals(_texture, query);

    private bool IsCurrentAllRows(QueryState query) =>
        !_disposed && ReferenceEquals(_allRows, query);

    private static IReadOnlyList<AssetRow> BuildAllRows(
        AllRowsRequest request,
        AllRowsSource source,
        CancellationToken token) =>
        request.View switch
        {
            BrowserView.Animations => AssetListBuilder.Animations(
                source.Assets, source.AnimationOccurrences, "", request.Query, token),
            BrowserView.Meshes => AssetListBuilder.Meshes(
                source.Assets, "", request.Query, token),
            BrowserView.Skins => AssetListBuilder.Skins(
                source.Assets, "", request.Query, token),
            _ => AssetListBuilder.Skeletons(
                source.Skeletons, "", request.Query, token),
        };

    private static void CancelDetached(QueryState? query, ref Exception? firstFault)
    {
        if (query is null)
        {
            return;
        }

        query.Settled = true;
        try
        {
            query.Scope.Cancel();
        }
        catch (Exception ex)
        {
            firstFault ??= ex;
        }
    }

    private void ThrowIfUnavailable()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(BrowserListQueries));
        }

        if (_resetting)
        {
            throw new InvalidOperationException(
                "The list query coordinator is being reset.");
        }
    }

    private sealed class QueryState
    {
        internal QueryState(
            int operationId,
            int revision,
            string query,
            BrowserView view,
            CancellationScope scope)
        {
            OperationId = operationId;
            Revision = revision;
            Query = query;
            View = view;
            Scope = scope;
        }

        internal int OperationId { get; }

        internal int Revision { get; }

        internal string Query { get; }

        internal BrowserView View { get; }

        internal CancellationScope Scope { get; }

        internal bool Settled { get; set; }
    }

    private sealed record AllRowsCache(
        int Revision,
        BrowserView View,
        string Query,
        IReadOnlyList<AssetRow> Rows);
}
