// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.ExceptionServices;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal enum GameSessionLoadStatus
{
    Loaded,
    Superseded,
    Failed,
}

internal sealed record GameSessionLoadResult(
    GameSessionLoadStatus Status,
    int Generation,
    GameSession? Session,
    string? Error);

internal sealed record GameSessionLoad(
    int Generation,
    Task<GameSessionLoadResult> Completion);

/// <summary>
/// Owner-thread-affine authority for the current game session. Each load has two owners of one
/// cancellation scope: the loader, which releases on publish, abandon, supersede, close or dispose;
/// and the worker, which retains a reference before scheduling and releases it after the scheduled
/// delegate ends. The source is disposed only after both references are released, so logical
/// abandonment invalidates publication immediately while a non-cooperative worker can still use its
/// token. A loaded but unpublished candidate keeps <see cref="IsLoading"/> true and stays in
/// the current operation so <see cref="Abandon"/> and <see cref="Close"/> can dispose it.
/// Publication retires the previous session until <see cref="EndApply"/> so a cancellation callback
/// cannot interrupt the synchronous UI apply.
/// </summary>
internal sealed class GameSessionLoader : IDisposable
{
    internal delegate GameSession SessionLoad(
        GameProfile profile,
        int revision,
        IProgress<CatalogProgress>? progress,
        CancellationToken token);

    private readonly int _ownerThreadId;
    private readonly SessionLoad _load;

    // Contract for the scheduler seam: the returned task must not complete before the scheduled
    // delegate ends. The worker's scope reference is released only after that task completes, so
    // the token's guaranteed lifetime is tied to the same completion. The loader does not claim
    // safety against a scheduler that reports completion early.
    private readonly Func<Func<GameSession>, CancellationToken, Task<GameSession>> _schedule;
    private readonly LoadGeneration _generation = new();
    private LoadOperation? _operation;
    private GameSession? _current;
    private GameSession? _retired;
    private int _applyingGeneration;
    private bool _closed;
    private bool _transitioning;

    internal GameSessionLoader(
        SessionLoad? load = null,
        Func<Func<GameSession>, CancellationToken, Task<GameSession>>? schedule = null)
    {
        // Do not capture SynchronizationContext.Current here: WinForms installs its context after
        // the Form field initializers, and only StartLoad needs a context.
        _ownerThreadId = Environment.CurrentManagedThreadId;
        _load = load ?? LoadDefault;

        // The scheduler seam exists so tests can prove deferred and failed scheduling without
        // thread-pool starvation. Production always uses Task.Run.
        _schedule = schedule ?? (static (work, token) => Task.Run(work, token));
    }

    internal GameSession? Current
    {
        get
        {
            VerifyOwner();
            return _current;
        }
    }

    internal bool IsLoading
    {
        get
        {
            VerifyOwner();
            return _operation is not null || _applyingGeneration != 0;
        }
    }

    internal bool IsApplying
    {
        get
        {
            VerifyOwner();
            return _applyingGeneration != 0;
        }
    }

    internal GameSessionLoad StartLoad(
        GameProfile profile,
        IProgress<CatalogProgress>? progress)
    {
        VerifyOwner();
        ArgumentNullException.ThrowIfNull(profile);

        if (_transitioning)
        {
            throw new InvalidOperationException(
                "A load supersede transition is already in progress.");
        }

        SynchronizationContext? context = SynchronizationContext.Current;
        if (context is null || context.GetType() == typeof(SynchronizationContext))
        {
            throw new InvalidOperationException(
                "A load needs the caller's synchronization context.");
        }

        if (_closed)
        {
            throw new InvalidOperationException("The session loader is closed.");
        }

        if (_applyingGeneration != 0)
        {
            throw new InvalidOperationException(
                "Cannot start a load while a session is being applied.");
        }

        LoadOperation? previous = _operation;
        _transitioning = true;
        try
        {
            _operation = null;

            // Advance exactly once: this invalidates the detached generation before any cleanup
            // callback runs, and the same number is reused for the new operation. A callback can
            // therefore never observe the previous generation as current.
            int generation = _generation.Begin();

            ThrowCleanupFault(CancelOperation(previous));

            // Cancellation callbacks may have re-entered the loader. Do not start work on a loader
            // the callback closed, and a callback cannot start a nested operation while this
            // transition still owns the detach/start window.
            if (_closed || _applyingGeneration != 0)
            {
                throw new InvalidOperationException(
                    "The session loader was closed during cleanup.");
            }

            int revision = (_current?.Revision ?? 0) + 1;
            LoadOperation operation = new(generation, new CancellationScope(), revision);
            operation.RetainWorkerScope();
            _operation = operation;
            Task<GameSessionLoadResult> completion = RunLoadAsync(operation, profile, progress);
            return new GameSessionLoad(generation, completion);
        }
        finally
        {
            _transitioning = false;
        }
    }

