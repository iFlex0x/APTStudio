// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace AptStudio.Desktop.ArchiveExplorer;

internal static class ClipboardText
{
    /// <summary>
    /// Copies text without letting a clipboard held by another process tear down the caller.
    /// The optional setter keeps the failure path testable without taking the shared clipboard.
    /// </summary>
    internal static bool TrySet(string text, Action<string>? set = null)
    {
        try
        {
            (set ?? Clipboard.SetText)(text);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }
}
