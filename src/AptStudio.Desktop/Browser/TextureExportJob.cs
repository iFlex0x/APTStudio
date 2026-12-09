// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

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
    string Path);

/// <summary>
/// Holds the session lease and linked token through the background export.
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
            return new TextureExportResult(
                TextureExportKind.SessionClosed,
                destination.FullPath);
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
                destination.FullPath);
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
                // AtomicFile calls this before temp creation and after closing the temp file.
                commitChecks++;
                stage?.Invoke(commitChecks == 1
                    ? TextureExportStage.BeforeCommit
                    : TextureExportStage.AfterTempWritten);

                if (selection.Session.IsDisposed)
                {
                    throw new IOException(TextureExportMessages.ClosedSession);
                }
            },
            beforeMove: () =>
            {
                stage?.Invoke(TextureExportStage.BeforeMove);
                if (!selection.Session.TryBeginCommit(out GameSessionCommit? commit)
                    || commit is null)
                {
                    throw new IOException(TextureExportMessages.ClosedSession);
                }

                try
                {
                    stage?.Invoke(TextureExportStage.CommitGranted);
                }
                catch
                {
                    // A leaked permit blocks session disposal.
                    commit.Dispose();
                    throw;
                }

                return commit;
            },
            cancellationToken: cancellationToken);
    }
}
