// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed record BrowseLocation(
    string? Archive,
    AssetTypes Types,
    string Query,
    AssetDisplay Display,
    TextureFilter Filter,
    AssetTarget? Target,
    WorkspaceNavigationState State,
    int? Scroll = null,
    bool Exact = true);

internal sealed class BrowseHistory
{
    // Entries can retain a skin preview and its decoded parts; cap the depth so a long
    // browsing session does not keep every visited model graph alive.
    internal const int MaximumDepth = 32;

    private readonly Stack<BrowseLocation> _back = new();
    private readonly Stack<BrowseLocation> _forward = new();

    internal bool CanGoBack => _back.Count > 0;

    internal bool CanGoForward => _forward.Count > 0;

    internal int BackCountForTest => _back.Count;

    internal void Push(BrowseLocation current)
    {
        _back.Push(current);
        Trim(_back);
        _forward.Clear();
    }

    internal bool TryBack(
        BrowseLocation current,
        [NotNullWhen(true)] out BrowseLocation? target)
    {
        if (_back.TryPop(out BrowseLocation? previous))
        {
            _forward.Push(current);
            Trim(_forward);
            target = previous;
            return true;
        }

        target = null;
        return false;
    }

    internal bool TryForward(
        BrowseLocation current,
        [NotNullWhen(true)] out BrowseLocation? target)
    {
        if (_forward.TryPop(out BrowseLocation? next))
        {
            _back.Push(current);
            Trim(_back);
            target = next;
            return true;
        }

        target = null;
        return false;
    }

    private static void Trim(Stack<BrowseLocation> stack)
    {
        if (stack.Count <= MaximumDepth)
        {
            return;
        }

        BrowseLocation[] keep = stack.Take(MaximumDepth).ToArray();
        stack.Clear();
        for (int index = keep.Length - 1; index >= 0; index--)
        {
            stack.Push(keep[index]);
        }
    }

    internal void Clear()
    {
        _back.Clear();
        _forward.Clear();
    }
}
