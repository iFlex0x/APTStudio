// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

/// <summary>
/// Owns the shared single/batch command state for the texture and audio export controllers.
/// Each controller keeps its own dialog and export pipeline; this type only prevents two
/// commands from running at once and gives the active batch one lifetime-linked cancellation
/// source that the controller disposes after its worker ends.
/// </summary>
internal abstract class ExportCommandController : IDisposable
{
    private readonly Func<GameSession?> _session;
    private readonly CancellationToken _lifetime;
    private readonly string _busyMessage;
    private CancellationTokenSource? _batch;
    private bool _singleActive;
    private bool _disposed;

    protected ExportCommandController(
        Func<GameSession?> session,
        CancellationToken lifetime,
        string busyMessage)
    {
        _session = session;
        _lifetime = lifetime;
        _busyMessage = busyMessage;
    }

    internal event Action<string>? Status;

    protected GameSession? CurrentSession => _session();

    protected CancellationToken Lifetime => _lifetime;

    internal bool IsBatchRunning => _batch is not null;

    internal bool IsBusy => _batch is not null || _singleActive;

    internal void CancelBatch() => _batch?.Cancel();

    protected bool TryBeginSingle()
    {
        if (_disposed)
        {
            return false;
        }

        if (_batch is not null || _singleActive)
        {
            ReportStatus(_busyMessage);
            return false;
        }

        _singleActive = true;
        return true;
    }

    protected void EndSingle() => _singleActive = false;

    protected bool TryBeginBatch(out CancellationTokenSource? cancel)
    {
        cancel = null;
        if (_disposed)
        {
            return false;
        }

        if (_batch is not null || _singleActive)
        {
            ReportStatus(_busyMessage);
            return false;
        }

        cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _batch = cancel;
        return true;
    }

    protected void EndBatch(CancellationTokenSource cancel)
    {
        if (ReferenceEquals(_batch, cancel))
        {
            _batch = null;
        }

        cancel.Dispose();
    }

    protected void ReportStatus(string text) => Status?.Invoke(text);

    protected static bool IsSameSession(GameSession? expected, GameSession? current) =>
        expected is not null && ReferenceEquals(expected, current) && !expected.IsDisposed;

    protected static bool IsExpectedFailure(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        // The active operation owns the linked source and disposes it after its worker ends.
        _batch?.Cancel();
    }
}
