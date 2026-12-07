// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using AptStudio.Core.Assets;

namespace AptStudio.Desktop.Browser;

internal readonly record struct ThumbnailWorkerLimits(
    int StoreCapacity,
    int VisibleLimit,
    int CompletedLimit,
    int FailureLimit,
    int FailureSuppressionThreshold)
{
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(StoreCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(VisibleLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(CompletedLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(FailureLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(FailureSuppressionThreshold, 1);
        if (CompletedLimit < VisibleLimit)
        {
            // Completion eviction only has to drop a non-viewport entry when the incoming key is
            // in the viewport. The bound guarantees one exists: completed holds CompletedLimit
            // keys, at most VisibleLimit of them are in the viewport, and the incoming key is not
            // already completed.
            throw new ArgumentException(
                "The completed limit must be at least the visible limit.",
                nameof(CompletedLimit));
        }
    }
}

/// <summary>
/// Terminal worker fault. The message is safe to show in the UI: it names the operation but never
/// includes a path, key or exception text. Callers that need diagnostics use BaseException.
/// </summary>
internal sealed record ThumbnailFault(
    string Operation,
    string Message,
    Exception BaseException,
    int Generation);

/// <summary>
/// Owns the complete thumbnail worker lifecycle for one cache: published store, failure set,
/// viewport, visible/pending/completed state, wake coalescing, content generation, fault epoch and
/// disposal. One instance is driven by exactly one owner thread; the producer and drain callback are
/// delegates supplied by the concrete cache wrapper.
/// </summary>
internal sealed class ThumbnailWorker<TKey, TSource> : IDisposable
    where TKey : notnull
{
    private readonly object _gate = new();
    private readonly ThumbnailBitmapStore<TKey> _store;
    private readonly ThumbnailFailureSet<TKey> _failed;
    private readonly HashSet<TKey> _pending = new();
    private readonly HashSet<TKey> _viewport = new();
    private readonly List<TSource> _visible = new();
    private readonly LinkedList<Completion> _completed = new();
    private readonly HashSet<TKey> _completedKeys = new();
    private readonly SynchronizationContext _sync;
    private readonly int _ownerThreadId;
    private readonly Func<TSource, TKey> _keyOf;
    private readonly Func<TSource, Bitmap?> _produce;
    private readonly string _operation;
    private readonly Action<TSource>? _completionObserver;
    private readonly int _visibleLimit;
    private readonly int _completedLimit;
    private readonly Bitmap _placeholder;
    private SemaphoreSlim _signal;
    private CancellationTokenSource _cancel;
    private Task _worker;
    private ThumbnailFault? _fault;
    private int _contentGeneration;
    private int _faultEpoch;
    private int _activeJobs;
    private int _pendingDisposals;
    private int _wakeCredits;
    private long _drainTicket;
    private long _drainSequence;
    private bool _shutdown;
    private bool _disposed;
    private bool _workerExited;
    private bool _releaseOnExit;
    private bool _infrastructureDisposed;
    private ThumbnailFault? _pendingFault;
    private int _pendingRecoveryEpoch;
    private bool _pendingRecoveryAccepted;
    private ThumbnailFault? _recoveryRequest;

    public ThumbnailWorker(
        ThumbnailWorkerLimits limits,
        Func<TSource, TKey> keyOf,
        Func<TSource, Bitmap?> produce,
        Func<Bitmap> createPlaceholder,
        string operation,
        Action<TSource>? completionObserver = null)
    {
        ArgumentNullException.ThrowIfNull(keyOf);
        ArgumentNullException.ThrowIfNull(produce);
        ArgumentNullException.ThrowIfNull(createPlaceholder);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        limits.Validate();
        _keyOf = keyOf;
        _produce = produce;
        _operation = operation;
        _completionObserver = completionObserver;
        _visibleLimit = limits.VisibleLimit;
        _completedLimit = limits.CompletedLimit;
        _sync = SynchronizationContext.Current
            ?? throw new InvalidOperationException(
                "Thumbnail workers must be created on the UI thread with a synchronization context.");
        _ownerThreadId = Environment.CurrentManagedThreadId;
        _store = new ThumbnailBitmapStore<TKey>(limits.StoreCapacity);
        _failed = new ThumbnailFailureSet<TKey>(
            limits.FailureLimit,
            limits.FailureSuppressionThreshold);
        _placeholder = createPlaceholder();
        _signal = new SemaphoreSlim(0, 1);
        _cancel = new CancellationTokenSource();
        _worker = Task.Run(WorkAsync);
    }

    /// <summary>
    /// Raised on the owner thread when an unexpected producer fault stops the worker. A rejected
    /// synchronization-context post suppresses only the event; <see cref="Fault"/> stays queryable.
    /// </summary>
    public event EventHandler<ThumbnailFault>? Faulted;

    /// <summary>Raised on the owner thread after a successful <see cref="TryRecover"/>.</summary>
    public event EventHandler? Recovered;

    /// <summary>
    /// One event per non-empty drain batch. The source is the last published entry and the count is
    /// the number of entries published by that batch.
    /// </summary>
    internal event Action<TSource, int>? BatchPublished;

    /// <summary>
    /// Cache-owned bitmap. Callers may draw the returned reference but must not dispose it.
    /// </summary>
    public Bitmap Placeholder => _placeholder;

    public ThumbnailFault? Fault
    {
        get
        {
            lock (_gate)
            {
                return _fault;
            }
        }
    }

    public bool IsFaulted
    {
        get
        {
            lock (_gate)
            {
                return _fault is not null;
            }
        }
    }

    public bool IsIdle
    {
        get
        {
            lock (_gate)
            {
                return _activeJobs == 0
                    && _visible.Count == 0
                    && _completed.Count == 0
                    && _pendingDisposals == 0;
            }
        }
    }

    public Task WorkerCompletion
    {
        get
        {
            lock (_gate)
            {
                return _worker;
            }
        }
    }

    internal int VisibleCountForTest
    {
        get
        {
            lock (_gate)
            {
                return _visible.Count;
            }
        }
    }

    internal int CompletedCountForTest
    {
        get
        {
            lock (_gate)
            {
                return _completed.Count;
            }
        }
    }

    internal int PendingCountForTest
    {
        get
        {
            lock (_gate)
            {
                return _pending.Count;
            }
        }
    }

    internal bool IsFailureSuppressedForTest(TKey key)
    {
        lock (_gate)
        {
            return _failed.IsSuppressed(key);
        }
    }

    internal int FailureCountForTest
    {
        get
        {
            lock (_gate)
            {
                return _failed.Count;
            }
        }
    }

    internal int WakeCreditCountForTest
    {
        get
        {
            lock (_gate)
            {
                return _wakeCredits;
            }
        }
    }

    internal bool DrainPostedForTest
    {
        get
        {
            lock (_gate)
            {
                return _drainTicket != 0;
            }
        }
    }

    internal bool IsDisposedForTest
    {
        get
        {
            lock (_gate)
            {
                return _disposed;
            }
        }
    }

    internal bool HasCompletedForTest(TKey key)
    {
        lock (_gate)
        {
            return _completedKeys.Contains(key);
        }
    }

    internal IReadOnlyList<TSource> VisibleSourcesForTest
    {
        get
        {
            lock (_gate)
            {
                return _visible.ToArray();
            }
        }
    }

    /// <summary>
    /// Internal test-only signal raised after this worker disposes an image in any path: rejected
    /// producer output, completion eviction, capacity drop, reset or dispose. Production never
    /// subscribes.
    /// </summary>
    internal Action<Bitmap>? ImageDisposedForTest { get; set; }

    /// <summary>
    /// Internal test-only subset of <see cref="ImageDisposedForTest"/> for producer output that was
    /// rejected as stale or after shutdown.
    /// </summary>
    internal Action<Bitmap>? ProducerImageDisposedForTest { get; set; }

    /// <summary>
    /// Test-only gate that keeps a faulted worker between recording its fault and exiting. It makes
    /// the faulted-but-not-exited recovery branch deterministic without sleeping.
    /// </summary>
    internal ManualResetEventSlim? FaultExitGateForTest { get; set; }

    public bool TryGetPublished(TKey key, [NotNullWhen(true)] out Bitmap? image)
    {
        EnsureOwner();
        lock (_gate)
        {
            ThrowIfDisposed();
            return _store.TryGet(key, out image);
        }
    }

    /// <summary>
    /// Replaces the visible request set. The viewport records up to VisibleLimit distinct keys,
    /// including entries already cached, in flight, completed or suppressed; only keys that still
    /// need a producer run are queued. Queued work that is no longer visible is dropped, while an
    /// in-flight producer result stays valid for its content generation.
    /// </summary>
    public int SetVisible(IReadOnlyList<TSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        EnsureOwner();
        ReconcileStatus();
        int queued;
        bool repost;
        lock (_gate)
        {
            ThrowIfDisposed();
            _viewport.Clear();
            _visible.Clear();
            if (_fault is null)
            {
                foreach (TSource source in sources)
                {
                    if (_viewport.Count == _visibleLimit)
                    {
                        break;
                    }

                    TKey key = _keyOf(source);
                    // Cached, in-flight, completed and suppressed keys still consume a viewport
                    // slot: the completion bound guarantees a non-viewport entry to evict while
                    // the current rows stay resident.
                    if (!_viewport.Add(key)
                        || _pending.Contains(key)
                        || _failed.IsSuppressed(key)
                        || _completedKeys.Contains(key)
                        || _store.TryGet(key, out _))
                    {
                        continue;
                    }

                    _visible.Add(source);
                }
            }

            queued = _visible.Count;
            // A completed key is skipped above, so no later completion will retry a drain post that
            // failed. Repost here; PostDrain coalesces when a post is already in flight.
            repost = _completed.Count > 0 && _drainTicket == 0 && !_shutdown;
            if (queued > 0)
            {
                SignalWorkLocked();
            }
        }

        if (repost)
        {
            PostDrain();
        }

        return queued;
    }

    public void ClearVisible()
    {
        EnsureOwner();
        ReconcileStatus();
        lock (_gate)
        {
            ThrowIfDisposed();
            _visible.Clear();
            _viewport.Clear();
        }
    }

    /// <summary>
    /// Drops visible, pending, failed and published thumbnails for the next content generation.
    /// In-flight results from the previous generation are disposed by the producer. If the worker is
    /// faulted and has exited, Reset attempts one recovery after the state is clear.
    /// </summary>
    public void Reset()
    {
        EnsureOwner();
        ReconcileStatus();
        List<Bitmap> released = new();
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_fault is not null)
            {
                // A faulted worker may still be unwinding. The exit path posts one owner-thread
                // retry for this exact fault so this Reset is not lost while recovery is refused.
                _recoveryRequest = _fault;
            }

            _contentGeneration++;
            _visible.Clear();
            _pending.Clear();
            _failed.Clear();
            _viewport.Clear();
            // A posted drain that has not run yet still belongs to this cache; allow the next
            // completion or recovery to post a fresh one. The stale ticket is not current, so
            // its callback cannot drain this generation.
            _drainTicket = 0;
            DrainCompletedLocked(released);
        }

        _store.Clear();
        DisposeScheduled(released);
        TryRecover();
    }

    /// <summary>
    /// Returns before a worker blocked in the producer exits. Cleanup of the cancellation source and
    /// signal is transferred to the worker when it has not completed; process exit is the final
    /// fallback. This is not a successful shutdown claim. Dispose cancels and never releases a wake
    /// credit.
    /// </summary>
    public void Dispose()
    {
        EnsureOwner();
        bool disposeInfrastructure = false;
        List<Bitmap> released = new();
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _shutdown = true;
            _wakeCredits = 0;
            _recoveryRequest = null;
            _pendingFault = null;
            _pendingRecoveryEpoch = 0;
            _pendingRecoveryAccepted = false;
            _drainTicket = 0;
            if (!_infrastructureDisposed)
            {
                _cancel.Cancel();
            }

            _visible.Clear();
            _pending.Clear();
            _failed.Clear();
            _viewport.Clear();
            DrainCompletedLocked(released);

            if (_workerExited || _worker.IsCompleted)
            {
                if (!_infrastructureDisposed)
                {
                    _infrastructureDisposed = true;
                    disposeInfrastructure = true;
                }
            }
            else
            {
                _releaseOnExit = true;
            }
        }

        _store.Dispose();
        _placeholder.Dispose();
        DisposeScheduled(released);
        if (disposeInfrastructure)
        {
            _cancel.Dispose();
            _signal.Dispose();
        }
    }

    /// <summary>
    /// Owner-thread recovery from a terminal fault. A blocked old worker is never joined or waited
    /// for; recovery is refused until that worker has exited. The published store, completed images
    /// and placeholder are preserved; visible/pending/viewport state is cleared and the fault epoch
    /// advances so stale fault or recovery posts cannot fire.
    /// </summary>
    public bool TryRecover()
    {
        EnsureOwner();
        ReconcileStatus();
        int epoch;
        bool drain;
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            if (_fault is null || !_workerExited)
            {
                return false;
            }

            _recoveryRequest = null;
            _fault = null;
            _pendingFault = null;
            epoch = ++_faultEpoch;
            _pendingRecoveryEpoch = epoch;
            _pendingRecoveryAccepted = false;
            _visible.Clear();
            _pending.Clear();
            _viewport.Clear();
            _activeJobs = 0;
            _wakeCredits = 0;
            _workerExited = false;
            _releaseOnExit = false;
            _infrastructureDisposed = false;
            drain = _completed.Count > 0 && _drainTicket == 0 && !_shutdown;
            _signal = new SemaphoreSlim(0, 1);
            _cancel = new CancellationTokenSource();
            _worker = Task.Run(WorkAsync);
        }

        PostRecovered(epoch);
        if (drain)
        {
            PostDrain();
        }

        return true;
    }

    private async Task WorkAsync()
    {
        SemaphoreSlim signal = _signal;
        CancellationTokenSource cancel = _cancel;
        CancellationToken token = cancel.Token;
        try
        {
            while (true)
            {
                try
                {
                    await signal.WaitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }

                lock (_gate)
                {
                    if (_wakeCredits > 0)
                    {
                        _wakeCredits--;
                    }
                }

                DrainVisible(token);
                lock (_gate)
                {
                    if (_shutdown)
                    {
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            RecordFault(ex, cancel);
        }
        finally
        {
            Finish(signal, cancel);
        }
    }

    private void DrainVisible(CancellationToken token)
    {
        while (true)
        {
            TSource source;
            TKey key;
            int generation;
            lock (_gate)
            {
                if (_shutdown || _fault is not null || _visible.Count == 0)
                {
                    return;
                }

                source = _visible[0];
                _visible.RemoveAt(0);
                key = _keyOf(source);
                if (_pending.Contains(key)
                    || _failed.IsSuppressed(key)
                    || _completedKeys.Contains(key))
                {
                    continue;
                }

                _pending.Add(key);
                _activeJobs++;
                generation = _contentGeneration;
            }

            Bitmap? image = null;
            bool failed = false;
            bool ran = false;
            CompletionOutcome outcome;
            try
            {
                try
                {
                    image = _produce(source);
                    failed = image is null;
                    ran = true;
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException
                    or IOException or UnauthorizedAccessException or AmbiguousBodyException)
                {
                    failed = true;
                    ran = true;
                }
            }
            finally
            {
                outcome = CompleteJob(source, key, image, failed, ran, generation, token);
            }

            if (outcome.Disposal is { } disposal)
            {
                DisposeScheduledImage(disposal, outcome.ProducerRejected);
            }

            if (outcome.Publish)
            {
                PostDrain();
            }
        }
    }

    private CompletionOutcome CompleteJob(
        TSource source,
        TKey key,
        Bitmap? image,
        bool failed,
        bool ran,
        int generation,
        CancellationToken token)
    {
        Bitmap? disposal = null;
        bool producerRejected = false;
        bool publish = false;
        lock (_gate)
        {
            _pending.Remove(key);
            _activeJobs--;
            if (!ran)
            {
                // The producer threw outside the expected per-item failures. The boundary catches
                // it after this finally has repaired the pending/active state.
                return default;
            }

            bool observeCompletion = false;
            if (failed)
            {
                if (!_shutdown && generation == _contentGeneration)
                {
                    _failed.RecordFailure(key);
                    observeCompletion = true;
                }
            }
            else if (image is not null)
            {
                _failed.RecordSuccess(key);
                bool accepted = generation == _contentGeneration
                    && !_shutdown
                    && !token.IsCancellationRequested;
                if (!accepted)
                {
                    ScheduleDisposalLocked();
                    disposal = image;
                    producerRejected = true;
                }
                else if (_completed.Count < _completedLimit)
                {
                    AddCompletedLocked(key, source, image);
                    publish = true;
                    observeCompletion = true;
                }
                else if (!_viewport.Contains(key))
                {
                    // A completion outside the current viewport is not needed for the visible rows;
                    // keeping it would violate CompletedLimit without a row that can use it.
                    ScheduleDisposalLocked();
                    disposal = image;
                }
                else
                {
                    LinkedListNode<Completion>? victim = _completed.First;
                    while (victim is not null && _viewport.Contains(victim.Value.Key))
                    {
                        victim = victim.Next;
                    }

                    // The completed/visible bounds make this unreachable, so there is no fallback
                    // eviction that could remove a current-viewport image.
                    LinkedListNode<Completion> node = victim
                        ?? throw new InvalidOperationException(
                            "Thumbnail completion/viewport bounds are inconsistent.");
                    _completed.Remove(node);
                    _completedKeys.Remove(node.Value.Key);
                    ScheduleDisposalLocked();
                    disposal = node.Value.Image;
                    AddCompletedLocked(key, source, image);
                    publish = true;
                    observeCompletion = true;
                }
            }

            // Publish diagnostics only for the generation that accepted this completion.
            // The callback runs under the worker gate so Reset cannot clear the owner's
            // diagnostic store between the acceptance check and publication.
            if (observeCompletion)
            {
                _completionObserver?.Invoke(source);
            }
        }

        return new CompletionOutcome(publish, disposal, producerRejected);
    }

    private void AddCompletedLocked(TKey key, TSource source, Bitmap image)
    {
        _completed.AddLast(new Completion(key, source, image));
        _completedKeys.Add(key);
    }

    /// <summary>
    /// Called from the worker boundary after any unhandled producer exception. Expected per-item
    /// IO/format failures never reach this method. A fault during shutdown is swallowed because
    /// there is no live UI session left to observe it.
    /// </summary>
    private void RecordFault(Exception exception, CancellationTokenSource cancel)
    {
        ThumbnailFault? fault = null;
        bool drain = false;
        lock (_gate)
        {
            if (!_shutdown && !_disposed && !cancel.IsCancellationRequested)
            {
                _visible.Clear();
                _pending.Clear();
                _activeJobs = 0;
                _wakeCredits = 0;
                _fault = new ThumbnailFault(
                    _operation,
                    $"{_operation} thumbnails stopped after an unexpected error.",
                    exception.GetBaseException(),
                    _contentGeneration);
                _pendingFault = _fault;
                // A fault that supersedes a recovery must invalidate that recovery notification.
                _pendingRecoveryEpoch = 0;
                _pendingRecoveryAccepted = false;
                fault = _fault;
                drain = _completed.Count > 0;
            }
        }

        if (fault is null)
        {
            return;
        }

        PostFault(fault);
        FaultExitGateForTest?.Wait(TimeSpan.FromSeconds(10));
        if (drain)
        {
            PostDrain();
        }
    }

    private void PostFault(ThumbnailFault fault)
    {
        try
        {
            _sync.Post(
                state =>
                {
                    if (state is ThumbnailWorker<TKey, TSource> worker)
                    {
                        worker.RaiseFaulted(fault);
                    }
                },
                this);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // The UI context can reject work while the process is shutting down. The fault stays
            // pending for the next owner-thread reconciliation and queryable through Fault.
        }
    }

    private void RaiseFaulted(ThumbnailFault expected)
    {
        bool raise;
        lock (_gate)
        {
            raise = !_disposed
                && ReferenceEquals(_fault, expected)
                && ReferenceEquals(_pendingFault, expected);
            if (raise)
            {
                // Clear before raising so a handler that reconciles again cannot see a duplicate.
                _pendingFault = null;
            }
        }

        if (raise)
        {
            Faulted?.Invoke(this, expected);
        }
    }

    /// <summary>
    /// Owner-thread fallback for a pending fault or a recovery notification whose
    /// synchronization-context post was rejected. Pending state is cleared before the event is
    /// raised, so an accepted callback and a reconciliation pass cannot both fire it. An accepted
    /// recovery callback keeps ownership until a newer fault or recovery supersedes it.
    /// </summary>
    public void ReconcileStatus()
    {
        EnsureOwner();
        ThumbnailFault? fault = null;
        int recoveryEpoch = 0;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_pendingFault is not null && ReferenceEquals(_fault, _pendingFault))
            {
                fault = _pendingFault;
                _pendingFault = null;
            }
            else if (_fault is null
                && !_pendingRecoveryAccepted
                && _pendingRecoveryEpoch != 0
                && _pendingRecoveryEpoch == _faultEpoch)
            {
                recoveryEpoch = _pendingRecoveryEpoch;
                _pendingRecoveryEpoch = 0;
            }
        }

        if (fault is not null)
        {
            Faulted?.Invoke(this, fault);
        }
        else if (recoveryEpoch != 0)
        {
            Recovered?.Invoke(this, EventArgs.Empty);
        }
    }

    private void PostRecovered(int epoch)
    {
        try
        {
            _sync.Post(
                state =>
                {
                    if (state is ThumbnailWorker<TKey, TSource> worker)
                    {
                        worker.RaiseRecovered(epoch);
                    }
                },
                this);
            lock (_gate)
            {
                if (_pendingRecoveryEpoch == epoch)
                {
                    // An accepted callback owns delivery. Reconciliation must not preempt it:
                    // a newer fault or recovery may still invalidate this notification first.
                    _pendingRecoveryAccepted = true;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // The UI context rejected the post; the notification stays pending for the next
            // owner-thread ReconcileStatus pass.
        }
    }

    private void RaiseRecovered(int epoch)
    {
        bool raise;
        lock (_gate)
        {
            raise = !_disposed
                && _fault is null
                && _faultEpoch == epoch
                && _pendingRecoveryEpoch == epoch;
            if (raise)
            {
                _pendingRecoveryEpoch = 0;
                _pendingRecoveryAccepted = false;
            }
        }

        if (raise)
        {
            Recovered?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Finish(SemaphoreSlim signal, CancellationTokenSource cancel)
    {
        bool disposeInfrastructure;
        ThumbnailFault? retryFault = null;
        lock (_gate)
        {
            _workerExited = true;
            disposeInfrastructure = _releaseOnExit || _fault is not null;
            if (disposeInfrastructure && !_infrastructureDisposed)
            {
                _infrastructureDisposed = true;
            }
            else
            {
                disposeInfrastructure = false;
            }

            ThumbnailFault? requested = _recoveryRequest;
            if (requested is not null
                && !_disposed
                && ReferenceEquals(_fault, requested))
            {
                // One retry only, and only for the fault that asked for it. TryRecover clears the
                // request on success; a rejected post leaves the cache faulted for an explicit
                // Reset/TryRecover rather than spinning.
                retryFault = requested;
                _recoveryRequest = null;
            }
        }

        if (disposeInfrastructure)
        {
            cancel.Dispose();
            signal.Dispose();
        }

        if (retryFault is not null)
        {
            PostRecoveryRetry(retryFault);
        }
    }

    private void PostRecoveryRetry(ThumbnailFault requested)
    {
        try
        {
            _sync.Post(_ => RetryRequestedRecovery(requested), null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // The UI context is gone; the fault remains queryable and TryRecover can be retried.
        }
    }

    private void RetryRequestedRecovery(ThumbnailFault requested)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_fault, requested))
            {
                // A newer fault owns the worker now; the older request must not recover it.
                return;
            }
        }

        TryRecover();
    }

    private void PostDrain()
    {
        long ticket;
        lock (_gate)
        {
            if (_drainTicket != 0 || _shutdown)
            {
                return;
            }

            ticket = ++_drainSequence;
            _drainTicket = ticket;
        }

        try
        {
            _sync.Post(_ => Drain(ticket), null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // The UI context can reject work while the process is shutting down. Keep the completed
            // item queued so the next completion, visible pass or recovery retries the drain; the
            // final owner-thread Dispose also drains and disposes it. Only this post's ticket is
            // cleared: a newer generation may already own the drain flag.
            lock (_gate)
            {
                if (_drainTicket == ticket)
                {
                    _drainTicket = 0;
                }
            }
        }
    }

    private void Drain(long ticket)
    {
        EnsureOwner();
        Completion? last = null;
        int published = 0;
        lock (_gate)
        {
            if (ticket == 0 || ticket != _drainTicket)
            {
                // Reset and shutdown invalidate pending tickets under this lock.
                return;
            }

            _drainTicket = 0;
            while (_completed.First is { } node)
            {
                _completed.RemoveFirst();
                _completedKeys.Remove(node.Value.Key);
                Completion completion = node.Value;
                _store.Put(completion.Key, completion.Image);
                last = completion;
                published++;
            }
        }

        if (published > 0 && last is { } publishedLast)
        {
            // One event per coalesced drain batch; the source identifies the last published row.
            BatchPublished?.Invoke(publishedLast.Source, published);
        }
    }

    private void DrainCompletedLocked(List<Bitmap> released)
    {
        while (_completed.First is { } node)
        {
            _completed.RemoveFirst();
            _completedKeys.Remove(node.Value.Key);
            ScheduleDisposalLocked();
            released.Add(node.Value.Image);
        }
    }

    private void SignalWorkLocked()
    {
        if (_shutdown
            || _fault is not null
            || _visible.Count == 0
            || _wakeCredits != 0)
        {
            return;
        }

        _wakeCredits = 1;
        _signal.Release();
    }

    private void ScheduleDisposalLocked() => _pendingDisposals++;

    private void DisposeScheduled(List<Bitmap> images)
    {
        foreach (Bitmap image in images)
        {
            DisposeScheduledImage(image, producerRejected: false);
        }
    }

    private void DisposeScheduledImage(Bitmap image, bool producerRejected)
    {
        try
        {
            image.Dispose();
        }
        finally
        {
            lock (_gate)
            {
                _pendingDisposals--;
            }
        }

        ImageDisposedForTest?.Invoke(image);
        if (producerRejected)
        {
            ProducerImageDisposedForTest?.Invoke(image);
        }
    }

    private void EnsureOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            throw new InvalidOperationException(
                "Thumbnail workers must be used on the thread that created them.");
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private readonly record struct Completion(TKey Key, TSource Source, Bitmap Image);

    private readonly record struct CompletionOutcome(
        bool Publish,
        Bitmap? Disposal,
        bool ProducerRejected);
}
