// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;
using NVorbis;

namespace AptStudio.Desktop;

/// <summary>
/// Plays an Ogg stream through winmm. Two rotating buffers keep conversion
/// and device writes independent; native memory is only released after the
/// driver confirms that it no longer owns a buffer.
/// </summary>
internal sealed class AudioPlayer : IDisposable
{
    private const int BufferFrames = 4096;
    private const int BufferCount = 2;
    private const int DefaultStopJoinTimeoutMilliseconds = 500;
    private const int MaxPendingDiagnostics = 32;
    private const string StartupCancelledMessage = "Audio playback startup was cancelled.";

    private readonly object _sync = new();
    private readonly IWaveOutDevice _device;
    private readonly INativeAllocator _allocator;
    private readonly int _stopJoinTimeoutMilliseconds;
    private readonly Action<Thread> _startThread;
    private readonly Action? _beforeOpenForTest;
    private readonly Action? _beforeCreateThreadForTest;
    private readonly Action? _beforeCommitForTest;
    private readonly Action? _afterStartForTest;
    private readonly Action? _beforeStopJoinForTest;
    private readonly List<AudioDiagnostic> _diagnostics = [];
    private Session? _session;
    private bool _disposed;
    private bool _starting;
    private bool _startupCancelled;
    private string? _faultDiagnostic;
    private long _nextGeneration;
    private long _currentGeneration;
    private int _suppressedDiagnostics;
    private int _readerDisposalsForTest;
    private long _suppressedOldestGeneration;
    private long _suppressedNewestGeneration;

    public AudioPlayer()
        : this(new WinMmWaveOutDevice(), MarshalNativeAllocator.Instance)
    {
    }

    internal AudioPlayer(IWaveOutDevice device)
        : this(device, MarshalNativeAllocator.Instance)
    {
    }

