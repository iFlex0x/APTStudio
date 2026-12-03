// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace AptStudio.Desktop.Tests;

/// <summary>
/// Tracks every unmanaged block handed to the player. A free of an unknown or
/// already-freed pointer is counted and not passed to Marshal, so a double free
/// fails the test instead of corrupting the test host.
/// </summary>
internal sealed class TrackingNativeAllocator : INativeAllocator
{
    private readonly object _sync = new();
    private readonly HashSet<IntPtr> _outstanding = [];
    private int _allocations;
    private int _freeCalls;
    private int _invalidFrees;

    public bool ThrowOnFree { get; set; }

    public int Allocations
    {
        get
        {
            lock (_sync)
            {
                return _allocations;
            }
        }
    }

    public int FreeCalls
    {
        get
        {
            lock (_sync)
            {
                return _freeCalls;
            }
        }
    }

    public int InvalidFrees
    {
        get
        {
            lock (_sync)
            {
                return _invalidFrees;
            }
        }
    }

    public int OutstandingCount
    {
        get
        {
            lock (_sync)
            {
                return _outstanding.Count;
            }
        }
    }

    public IntPtr Alloc(int bytes)
    {
        IntPtr pointer = Marshal.AllocHGlobal(bytes);
        lock (_sync)
        {
            _outstanding.Add(pointer);
            _allocations++;
        }

        return pointer;
    }

    public void Free(IntPtr pointer)
    {
        bool known;
        lock (_sync)
        {
            if (ThrowOnFree)
            {
                throw new InvalidOperationException("simulated free failure");
            }

            known = _outstanding.Remove(pointer);
            if (known)
            {
                _freeCalls++;
            }
            else
            {
                _invalidFrees++;
            }
        }

        if (known)
        {
            Marshal.FreeHGlobal(pointer);
        }
    }
}
