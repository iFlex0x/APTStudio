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

    // Defensive only: P1 exposes no public loader cancel operation. Close, supersede and abandon
    // detach the operation first and report Superseded; this value is reserved for a future
    // session-scoped cancel without changing the result contract.
    Cancelled,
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
/// <c>_pending</c> so <see cref="Abandon"/> and <see cref="Close"/> can dispose it exactly once.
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
    private LoadOperation? _active;
    private LoadOperation? _pendingOperation;
    private GameSession? _pending;
    private GameSession? _current;
    private GameSession? _retired;
    private bool _applying;
    private int _applyingGeneration;
    private bool _closed;
    private bool _disposed;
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
            return _active is not null || _pendingOperation is not null || _applying;
        }
    }

    internal bool IsApplying
    {
        get
        {
            VerifyOwner();
            return _applying;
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

        if (_closed || _disposed)
        {
            throw new InvalidOperationException("The session loader is closed.");
        }

        if (_applying)
        {
            throw new InvalidOperationException(
                "Cannot start a load while a session is being applied.");
        }

        LoadOperation? active = _active;
        LoadOperation? pendingOperation = _pendingOperation;
        GameSession? pending = _pending;
        GameSession? activeCandidate = active?.Candidate;
        _transitioning = true;
        try
        {
            _active = null;
            _pendingOperation = null;
            _pending = null;

            // Advance exactly once: this invalidates the detached generation before any cleanup
            // callback runs, and the same number is reused for the new operation. A callback can
            // therefore never observe the previous generation as current.
            int generation = _generation.Begin();

            Exception? cleanupFault = null;
            if (active is not null)
            {
                CleanupOperation(active, activeCandidate, ref cleanupFault);
            }

            if (pendingOperation is not null)
            {
                CleanupOperation(pendingOperation, pending, ref cleanupFault);
            }
            else
            {
                DisposeSession(pending, ref cleanupFault);
            }

            if (cleanupFault is not null)
            {
                ExceptionDispatchInfo.Capture(cleanupFault).Throw();
            }

            // Cancellation callbacks may have re-entered the loader. Do not start work on a loader
            // the callback closed, and a callback cannot start a nested operation while this
            // transition still owns the detach/start window.
            if (_closed || _disposed || _applying)
            {
                throw new InvalidOperationException(
                    "The session loader was closed during cleanup.");
            }

            int revision = (_current?.Revision ?? 0) + 1;
            LoadOperation operation = new(generation, new CancellationScope(), revision);
            operation.RetainWorkerScope();
            _active = operation;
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

        if (_closed || _disposed || _applying)
        {
            return false;
        }

        if (!_generation.IsCurrent(generation)
            || _pendingOperation is not { HandedOff: true } operation
            || operation.Generation != generation
            || !ReferenceEquals(_pending, session))
        {
            return false;
        }

        GameSession? previous = _current;
        if (session.Revision <= (previous?.Revision ?? 0))
        {
            _pendingOperation = null;
            _pending = null;

            Exception? cleanupFault = null;
            try
            {
                operation.ReleaseLoaderScopeOnce();
            }
            catch (Exception ex)
            {
                cleanupFault = ex;
            }

            DisposeSession(session, ref cleanupFault);

            if (cleanupFault is not null)
            {
                ReportCleanupFault(cleanupFault);
            }

            return false;
        }

        _pendingOperation = null;
        _pending = null;
        _current = session;
        _retired = previous;
        _applying = true;
        _applyingGeneration = generation;
        operation.ReleaseLoaderScopeOnce();
        return true;
    }

    internal void Abandon(int generation)
    {
        VerifyOwner();

        LoadOperation? active = null;
        LoadOperation? pendingOperation = null;
        GameSession? pending = null;
        GameSession? activeCandidate = null;
        if (_active is { } currentActive && currentActive.Generation == generation)
        {
            active = currentActive;
            activeCandidate = currentActive.Candidate;
            _active = null;
        }

        if (_pendingOperation is { } currentPending && currentPending.Generation == generation)
        {
            pendingOperation = currentPending;
            pending = _pending;
            _pendingOperation = null;
            _pending = null;
        }

        if (active is null && pendingOperation is null)
        {
            return;
        }

        // Invalidate the detached generation before any cancellation callback runs. A callback
        // must not be able to observe the abandoned operation as current, and a late queued
        // progress or terminal message for it must not overwrite a newer load or published
        // session. Non-matching generations return above without touching the newer authority.
        _generation.Begin();

        Exception? cleanupFault = null;
        if (active is not null)
        {
            CleanupOperation(active, activeCandidate, ref cleanupFault);
        }

        if (pendingOperation is not null)
        {
            CleanupOperation(pendingOperation, pending, ref cleanupFault);
        }
        else
        {
            DisposeSession(pending, ref cleanupFault);
        }

        if (cleanupFault is not null)
        {
            ExceptionDispatchInfo.Capture(cleanupFault).Throw();
        }
    }

    internal void EndApply(int generation)
    {
        VerifyOwner();
        if (!_applying || _applyingGeneration != generation)
        {
            return;
        }

        _applying = false;
        _applyingGeneration = 0;

        GameSession? retired = _retired;
        _retired = null;
        GameSession? current = null;
        if (_closed || _disposed)
        {
            current = _current;
            _current = null;
        }

        Exception? firstFault = null;
        DisposeSession(retired, ref firstFault);
        DisposeSession(current, ref firstFault);
        if (firstFault is not null)
        {
            ExceptionDispatchInfo.Capture(firstFault).Throw();
        }
    }

    internal bool IsCurrent(int generation) => _generation.IsCurrent(generation);

    /// <summary>
    /// True only while <paramref name="generation"/> still owns the scheduled worker operation.
    /// Progress text is authoritative only then; after handoff to <c>_pending</c> or publication
    /// <c>_active</c> is null even though the generation itself may still be current.
    /// </summary>
    internal bool IsLoadActive(int generation)
    {
        VerifyOwner();
        return _generation.IsCurrent(generation)
            && _active is { } operation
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
        if (_transitioning || !_applying || _applyingGeneration != generation)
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
            _applying = false;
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

        LoadOperation? active = _active;
        LoadOperation? pendingOperation = _pendingOperation;
        GameSession? pending = _pending;
        GameSession? activeCandidate = active?.Candidate;
        bool applying = _applying;
        GameSession? current = null;
        GameSession? retired = null;
        if (!applying)
        {
            current = _current;
            retired = _retired;
        }

        // Detach before any callback can re-enter Close, Abandon or a session cancellation handler.
        _active = null;
        _pendingOperation = null;
        _pending = null;
        if (!applying)
        {
            _current = null;
            _retired = null;
        }

        Exception? firstFault = null;
        if (active is not null)
        {
            CleanupOperation(active, activeCandidate, ref firstFault);
        }

        if (pendingOperation is not null)
        {
            CleanupOperation(pendingOperation, pending, ref firstFault);
        }
        else
        {
            DisposeSession(pending, ref firstFault);
        }

        DisposeSession(current, ref firstFault);
        DisposeSession(retired, ref firstFault);

        if (firstFault is not null)
        {
            ExceptionDispatchInfo.Capture(firstFault).Throw();
        }
    }

    public void Dispose()
    {
        VerifyOwner();
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
    }

    private async Task<GameSessionLoadResult> RunLoadAsync(
        LoadOperation operation,
        GameProfile profile,
        IProgress<CatalogProgress>? progress)
    {
        GameSession? candidate = null;
        ExceptionDispatchInfo? fault = null;
        try
        {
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
            Exception? cleanupFault = ReleaseAndDisposeWithoutThrow(operation, candidate);
            throw cleanupFault is null
                ? new InvalidOperationException(
                    "The session load completed on a non-owner thread.")
                : new InvalidOperationException(
                    "The session load completed on a non-owner thread.", cleanupFault);
        }

        if (_closed || _disposed || !_generation.IsCurrent(operation.Generation)
            || !ReferenceEquals(_active, operation))
        {
            DetachActive(operation);
            ReleaseAndDispose(operation, candidate);
            return new GameSessionLoadResult(
                GameSessionLoadStatus.Superseded, operation.Generation, null, null);
        }

        if (operation.Scope.Token.IsCancellationRequested)
        {
            DetachActive(operation);
            ReleaseAndDispose(operation, candidate);
            return new GameSessionLoadResult(
                GameSessionLoadStatus.Cancelled, operation.Generation, null, null);
        }

        if (fault is not null)
        {
            if (fault.SourceException is IOException or UnauthorizedAccessException
                or InvalidDataException)
            {
                DetachActive(operation);
                ReleaseAndDispose(operation, candidate);
                return new GameSessionLoadResult(
                    GameSessionLoadStatus.Failed,
                    operation.Generation,
                    null,
                    fault.SourceException.Message);
            }

            DetachActive(operation);
            Exception? cleanupFault = ReleaseAndDisposeWithoutThrow(operation, candidate);
            if (cleanupFault is not null)
            {
                ReportCleanupFault(cleanupFault);
            }

            fault.Throw();
        }

        if (candidate is null)
        {
            DetachActive(operation);
            Exception? cleanupFault = ReleaseAndDisposeWithoutThrow(operation, null);
            if (cleanupFault is not null)
            {
                ReportCleanupFault(cleanupFault);
            }

            throw new InvalidOperationException("The session load returned no session.");
        }

        operation.Candidate = candidate;
        operation.HandedOff = true;
        _active = null;
        _pendingOperation = operation;
        _pending = candidate;
        return new GameSessionLoadResult(
            GameSessionLoadStatus.Loaded, operation.Generation, candidate, null);
    }

    private void DetachActive(LoadOperation operation)
    {
        if (ReferenceEquals(_active, operation))
        {
            _active = null;
        }
    }

    private static void CleanupOperation(
        LoadOperation operation,
        GameSession? candidate,
        ref Exception? firstFault)
    {
        try
        {
            operation.Scope.Cancel();
        }
        catch (Exception ex)
        {
            firstFault ??= ex;
        }

        try
        {
            operation.ReleaseLoaderScopeOnce();
        }
        catch (Exception ex)
        {
            firstFault ??= ex;
        }

        GameSession? dispose = candidate ?? operation.Candidate;
        DisposeSession(dispose, ref firstFault);
    }

    private static void ReleaseAndDispose(LoadOperation operation, GameSession? candidate)
    {
        Exception? firstFault = null;
        try
        {
            operation.ReleaseLoaderScopeOnce();
        }
        catch (Exception ex)
        {
            firstFault = ex;
        }

        DisposeSession(candidate, ref firstFault);
        if (firstFault is not null)
        {
            ExceptionDispatchInfo.Capture(firstFault).Throw();
        }
    }

    private static Exception? ReleaseAndDisposeWithoutThrow(
        LoadOperation operation,
        GameSession? candidate)
    {
        Exception? firstFault = null;
        try
        {
            operation.ReleaseLoaderScopeOnce();
        }
        catch (Exception ex)
        {
            firstFault = ex;
        }

        DisposeSession(candidate, ref firstFault);
        return firstFault;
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

        public bool HandedOff { get; set; }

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
