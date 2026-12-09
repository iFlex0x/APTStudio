// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Browser;

internal sealed class ModelExportAuthority(CancellationTokenSource cancellation)
{
    private readonly object _gate = new();
    private Task _pendingMove = Task.CompletedTask;
    private bool _revoked;

    internal void Cancel()
    {
        lock (_gate)
        {
            _revoked = true;
        }

        cancellation.Cancel();
    }

    internal Task PendingMove
    {
        get
        {
            lock (_gate)
            {
                return _pendingMove;
            }
        }
    }

    internal IDisposable BeginMove(GameSession game, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            MovePermit permit = new();
            if (_revoked || !game.TryBeginCommit(out permit.SessionCommit))
            {
                throw new OperationCanceledException("Model export authority was revoked.", token);
            }

            // Once granted, the final move can finish. Revocation never waits
            // on storage, and a session replacement can await just this move.
            _pendingMove = permit.Completion.Task;
            return permit;
        }
    }

    private sealed class MovePermit : IDisposable
    {
        internal readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal GameSessionCommit? SessionCommit;

        public void Dispose()
        {
            try
            {
                SessionCommit?.Dispose();
            }
            finally
            {
                Completion.TrySetResult();
            }
        }
    }
}
