// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace AptStudio.Desktop.Tests;

/// <summary>
/// Stateful stand-in for winmm. It records prepared headers and only writes
/// completion flags while a header is still registered with the fake.
/// </summary>
internal sealed class FakeWaveOutDevice : IWaveOutDevice
{
    private readonly object _sync = new();
    private readonly List<IntPtr> _prepared = [];
    private readonly List<IntPtr> _queued = [];
    private readonly List<int> _writeLengths = [];
    private readonly HashSet<IntPtr> _liveHandles = [];
    private long _nextHandle = 0x0A0D;
    private int _openCalls;
    private int _prepareCalls;
    private int _writeCalls;
    private int _unprepareCalls;
    private int _resetCalls;
    private int _closeCalls;
    private int _writesAfterReset;
    private WaveFormatEx _format;

    public int OpenFailureCode { get; set; }

    public int? PrepareFailureIndex { get; set; }

    public int PrepareFailureCode { get; set; } = 4;

    public int WriteFailureCode { get; set; }

    public int UnprepareFailureCode { get; set; }

    public int? UnprepareFailureIndex { get; set; }

    public int ResetFailureCode { get; set; }

    public int CloseFailureCode { get; set; }

    public ManualResetEventSlim? BlockUnprepare { get; set; }

    public ManualResetEventSlim? UnprepareEntered { get; set; }

    public ManualResetEventSlim? WriteEntered { get; set; }

    public ManualResetEventSlim? ReleaseWrite { get; set; }

    public ManualResetEventSlim? ResetEntered { get; set; }

    public ManualResetEventSlim? ReleaseReset { get; set; }

    public ManualResetEventSlim? OpenEntered { get; set; }

    public ManualResetEventSlim? ReleaseOpen { get; set; }

    public ManualResetEventSlim? PrepareEntered { get; set; }

    public ManualResetEventSlim? ReleasePrepare { get; set; }

    public ManualResetEventSlim? CloseEntered { get; set; }

    public ManualResetEventSlim? ReleaseClose { get; set; }

    public int OpenCalls => Volatile.Read(ref _openCalls);

    public int PrepareCalls => Volatile.Read(ref _prepareCalls);

    public int WriteCalls => Volatile.Read(ref _writeCalls);

    public int WritesAfterReset
    {
        get
        {
            lock (_sync)
            {
                return _writesAfterReset;
            }
        }
    }

    public int UnprepareCalls => Volatile.Read(ref _unprepareCalls);

    public int ResetCalls => Volatile.Read(ref _resetCalls);

    public int CloseCalls => Volatile.Read(ref _closeCalls);

    public int LiveHandleCount
    {
        get
        {
            lock (_sync)
            {
                return _liveHandles.Count;
            }
        }
    }

    public int PreparedCount
    {
        get
        {
            lock (_sync)
            {
                return _prepared.Count;
            }
        }
    }

    public WaveFormatEx Format
    {
        get
        {
            lock (_sync)
            {
                return _format;
            }
        }
    }

    public int[] WriteLengths
    {
        get
        {
            lock (_sync)
            {
                return [.. _writeLengths];
            }
        }
    }

    public int Open(out IntPtr handle, ref WaveFormatEx format)
    {
        // Count the attempt before any test barrier so a duplicate open is
        // visible even when the first attempt is still blocked.
        Interlocked.Increment(ref _openCalls);
        OpenEntered?.Set();
        ReleaseOpen?.Wait();

        lock (_sync)
        {
            _format = format;
            if (OpenFailureCode != 0)
            {
                handle = IntPtr.Zero;
                return OpenFailureCode;
            }

            handle = new IntPtr(_nextHandle++);
            _liveHandles.Add(handle);
            return 0;
        }
    }

    public int PrepareHeader(IntPtr handle, IntPtr header)
    {
        int index;
        lock (_sync)
        {
            index = _prepareCalls++;
        }

        PrepareEntered?.Set();
        ReleasePrepare?.Wait();

        lock (_sync)
        {
            if (index == PrepareFailureIndex)
            {
                return PrepareFailureCode;
            }

            _prepared.Add(header);
            return 0;
        }
    }

    public int Write(IntPtr handle, IntPtr header)
    {
        WriteEntered?.Set();
        ReleaseWrite?.Wait();

        lock (_sync)
        {
            Interlocked.Increment(ref _writeCalls);
            if (_resetCalls > 0)
            {
                _writesAfterReset++;
            }

            if (WriteFailureCode != 0)
            {
                return WriteFailureCode;
            }

            WaveHeader value = Marshal.PtrToStructure<WaveHeader>(header);
            _writeLengths.Add(checked((int)value.BufferLength));
            _queued.Add(header);
            return 0;
        }
    }

    public int UnprepareHeader(IntPtr handle, IntPtr header)
    {
        UnprepareEntered?.Set();
        BlockUnprepare?.Wait();

        lock (_sync)
        {
            int call = _unprepareCalls++;
            bool fail = UnprepareFailureCode != 0
                && (UnprepareFailureIndex is null || UnprepareFailureIndex == call);
            if (fail)
            {
                return UnprepareFailureCode;
            }

            if (!_prepared.Remove(header))
            {
                return 34;
            }

            _queued.Remove(header);
            return 0;
        }
    }

    public int Reset(IntPtr handle)
    {
        ResetEntered?.Set();
        ReleaseReset?.Wait();

        lock (_sync)
        {
            Interlocked.Increment(ref _resetCalls);
            if (ResetFailureCode != 0)
            {
                return ResetFailureCode;
            }

            CompleteQueuedLocked();
            return 0;
        }
    }

    public int Close(IntPtr handle)
    {
        lock (_sync)
        {
            Interlocked.Increment(ref _closeCalls);
        }

        CloseEntered?.Set();
        ReleaseClose?.Wait();

        lock (_sync)
        {
            if (CloseFailureCode != 0)
            {
                // waveOutClose leaves the handle indeterminate on failure; the
                // fake keeps it live so tests can detect a reused handle.
                return CloseFailureCode;
            }

            _liveHandles.Remove(handle);
            return 0;
        }
    }

    public int CompleteOldest()
    {
        lock (_sync)
        {
            if (_queued.Count == 0)
            {
                return 0;
            }

            IntPtr header = _queued[0];
            _queued.RemoveAt(0);
            MarkDoneLocked(header);
            return 1;
        }
    }

    public int CompletePreparedHeaders()
    {
        lock (_sync)
        {
            foreach (IntPtr header in _prepared)
            {
                MarkDoneLocked(header);
            }

            return _prepared.Count;
        }
    }

    private static void MarkDoneLocked(IntPtr header)
    {
        WaveHeader value = Marshal.PtrToStructure<WaveHeader>(header);
        value.Flags |= WaveHeader.DoneFlag;
        Marshal.StructureToPtr(value, header, false);
    }

    private void CompleteQueuedLocked()
    {
        foreach (IntPtr header in _queued)
        {
            MarkDoneLocked(header);
        }

        _queued.Clear();
    }
}