    // startThread runs under _sync and must start the thread and return, or
    // throw without starting it; it must not block. The Before* hooks run
    // synchronously on the caller thread; production callers leave them null.
    // beforeOpenForTest and beforeCommitForTest may cancel startup through the
    // public API. beforeCreateThreadForTest throws to exercise worker-construction
    // cleanup. afterStartForTest runs after the worker is committed and before
    // Play returns; production passes null. A test hook may observe the worker
    // and must not call back into the player while waiting. beforeStopJoinForTest
    // runs on the stopping thread immediately before the bounded join, after
    // RequestStop and the guard checks; it must
    // not call back into the player. A blocking hook delays the join and can
    // change the observed Completed/CleanupPending outcome, so keep it short.
    internal AudioPlayer(
        IWaveOutDevice device,
        INativeAllocator allocator,
        int stopJoinTimeoutMilliseconds = DefaultStopJoinTimeoutMilliseconds,
        Action<Thread>? startThread = null,
        Action? beforeOpenForTest = null,
        Action? beforeCreateThreadForTest = null,
        Action? beforeCommitForTest = null,
        Action? afterStartForTest = null,
        Action? beforeStopJoinForTest = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(allocator);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stopJoinTimeoutMilliseconds);
        _device = device;
        _allocator = allocator;
        _stopJoinTimeoutMilliseconds = stopJoinTimeoutMilliseconds;
        _startThread = startThread ?? (thread => thread.Start());
        _beforeOpenForTest = beforeOpenForTest;
        _beforeCreateThreadForTest = beforeCreateThreadForTest;
        _beforeCommitForTest = beforeCommitForTest;
        _afterStartForTest = afterStartForTest;
        _beforeStopJoinForTest = beforeStopJoinForTest;
    }

    public bool IsPlaying
    {
        get
        {
            lock (_sync)
            {
                return !_disposed && _session is { Phase: SessionPhase.Running };
            }
        }
    }

    internal long CurrentGeneration
    {
        get
        {
            lock (_sync)
            {
                return _currentGeneration;
            }
        }
    }

    internal int TrackedSessionCount
    {
        get
        {
            lock (_sync)
            {
                return _session is null ? 0 : 1;
            }
        }
    }

    internal bool IsStarting
    {
        get
        {
            lock (_sync)
            {
                return _starting;
            }
        }
    }

    internal bool IsFaulted
    {
        get
        {
            lock (_sync)
            {
                return _faultDiagnostic is not null;
            }
        }
    }

    // Test observer for the reader cleanup path; production code does not read it.
    internal int ReaderDisposalsForTest => Volatile.Read(ref _readerDisposalsForTest);

    public TimeSpan Position
    {
        get
        {
            Session? session;
            lock (_sync)
            {
                session = _session;
            }

            if (session is null || session.SampleRate == 0)
            {
                return TimeSpan.Zero;
            }

            long frames = Interlocked.Read(ref session.FramesDone);
            return TimeSpan.FromSeconds((double)frames / session.SampleRate);
        }
    }

    public string? TakeError()
    {
        AudioDiagnostic[] diagnostics = TakeDiagnostics();
        return diagnostics.Length == 0
            ? null
            : string.Join(Environment.NewLine, diagnostics.Select(diagnostic => diagnostic.Message));
    }

    internal AudioDiagnostic[] TakeDiagnostics()
    {
        lock (_sync)
        {
            AudioDiagnostic[] result;
            if (_suppressedDiagnostics > 0)
            {
                result = new AudioDiagnostic[_diagnostics.Count + 1];
                result[0] = new AudioDiagnostic(
                    0,
                    FormatSuppressedMessage(
                        _suppressedDiagnostics,
                        _suppressedOldestGeneration,
                        _suppressedNewestGeneration));
                _diagnostics.CopyTo(result, 1);
            }
            else
            {
                result = [.. _diagnostics];
            }

            _diagnostics.Clear();
            _suppressedDiagnostics = 0;
            _suppressedOldestGeneration = 0;
            _suppressedNewestGeneration = 0;
            return result;
        }
    }

    public void Play(byte[] ogg)
    {
        ArgumentNullException.ThrowIfNull(ogg);
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Play never cancels another caller's startup; the _starting guard below
        // refuses the duplicate instead.
        StopOutcome outcome = StopCore(cancelStartup: false);
        if (outcome is StopOutcome.CleanupPending or StopOutcome.Faulted)
        {
            throw new InvalidOperationException(UnavailableMessage());
        }

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_faultDiagnostic is not null)
            {
                throw new InvalidOperationException(UnavailableMessageLocked());
            }

            if (_session is not null)
            {
                throw new InvalidOperationException(RestartRefusalMessage(_session));
            }

            if (_starting)
            {
                throw new InvalidOperationException("Audio playback is already starting.");
            }

            _starting = true;
            _startupCancelled = false;
        }

        try
        {
            PlayCore(ogg);
        }
        finally
        {
            lock (_sync)
            {
                _starting = false;
                _startupCancelled = false;
            }
        }
    }

    private void PlayCore(byte[] ogg)
    {
        MemoryStream stream = new(ogg, writable: false);
        VorbisReader reader;
        try
        {
            reader = new VorbisReader(stream);
        }
        catch (Exception ex)
        {
            stream.Dispose();
            throw new InvalidDataException($"Ogg decode failed: {ex.Message}", ex);
        }

        int rate = reader.SampleRate;
        int channels = reader.Channels;
        int chunkBytes = checked(BufferFrames * channels * 2);
        List<BufferSlot> slots;
        try
        {
            slots = AllocateSlots(_allocator, chunkBytes);
        }
        catch (Exception ex)
        {
            List<string> cleanup = [];
            DisposeReaderAndStream(cleanup, reader, stream);
            if (cleanup.Count > 0)
            {
                ex.Data["AudioCleanup"] = string.Join(" ", cleanup);
            }

            throw;
        }

        WaveFormatEx format = new()
        {
            FormatTag = 1,
            Channels = (ushort)channels,
            SamplesPerSec = (uint)rate,
            AvgBytesPerSec = (uint)(rate * channels * 2),
            BlockAlign = (ushort)(channels * 2),
            BitsPerSample = 16,
            Size = 0,
        };

        // Test-only injection point, immediately before the pre-Open checkpoint.
        _beforeOpenForTest?.Invoke();

        // Checkpoint before Open: only the slots and reader exist, so release
        // them directly without touching the device.
        try
        {
            ThrowIfStartupCancelled();
        }
        catch (Exception ex)
        {
            List<string> cleanup = [];
            string? slotError = FreeSlots(slots);
            if (slotError is not null)
            {
                cleanup.Add($"Audio buffer cleanup failed: {slotError}");
            }

            DisposeReaderAndStream(cleanup, reader, stream);
            if (cleanup.Count == 0)
            {
                throw;
            }

            string detail = CleanupDetail(cleanup);
            if (ex is InvalidOperationException)
            {
                throw new InvalidOperationException($"{ex.Message}{detail}", ex);
            }

            ex.Data["AudioCleanup"] = detail.Trim();
            throw;
        }

        IntPtr handle;
        int openResult;
        try
        {
            openResult = _device.Open(out handle, ref format);
        }
        catch (Exception ex)
        {
            List<string> cleanup = [];
            string? slotError = FreeSlots(slots);
            if (slotError is not null)
            {
                cleanup.Add($"Audio buffer cleanup failed: {slotError}");
            }

            DisposeReaderAndStream(cleanup, reader, stream);
            if (cleanup.Count > 0)
            {
                ex.Data["AudioCleanup"] = string.Join(" ", cleanup);
            }

            throw;
        }

        if (openResult != WaveOutResult.NoError)
        {
            List<string> cleanup = [];
            string? slotError = FreeSlots(slots);
            if (slotError is not null)
            {
                cleanup.Add($"Audio buffer cleanup failed: {slotError}");
            }

            DisposeReaderAndStream(cleanup, reader, stream);
            throw new InvalidOperationException(
                $"Audio device open failed ({openResult}).{CleanupDetail(cleanup)}");
        }

        PlaybackDevice playback = new(_device, handle, slots);
        Session session;
        Thread thread;
        try
        {
            // Open succeeded, so every remaining checkpoint, including worker
            // construction, releases through the startup-failure path that
            // resets, unprepares and closes the handle.
            ThrowIfStartupCancelled();
            for (int i = 0; i < slots.Count; i++)
            {
                int prepare = playback.Prepare(slots[i]);
                if (prepare != WaveOutResult.NoError)
                {
                    throw new InvalidOperationException(
                        $"Audio buffer {i + 1} of {BufferCount} preparation failed (MMRESULT {prepare}).");
                }

                ThrowIfStartupCancelled();
            }

            session = new Session(playback, reader, stream, rate, channels);
            _beforeCreateThreadForTest?.Invoke();
            thread = new Thread(() => Run(session))
            {
                IsBackground = true,
                Name = "APTStudio audio",
            };
            session.Thread = thread;
        }
        catch (Exception ex)
        {
            PlaybackReleaseResult release = ReleasePlayback(playback);
            List<string> cleanup = [.. release.Errors];
            DisposeReaderAndStream(cleanup, reader, stream);
            if (release.OwnershipUnresolved)
            {
                LatchFault(0, release.OwnershipResult);
            }

            if (cleanup.Count == 0)
            {
                throw;
            }

            string detail = CleanupDetail(cleanup);
            if (ex is InvalidOperationException)
            {
                throw new InvalidOperationException($"{ex.Message}{detail}", ex);
            }

            ex.Data["AudioCleanup"] = detail.Trim();
            throw;
        }

        // Test-only injection point, immediately before the commit lock.
        _beforeCommitForTest?.Invoke();

        Exception? startError = null;
        bool committed = false;
        bool cancelledAtCommit = false;
        lock (_sync)
        {
            if (_startupCancelled || _disposed)
            {
                // Never throw under _sync: record the reason and use the single
                // post-lock release path below.
                cancelledAtCommit = true;
            }
            else if (_faultDiagnostic is null && _session is null)
            {
                session.Generation = ++_nextGeneration;
                _currentGeneration = session.Generation;
                session.Phase = SessionPhase.Running;
                _session = session;
                try
                {
                    Debug.Assert(session.Generation > 0, "Generation must be consumed before starting the worker.");
                    _startThread(thread);
                    committed = true;
                }
                catch (Exception ex)
                {
                    _session = null;
                    startError = ex;
                }
            }
        }

        if (!committed)
        {
            PlaybackReleaseResult release = ReleasePlayback(playback);
            List<string> cleanup = [.. release.Errors];
            DisposeReaderAndStream(cleanup, reader, stream);
            if (release.OwnershipUnresolved)
            {
                LatchFault(0, release.OwnershipResult);
            }

            string detail = CleanupDetail(cleanup);
            if (startError is not null)
            {
                throw new InvalidOperationException(
                    $"Audio playback worker failed to start.{detail}",
                    startError);
            }

            if (cancelledAtCommit)
            {
                throw new InvalidOperationException($"{StartupCancelledMessage}{detail}");
            }

            throw new InvalidOperationException(
                $"Audio playback was cancelled before the worker started.{detail}");
        }

        // Test-only timing point after the worker is committed but before Play
        // returns to the UI caller. Production passes null.
        _afterStartForTest?.Invoke();
    }

    // Only called on the caller-owned startup path; a committed session is
    // released by its worker and never observes this flag.
    private void ThrowIfStartupCancelled()
    {
        lock (_sync)
        {
            if (!_startupCancelled && !_disposed)
            {
                return;
            }
        }

        throw new InvalidOperationException(StartupCancelledMessage);
    }

    public StopOutcome Stop() => StopCore(cancelStartup: true);

    private StopOutcome StopCore(bool cancelStartup)
    {
        Session? session;
        bool alreadyWaited;
        lock (_sync)
        {
            if (_faultDiagnostic is not null)
            {
                return StopOutcome.Faulted;
            }

            session = _session;
            if (session is null)
            {
                if (!_starting)
                {
                    return StopOutcome.Idle;
                }

                if (cancelStartup)
                {
                    // The startup caller still owns every native resource; it
                    // observes this flag at its next checkpoint and releases.
                    _startupCancelled = true;
                }

                return StopOutcome.Starting;
            }

            if (session.Phase == SessionPhase.Running)
            {
                session.Phase = SessionPhase.Stopping;
            }

            alreadyWaited = session.StopWaitIssued;
            session.StopWaitIssued = true;
        }

        session.RequestStop();
        if (alreadyWaited)
        {
            // One bounded wait per session. Later Stop/Dispose calls report the
            // still-tracked session immediately instead of re-entering shutdown.
            return StopOutcome.CleanupPending;
        }

        Thread? thread = session.Thread;
        if (thread is null
            || thread == Thread.CurrentThread
            || thread.ThreadState == System.Threading.ThreadState.Unstarted)
        {
            return StopOutcome.CleanupPending;
        }

        // Test-only injection point, immediately before the bounded join.
        _beforeStopJoinForTest?.Invoke();

        if (!thread.Join(_stopJoinTimeoutMilliseconds))
        {
            RecordDiagnostic(
                session.Generation,
                $"Audio stop timed out after {_stopJoinTimeoutMilliseconds} ms; "
                + $"native cleanup remains owned by the audio worker (session {session.Generation}).");
            return StopOutcome.CleanupPending;
        }

        lock (_sync)
        {
            return _faultDiagnostic is not null ? StopOutcome.Faulted : StopOutcome.Completed;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        // Bounded and idempotent: a worker that still owns native cleanup keeps
        // that ownership; Dispose never resets, frees or closes on its behalf.
        Stop();
    }

    private void Run(Session session)
    {
        try
        {
            float[] samples = new float[BufferFrames * session.Channels];
            short[] pcm = new short[BufferFrames * session.Channels];
            int next = 0;
            while (!session.StopRequested)
            {
                BufferSlot slot = session.Playback.Slots[next];
                if (slot.State == BufferState.Queued)
                {
                    if (!session.Playback.IsDone(slot))
                    {
                        Thread.Sleep(4);
                        continue;
                    }

                    CompleteBuffer(session, slot);
                }

                int read = session.Reader.ReadSamples(samples, 0, samples.Length);
                if (read == 0)
                {
                    break;
                }

                int frames = read / session.Channels;
                if (frames == 0)
                {
                    continue;
                }

                int total = frames * session.Channels;
                for (int i = 0; i < total; i++)
                {
                    pcm[i] = (short)Math.Clamp(samples[i] * 32767f, -32768f, 32767f);
                }

                if (session.StopRequested)
                {
                    break;
                }

                Marshal.Copy(pcm, 0, slot.Data, total);
                if (!session.Playback.TryWrite(slot, checked((uint)(total * 2)), frames, out int write))
                {
                    if (write != WaveOutResult.NoError)
                    {
                        RecordDiagnostic(
                            session.Generation,
                            $"Audio playback write failed (MMRESULT {write}); playback stopped.");
                    }

                    return;
                }

                next = (next + 1) % BufferCount;
            }

            if (!session.StopRequested)
            {
                Drain(session);
            }
        }
        catch (Exception ex)
        {
            if (!session.StopRequested)
            {
                RecordDiagnostic(session.Generation, $"Playback failed: {ex.Message}");
            }
        }
        finally
        {
            lock (_sync)
            {
                session.Phase = SessionPhase.Releasing;
            }

            PlaybackReleaseResult release = ReleasePlayback(session.Playback);
            List<string> errors = [.. release.Errors];
            DisposeReaderAndStream(errors, session.Reader, session.Stream);
            foreach (string error in errors)
            {
                RecordDiagnostic(session.Generation, error);
            }

            lock (_sync)
            {
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                }

                if (release.OwnershipUnresolved)
                {
                    LatchFaultLocked(session.Generation, release.OwnershipResult);
                }
            }
        }
    }

    private static void Drain(Session session)
    {
        while (!session.StopRequested)
        {
            bool pending = false;
            foreach (BufferSlot slot in session.Playback.Slots)
            {
                if (slot.State != BufferState.Queued)
                {
                    continue;
                }

                if (session.Playback.IsDone(slot))
                {
                    CompleteBuffer(session, slot);
                }
                else
                {
                    pending = true;
                }
            }

            if (!pending)
            {
                return;
            }

            Thread.Sleep(10);
        }
    }

    private static void CompleteBuffer(Session session, BufferSlot slot)
    {
        slot.State = BufferState.Done;
        Interlocked.Add(ref session.FramesDone, slot.QueuedFrames);
        slot.QueuedFrames = 0;
    }

    private void RecordDiagnostic(long generation, string message)
    {
        lock (_sync)
        {
            AddDiagnosticLocked(generation, message);
        }
    }

    private void AddDiagnosticLocked(long generation, string message)
    {
        if (_diagnostics.Count == MaxPendingDiagnostics)
        {
            AudioDiagnostic dropped = _diagnostics[0];
            _diagnostics.RemoveAt(0);
            if (_suppressedDiagnostics == 0)
            {
                _suppressedOldestGeneration = dropped.Generation;
            }

            _suppressedNewestGeneration = dropped.Generation;
            _suppressedDiagnostics++;
        }

        _diagnostics.Add(new AudioDiagnostic(generation, message));
    }

    private void LatchFault(long generation, int ownershipResult)
    {
        lock (_sync)
        {
            LatchFaultLocked(generation, ownershipResult);
        }
    }

    private void LatchFaultLocked(long generation, int ownershipResult)
    {
        if (_faultDiagnostic is not null)
        {
            return;
        }

        string diagnostic = FaultMessage(generation, ownershipResult);
        _faultDiagnostic = diagnostic;
        AddDiagnosticLocked(generation, diagnostic);
    }

    private string UnavailableMessage()
    {
        lock (_sync)
        {
            return UnavailableMessageLocked();
        }
    }

    private string UnavailableMessageLocked()
    {
        if (_faultDiagnostic is not null)
        {
            return _faultDiagnostic;
        }

        return _session is null
            ? "Audio playback is unavailable while native cleanup is pending."
            : RestartRefusalMessage(_session);
    }

    private static string RestartRefusalMessage(Session session) =>
        "Audio playback cannot start while the previous session still owns native cleanup "
        + $"(session {session.Generation}, {session.Phase}).";

    private static string FaultMessage(long generation, int ownershipResult)
    {
        string identity = generation == 0 ? "startup cleanup" : $"session {generation}";
        string detail = ownershipResult != WaveOutResult.NoError
            ? $"MMRESULT {ownershipResult}"
            : "unexpected cleanup failure";
        return $"Audio device unavailable after unresolved native ownership ({identity}, {detail}). "
            + "Restart the application to reinitialize audio.";
    }

    internal static string FormatSuppressedMessage(
        int count,
        long oldestGeneration,
        long newestGeneration)
    {
        string identity;
        if (oldestGeneration == 0 && newestGeneration == 0)
        {
            identity = "startup cleanup";
        }
        else if (oldestGeneration == 0)
        {
            identity = newestGeneration == 1
                ? "startup cleanup and session 1"
                : $"startup cleanup and sessions 1-{newestGeneration}";
        }
        else
        {
            identity = oldestGeneration == newestGeneration
                ? $"session {oldestGeneration}"
                : $"sessions {oldestGeneration}-{newestGeneration}";
        }

        string noun = count == 1 ? "diagnostic was" : "diagnostics were";
        return $"{count} earlier audio {noun} suppressed ({identity}).";
    }

    private static List<BufferSlot> AllocateSlots(INativeAllocator allocator, int chunkBytes)
    {
        List<BufferSlot> slots = new(BufferCount);
        try
        {
            for (int i = 0; i < BufferCount; i++)
            {
                slots.Add(BufferSlot.Allocate(allocator, chunkBytes));
            }

            return slots;
        }
        catch (Exception ex)
        {
            string? cleanup = FreeSlots(slots);
            if (cleanup is not null)
            {
                ex.Data["AudioCleanup"] = cleanup;
            }

            throw;
        }
    }

    private static string? FreeSlots(List<BufferSlot> slots)
    {
        string? error = null;
        foreach (BufferSlot slot in slots)
        {
            try
            {
                slot.ReleaseAllocated();
            }
            catch (Exception ex)
            {
                error = error is null ? ex.Message : error + "; " + ex.Message;
            }
        }

        return error;
    }

    private static PlaybackReleaseResult ReleasePlayback(PlaybackDevice playback)
    {
        try
        {
            return playback.Release();
        }
        catch (Exception ex)
        {
            return new PlaybackReleaseResult(
                [$"Audio device cleanup failed; native handle may remain: {ex.Message}"],
                OwnershipUnresolved: true,
                OwnershipResult: WaveOutResult.NoError);
        }
    }

    private void DisposeReaderAndStream(
        List<string> errors,
        VorbisReader reader,
        MemoryStream stream)
    {
        try
        {
            reader.Dispose();
            Interlocked.Increment(ref _readerDisposalsForTest);
        }
        catch (Exception ex)
        {
            errors.Add($"Audio reader cleanup failed: {ex.Message}");
        }

        try
        {
            stream.Dispose();
        }
        catch (Exception ex)
        {
            errors.Add($"Audio stream cleanup failed: {ex.Message}");
        }
    }

    private static string CleanupDetail(IReadOnlyList<string> errors) =>
        errors.Count == 0 ? string.Empty : " " + string.Join(" ", errors);

    internal enum StopOutcome
    {
        Idle,
        Starting,
        Completed,
        CleanupPending,
        Faulted,
    }

    internal enum SessionPhase
    {
        Running,
        Stopping,
        Releasing,
    }

    internal readonly record struct AudioDiagnostic(long Generation, string Message);

    // OwnershipResult is the first nonzero MMRESULT (unprepare or close) that
    // left native ownership unresolved, or 0 when an exception did.
    internal readonly record struct PlaybackReleaseResult(
        IReadOnlyList<string> Errors,
        bool OwnershipUnresolved,
        int OwnershipResult);

    internal enum BufferState
    {
        Allocated,
        Prepared,
        Queued,
        Done,
        Released,
    }

    internal sealed class BufferSlot
    {
        private readonly INativeAllocator _allocator;

        private BufferSlot(INativeAllocator allocator)
        {
            _allocator = allocator;
        }

        public IntPtr Header;
        public IntPtr Data;
        public BufferState State;
        public int QueuedFrames;

        public static BufferSlot Allocate(INativeAllocator allocator, int bytes)
        {
            IntPtr data = IntPtr.Zero;
            IntPtr header = IntPtr.Zero;
            try
            {
                data = allocator.Alloc(bytes);
                WaveHeader value = new()
                {
                    Data = data,
                    BufferLength = checked((uint)bytes),
                };
                header = allocator.Alloc(Marshal.SizeOf<WaveHeader>());
                Marshal.StructureToPtr(value, header, false);
                return new BufferSlot(allocator)
                {
                    Header = header,
                    Data = data,
                    State = BufferState.Allocated,
                };
            }
            catch (Exception ex)
            {
                List<string> cleanup = [];
                if (header != IntPtr.Zero)
                {
                    try
                    {
                        allocator.Free(header);
                    }
                    catch (Exception freeError)
                    {
                        cleanup.Add($"Audio header cleanup failed: {freeError.Message}");
                    }
                }

                if (data != IntPtr.Zero)
                {
                    try
                    {
                        allocator.Free(data);
                    }
                    catch (Exception freeError)
                    {
                        cleanup.Add($"Audio data cleanup failed: {freeError.Message}");
                    }
                }

                if (cleanup.Count > 0)
                {
                    ex.Data["AudioCleanup"] = string.Join(" ", cleanup);
                }

                throw;
            }
        }

        public void MarkDone()
        {
            State = BufferState.Done;
        }

        public void ReleaseAllocated()
        {
            Debug.Assert(State == BufferState.Allocated, "Only unprepared allocations may be released.");
            Release();
        }

        public void ReleaseUnprepared()
        {
            Debug.Assert(State == BufferState.Done, "Buffers must be unprepared before release.");
            Release();
        }

        private void Release()
        {
            if (Header != IntPtr.Zero)
            {
                _allocator.Free(Header);
                Header = IntPtr.Zero;
            }

            if (Data != IntPtr.Zero)
            {
                _allocator.Free(Data);
                Data = IntPtr.Zero;
            }

            State = BufferState.Released;
        }
    }

    /// <summary>
    /// Owns one waveOut handle and serializes every native operation on it.
    /// Releasing is a single transaction: reset, unprepare what the driver
    /// confirms is free, then close.
    /// </summary>
    internal sealed class PlaybackDevice
    {
        private readonly IWaveOutDevice _device;
        private readonly object _gate = new();
        private readonly IReadOnlyList<BufferSlot> _slots;
        private IntPtr _handle;
        private bool _closeIssued;
        private bool _released;
        private volatile bool _stopRequested;

        public PlaybackDevice(IWaveOutDevice device, IntPtr handle, IReadOnlyList<BufferSlot> slots)
        {
            _device = device;
            _handle = handle;
            _slots = slots;
        }

        public IReadOnlyList<BufferSlot> Slots => _slots;

        public void RequestStop() => _stopRequested = true;

        public int Prepare(BufferSlot slot)
        {
            lock (_gate)
            {
                int result = _device.PrepareHeader(_handle, slot.Header);
                if (result == WaveOutResult.NoError)
                {
                    slot.State = BufferState.Prepared;
                }

                return result;
            }
        }

        public bool TryWrite(BufferSlot slot, uint bytes, int frames, out int result)
        {
            lock (_gate)
            {
                // Stop marks the device before resetting, so a write that
                // arrives after the reset cannot enqueue a new buffer.
                if (_closeIssued || _stopRequested)
                {
                    result = WaveOutResult.NoError;
                    return false;
                }

                WaveHeader value = Marshal.PtrToStructure<WaveHeader>(slot.Header);
                value.BufferLength = bytes;
                value.Flags &= ~WaveHeader.DoneFlag;
                Marshal.StructureToPtr(value, slot.Header, false);
                result = _device.Write(_handle, slot.Header);
                if (result == WaveOutResult.NoError)
                {
                    slot.State = BufferState.Queued;
                    slot.QueuedFrames = frames;
                    return true;
                }

                return false;
            }
        }

        public bool IsDone(BufferSlot slot)
        {
            lock (_gate)
            {
                return !_closeIssued && WaveHeader.IsDone(slot.Header);
            }
        }

        public PlaybackReleaseResult Release()
        {
            lock (_gate)
            {
                if (_released)
                {
                    return new PlaybackReleaseResult(
                        [],
                        OwnershipUnresolved: false,
                        OwnershipResult: WaveOutResult.NoError);
                }

                List<string> errors = [];
                bool ownershipUnresolved = false;
                int ownershipResult = WaveOutResult.NoError;
                try
                {
                    if (!_closeIssued)
                    {
                        int reset = _device.Reset(_handle);
                        if (reset != WaveOutResult.NoError)
                        {
                            errors.Add($"Audio device reset failed (MMRESULT {reset}).");
                        }
                    }

                    for (int i = 0; i < _slots.Count; i++)
                    {
                        BufferSlot slot = _slots[i];
                        switch (slot.State)
                        {
                            case BufferState.Allocated:
                                slot.ReleaseAllocated();
                                break;
                            case BufferState.Prepared:
                            case BufferState.Queued:
                            case BufferState.Done:
                                int unprepare = _device.UnprepareHeader(_handle, slot.Header);
                                if (unprepare == WaveOutResult.NoError)
                                {
                                    slot.MarkDone();
                                    slot.ReleaseUnprepared();
                                }
                                else
                                {
                                    // A nonzero result, including WAVERR_STILLPLAYING (33),
                                    // leaves ownership with the driver. Retain both blocks.
                                    errors.Add(
                                        $"Audio buffer {i + 1} unprepare failed (MMRESULT {unprepare}); "
                                        + "its memory is retained because the driver may still own it.");
                                    if (!ownershipUnresolved)
                                    {
                                        ownershipResult = unprepare;
                                    }

                                    ownershipUnresolved = true;
                                }

                                break;
                            case BufferState.Released:
                                break;
                        }
                    }

                    if (!_closeIssued)
                    {
                        _closeIssued = true;
                        int close = _device.Close(_handle);
                        if (close != WaveOutResult.NoError)
                        {
                            // waveOutClose leaves the handle indeterminate on failure
                            // and no owner remains to retry it. Abandoning the handle
                            // is a deliberate, reported leak, never a reuse.
                            errors.Add(
                                $"Audio device close failed (MMRESULT {close}); device handle abandoned.");
                            if (!ownershipUnresolved)
                            {
                                ownershipResult = close;
                            }

                            ownershipUnresolved = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // An exception after a real unprepare/close failure must not
                    // replace the recorded MMRESULT with a generic reason.
                    errors.Add($"Audio device cleanup failed; native handle may remain: {ex.Message}");
                    ownershipUnresolved = true;
                }

                _handle = IntPtr.Zero;
                _released = true;
                return new PlaybackReleaseResult(errors, ownershipUnresolved, ownershipResult);
            }
        }
    }

    private sealed class Session
    {
        public Session(
            PlaybackDevice playback,
            VorbisReader reader,
            MemoryStream stream,
            int sampleRate,
            int channels)
        {
            Playback = playback;
            Reader = reader;
            Stream = stream;
            SampleRate = sampleRate;
            Channels = channels;
        }

        public volatile bool StopRequested;

        public PlaybackDevice Playback { get; }

        public VorbisReader Reader { get; }

        public MemoryStream Stream { get; }

        public int SampleRate { get; }

        public int Channels { get; }

        public long Generation { get; set; }

        // Phase and StopWaitIssued are guarded by AudioPlayer._sync.
        public SessionPhase Phase { get; set; }

        public bool StopWaitIssued { get; set; }

        public long FramesDone;

        public Thread? Thread { get; set; }

        public void RequestStop()
        {
            StopRequested = true;
            Playback.RequestStop();
        }
    }
}
