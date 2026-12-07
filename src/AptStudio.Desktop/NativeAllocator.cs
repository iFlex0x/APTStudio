// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace AptStudio.Desktop;

/// <summary>
/// Allocation seam for the unmanaged header and sample blocks. Tests use it
/// to prove that the managed free path runs exactly once per allocation.
/// </summary>
internal interface INativeAllocator
{
    IntPtr Alloc(int bytes);

    void Free(IntPtr pointer);
}

internal sealed class MarshalNativeAllocator : INativeAllocator
{
    public static MarshalNativeAllocator Instance { get; } = new();

    private MarshalNativeAllocator()
    {
    }

    public IntPtr Alloc(int bytes) => Marshal.AllocHGlobal(bytes);

    public void Free(IntPtr pointer) => Marshal.FreeHGlobal(pointer);
}