    /// <summary>
    /// Publishes the exact pending candidate for a current generation. Publication authority is
    /// the pending session reference plus the generation, never <see cref="GameSession.Revision"/>
    /// alone: <see cref="FailApply"/> clears the current session, so revision 1 can legitimately
    /// repeat for a later successful load. The monotonic revision check only rejects a candidate
    /// that cannot supersede the currently published session.
    /// </summary>
    internal bool Publish(int generation, GameSession session)
    {
        VerifyOwner();
        ArgumentNullException.ThrowIfNull(session);

        if (_closed || _applyingGeneration != 0)
        {
            return false;
        }

        if (!_generation.IsCurrent(generation)
            || _operation is not { Candidate: { } candidate } operation
            || operation.Generation != generation
            || !ReferenceEquals(candidate, session))
        {
            return false;
        }

        _operation = null;
        GameSession? previous = _current;
        if (session.Revision <= (previous?.Revision ?? 0))
        {
            if (ReleaseOperation(operation, session) is { } cleanupFault)
            {
                ReportCleanupFault(cleanupFault);
            }

            return false;
        }

        _current = session;
        _retired = previous;
        _applyingGeneration = generation;
        operation.ReleaseLoaderScopeOnce();
        return true;
    }

    internal void Abandon(int generation)
    {
        VerifyOwner();

        if (_operation is not { } operation || operation.Generation != generation)
        {
            return;
        }

        // Invalidate the detached generation before any cancellation callback runs. A callback
        // must not be able to observe the abandoned operation as current, and a late queued
        // progress or terminal message for it must not overwrite a newer load or published
        // session. Non-matching generations return above without touching the newer authority.
        _operation = null;
        _generation.Begin();
        ThrowCleanupFault(CancelOperation(operation));
    }

    internal void EndApply(int generation)
    {
        VerifyOwner();
        if (_applyingGeneration == 0 || _applyingGeneration != generation)
        {
            return;
        }

        _applyingGeneration = 0;

        GameSession? retired = _retired;
        _retired = null;
        GameSession? current = null;
        if (_closed)
        {
            current = _current;
            _current = null;
        }

        Exception? firstFault = null;
        DisposeSession(retired, ref firstFault);
        DisposeSession(current, ref firstFault);
        ThrowCleanupFault(firstFault);
    }

    internal bool IsCurrent(int generation) => _generation.IsCurrent(generation);

    /// <summary>
    /// True only while <paramref name="generation"/> still owns the scheduled worker operation.
    /// Progress text is authoritative while the current operation has no candidate.
    /// </summary>
    internal bool IsLoadActive(int generation)
    {
        VerifyOwner();
        return _generation.IsCurrent(generation)
            && _operation is { Candidate: null } operation
            && operation.Generation == generation;
    }

    /// <summary>
    /// Ends a published apply that failed before the UI commit. Only the matching active apply can
    /// fail; current and retired are detached before disposal so no callback can observe mixed
    /// authority. The transition guard stays raised through cleanup, so a reentrant
    /// <see cref="StartLoad"/> is rejected until the failed state is fully detached. Cleanup faults
    /// are returned instead of thrown so the caller keeps the primary exception. Each session's
    /// disposal fault is collected independently: one fault is returned as-is and two are returned
    /// together in an <see cref="AggregateException"/>.
    /// </summary>
    internal bool FailApply(int generation, out Exception? cleanupFault)
    {
        VerifyOwner();
        cleanupFault = null;
        if (_transitioning || _applyingGeneration == 0 || _applyingGeneration != generation)
        {
            return false;
        }

        _transitioning = true;
        GameSession? current = _current;
        GameSession? retired = _retired;
        _current = null;
        _retired = null;
        _generation.Begin();
        Exception? retiredFault = null;
        Exception? currentFault = null;
        try
        {
            // Retired first: the previous session is the older authority and must not outlive the
            // candidate when both disposals run. Separate accumulators keep both faults.
            DisposeSession(retired, ref retiredFault);
            DisposeSession(current, ref currentFault);
        }
        finally
        {
            // Clear the apply state only after both sessions are disposed so no callback or
            // reentrant command can observe a half-cleared apply.
            _applyingGeneration = 0;
            _transitioning = false;
        }

        cleanupFault = (retiredFault, currentFault) switch
        {
            (null, null) => null,
            ({ } single, null) => single,
            (null, { } single) => single,
            ({ } first, { } second) => new AggregateException(first, second),
        };
        return true;
    }

    internal void Close()
    {
        VerifyOwner();
        if (_closed)
        {
            return;
        }

        _closed = true;
        _generation.Begin();

        LoadOperation? operation = _operation;
        bool applying = _applyingGeneration != 0;
        GameSession? current = null;
        GameSession? retired = null;
        if (!applying)
        {
            current = _current;
            retired = _retired;
        }

        // Detach before any callback can re-enter Close, Abandon or a session cancellation handler.
        _operation = null;
        if (!applying)
        {
            _current = null;
            _retired = null;
        }

        Exception? firstFault = CancelOperation(operation);
        DisposeSession(current, ref firstFault);
        DisposeSession(retired, ref firstFault);
        ThrowCleanupFault(firstFault);
    }

    public void Dispose() => Close();

