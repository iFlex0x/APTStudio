// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.ArchiveExplorer;

internal readonly record struct ResultAuthoritySnapshot(
    int View,
    int Request,
    int Published);

/// <summary>
/// Separates the view that commands currently address from the result set that is actually on
/// screen. A new request invalidates published rows before work starts; a pending request cannot
/// authorize an export even when the requested view has not changed. Sorting advances only the view
/// and must not discard an in-flight replacement request.
/// </summary>
internal sealed class ExplorerResultAuthority
{
    private int _view;
    private int _request;
    private int _published = -1;

    internal int View => _view;
    internal int Request => _request;
    internal bool HasCurrentPublishedResults =>
        _published >= 0 && _published == _request;

    internal void ViewChanged() => _view++;

    internal int BeginRequest()
    {
        _request++;
        _published = -1;
        return _request;
    }

    internal bool IsRequestCurrent(int request) => request == _request;

    internal void Publish(int request)
    {
        if (request == _request)
        {
            _published = request;
        }
    }

    internal ResultAuthoritySnapshot Capture() => new(_view, _request, _published);

    internal bool IsCurrent(ResultAuthoritySnapshot snapshot) =>
        snapshot.View == _view
        && snapshot.Request == _request
        && snapshot.Published == _published
        && snapshot.Published == snapshot.Request;
}
