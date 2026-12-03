// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Reference-counted owner for one cancellation source. The creator starts with one reference;
/// every additional consumer retains the scope and releases it when its work finishes. The source
/// is disposed after the last release, never while a cancel is in flight. The token is captured
/// once so no caller reads it from a disposed source.
/// </summary>
internal sealed class CancellationScope
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _source = new();
    private int _references = 1;
    private int _cancelling;
    private bool _disposed;

    public CancellationScope() => Token = _source.Token;

    public CancellationToken Token { get; }

    public void Cancel()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _cancelling++;
        }

        try
        {
            _source.Cancel();
        }
        finally
        {
            lock (_gate)
            {
                _cancelling--;
                if (_references == 0 && _cancelling == 0)
                {
                    DisposeSource();
                }
            }
        }
    }

    public void Retain()
    {
        lock (_gate)
        {
            if (_references == 0)
            {
                throw new ObjectDisposedException(nameof(CancellationScope));
            }

            _references++;
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            if (_references == 0)
            {
                throw new InvalidOperationException("CancellationScope released twice.");
            }

            _references--;
            if (_references == 0 && _cancelling == 0)
            {
                DisposeSource();
            }
        }
    }

    private void DisposeSource()
    {
        _disposed = true;
        _source.Dispose();
    }
}