    private async Task<GameSessionLoadResult> RunLoadAsync(
        LoadOperation operation,
        GameProfile profile,
        IProgress<CatalogProgress>? progress)
    {
        GameSession? candidate = null;
        ExceptionDispatchInfo? fault = null;
        try
        {
            candidate = await _schedule(
                () => _load(profile, operation.Revision, progress, operation.Scope.Token),
                operation.Scope.Token);
        }
        catch (Exception ex)
        {
            fault = ExceptionDispatchInfo.Capture(ex);
        }
        finally
        {
            // The worker reference was retained before scheduling. Releasing it here, after the
            // scheduled delegate has ended (including fault, cancellation and a synchronous
            // scheduling failure), keeps the token valid for the whole worker lifetime.
            operation.ReleaseWorkerScopeOnce();
        }

        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            Exception? cleanupFault = ReleaseOperation(operation, candidate);
            throw cleanupFault is null
                ? new InvalidOperationException(
                    "The session load completed on a non-owner thread.")
                : new InvalidOperationException(
                    "The session load completed on a non-owner thread.", cleanupFault);
        }

        if (_closed || !_generation.IsCurrent(operation.Generation)
            || !ReferenceEquals(_operation, operation))
        {
            DetachOperation(operation);
            ThrowCleanupFault(ReleaseOperation(operation, candidate));
            return new GameSessionLoadResult(
                GameSessionLoadStatus.Superseded, operation.Generation, null, null);
        }

        if (fault is not null)
        {
            _operation = null;
            Exception? cleanupFault = ReleaseOperation(operation, candidate);
            if (fault.SourceException is IOException or UnauthorizedAccessException
                or InvalidDataException)
            {
                ThrowCleanupFault(cleanupFault);
                return new GameSessionLoadResult(
                    GameSessionLoadStatus.Failed,
                    operation.Generation,
                    null,
                    fault.SourceException.Message);
            }

            if (cleanupFault is not null)
            {
                ReportCleanupFault(cleanupFault);
            }

            fault.Throw();
        }

        if (candidate is null)
        {
            _operation = null;
            Exception? cleanupFault = ReleaseOperation(operation, null);
            if (cleanupFault is not null)
            {
                ReportCleanupFault(cleanupFault);
            }

            throw new InvalidOperationException("The session load returned no session.");
        }

        operation.Candidate = candidate;
        return new GameSessionLoadResult(
            GameSessionLoadStatus.Loaded, operation.Generation, candidate, null);
    }

    private void DetachOperation(LoadOperation operation)
    {
        if (ReferenceEquals(_operation, operation))
        {
            _operation = null;
        }
    }

    private static Exception? CancelOperation(LoadOperation? operation)
    {
        if (operation is null)
        {
            return null;
        }

        Exception? fault = null;
        try
        {
            operation.Scope.Cancel();
        }
        catch (Exception ex)
        {
            fault = ex;
        }

        return ReleaseOperation(operation, operation.Candidate, fault);
    }

    private static Exception? ReleaseOperation(
        LoadOperation operation,
        GameSession? candidate,
        Exception? firstFault = null)
    {
        try
        {
            operation.ReleaseLoaderScopeOnce();
        }
        catch (Exception ex)
        {
            firstFault ??= ex;
        }

        DisposeSession(candidate, ref firstFault);
        return firstFault;
    }

    private static void ThrowCleanupFault(Exception? fault)
    {
        if (fault is not null)
        {
            ExceptionDispatchInfo.Capture(fault).Throw();
        }
    }

    private static void DisposeSession(GameSession? session, ref Exception? firstFault)
    {
        if (session is null)
        {
            return;
        }

        try
        {
            session.Dispose();
        }
        catch (Exception ex)
        {
            firstFault ??= ex;
        }
    }

    private static void ReportCleanupFault(Exception fault) =>
        AsyncFaults.Observe(Task.FromException(fault), "session load cleanup");

    private void VerifyOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            throw new InvalidOperationException(
                "The game session loader was accessed from a non-owner thread.");
        }
    }

    private static GameSession LoadDefault(
        GameProfile profile,
        int revision,
        IProgress<CatalogProgress>? progress,
        CancellationToken token)
    {
        AssetCatalog catalog = AssetCatalog.Load(profile, progress, token);
        return GameSession.Create(profile, catalog, revision, token);
    }

    private sealed class LoadOperation
    {
        private int _loaderScopeReleased;
        private int _workerScopeReleased;

        public LoadOperation(int generation, CancellationScope scope, int revision)
        {
            Generation = generation;
            Scope = scope;
            Revision = revision;
        }

        public int Generation { get; }

        public CancellationScope Scope { get; }

        public int Revision { get; }

        public GameSession? Candidate { get; set; }

        public void RetainWorkerScope() => Scope.Retain();

        public void ReleaseLoaderScopeOnce()
        {
            if (Interlocked.Exchange(ref _loaderScopeReleased, 1) == 0)
            {
                Scope.Release();
            }
        }

        public void ReleaseWorkerScopeOnce()
        {
            if (Interlocked.Exchange(ref _workerScopeReleased, 1) == 0)
            {
                Scope.Release();
            }
        }
    }
}
