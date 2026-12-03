// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Test-only stage markers for <see cref="TextureExportJob"/>. Production passes no callback and
/// never observes these boundaries.
/// </summary>
internal enum TextureExportStage
{
    BeforeCommit,
    AfterTempWritten,
    BeforeMove,
    CommitGranted,
}

internal enum TextureExportKind
{
    Exported,
    SessionClosed,
}

internal readonly record struct TextureExportResult(
    TextureExportKind Kind,
    string Path,
    bool RevisionUnavailable);

/// <summary>
/// Runs one already-confirmed single export off the UI thread. The form keeps the dialog, the
/// authority checks and all presentation; this job owns the session lease, the linked
/// cancellation source, the render/commit sequence and the one-way commit permit.
/// </summary>
internal static class TextureExportJob
{
    public static Task<TextureExportResult> RunAsync(
        TextureExportSelection selection,
        OutputDestination destination,
        CancellationToken cancellationToken = default) =>
        RunAsync(selection, destination, stage: null, cancellationToken);

    internal static async Task<TextureExportResult> RunAsync(
        TextureExportSelection selection,
        OutputDestination destination,
        Action<TextureExportStage>? stage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(destination);
        cancellationToken.ThrowIfCancellationRequested();

        if (!selection.Session.TryAcquireLease(out GameSessionLease? acquiredLease)
            || acquiredLease is null)
        {
            // A closed session is not an export failure: nothing was scheduled or written, and the
            // form shows the closed-session status without a failure dialog.
            return new TextureExportResult(
                TextureExportKind.SessionClosed,
                destination.FullPath,
                RevisionUnavailable: selection.Revision is null);
        }

        GameSessionLease lease = acquiredLease;
        CancellationTokenSource cancel;
        try
        {
            cancel = CancellationTokenSource.CreateLinkedTokenSource(
                lease.Token, cancellationToken);
        }
        catch
        {
            // No export state was published yet; drop the retained lifetime on construction failure.
            lease.Dispose();
            throw;
        }

        try
        {
            await Task.Run(
                () => Write(selection, destination, stage, cancel.Token),
                cancel.Token).ConfigureAwait(false);

            return new TextureExportResult(
                TextureExportKind.Exported,
                destination.FullPath,
                RevisionUnavailable: selection.Revision is null);
        }
        finally
        {
            cancel.Dispose();
            lease.Dispose();
        }
    }

    private static void Write(
        TextureExportSelection selection,
        OutputDestination destination,
        Action<TextureExportStage>? stage,
        CancellationToken cancellationToken)
    {
        int commitChecks = 0;
        TextureExport.WritePng(
            selection.Texture,
            destination,
            beforeCommit: () =>
            {
                // AtomicFile invokes this once before the temp exists and again after it has been
                // written and closed. The counter only separates the test stages; production runs
                // the same session and source guards on both invocations.
                commitChecks++;
                stage?.Invoke(commitChecks == 1
                    ? TextureExportStage.BeforeCommit
                    : TextureExportStage.AfterTempWritten);

                if (selection.Session.IsDisposed)
                {
                    throw new IOException(TextureInspector.ClosedSessionMessage);
                }
            },
            beforeMove: () =>
            {
                stage?.Invoke(TextureExportStage.BeforeMove);
                if (!selection.Session.TryBeginCommit(out GameSessionCommit? commit)
                    || commit is null)
                {
                    throw new IOException(TextureInspector.ClosedSessionMessage);
                }

                try
                {
                    stage?.Invoke(TextureExportStage.CommitGranted);
                }
                catch
                {
                    // A test seam that throws after the permit is granted must not leak it; a
                    // leaked permit makes a later session dispose wait forever.
                    commit.Dispose();
                    throw;
                }

                return commit;
            },
            cancellationToken: cancellationToken);
    }
}
