// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AptStudio.Desktop.Tests;

internal static class PostedInput
{
    private const uint KeyDownMessage = 0x0100;
    private const uint KeyUpMessage = 0x0101;
    private const uint MouseMoveMessage = 0x0200;
    private const uint LeftDownMessage = 0x0201;
    private const uint LeftUpMessage = 0x0202;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    public static void Key(Control control, Keys key)
    {
        Post(control, KeyDownMessage, (nint)key, 0);
        Post(control, KeyUpMessage, (nint)key, 0);
    }

    public static void MouseDown(Control control, int x, int y, bool immediate = false) =>
        Mouse(control, LeftDownMessage, 1, Pack(x, y), immediate);

    public static void MouseMove(Control control, int x, int y, bool immediate = false) =>
        Mouse(control, MouseMoveMessage, 1, Pack(x, y), immediate);

    public static void MouseUp(Control control, int x, int y, bool immediate = false) =>
        Mouse(control, LeftUpMessage, 0, Pack(x, y), immediate);

    private static void Mouse(Control control, uint message, nint wParam, nint lParam, bool immediate)
    {
        if (immediate)
        {
            Assert.True(control.IsHandleCreated);
            Assert.False(control.InvokeRequired);
            SendMessage(control.Handle, message, wParam, lParam);
        }
        else
        {
            Post(control, message, wParam, lParam);
        }
    }

    private static void Post(Control control, uint message, nint wParam, nint lParam)
    {
        nint handle = control.Handle;
        if (!PostMessage(handle, message, wParam, lParam))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                $"PostMessage 0x{message:X} failed for window 0x{handle:X}.");
        }
    }

    private static nint Pack(int x, int y) => (y << 16) | (x & 0xFFFF);
}
