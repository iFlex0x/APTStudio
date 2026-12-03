// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Owner-thread-affine export activity for texture batch and single-file exports. The coordinator
/// owns the active-export flags, the batch cancellation source and the close-after-export request.
/// Dialog capture, destination validation and user-facing presentation remain in the form; the
/// existing batch and single-file jobs still perform the actual work.
/// </summary>
internal sealed class TextureExportCoordinator
{
    internal delegate Task<TextureBatchExportResult> BatchRunner(
        TextureBatchSelection selection,
        string folder,
        IProgress<int>? progress,
        CancellationToken cancellationToken);

    internal delegate Task<TextureExportResult> SingleRunner(
        TextureExportSelection selection,
        OutputDestination destination);

    private readonly BatchRunner _batchRunner;
    private readonly SingleRunner _singleRunner;
    private CancellationTokenSource? _batchCancel;
    private bool _batchRunning;
    private bool _singleRunning;
    private bool _closeAfterExport;

    internal TextureExportCoordinator(
        BatchRunner? batchRunner = null,
        SingleRunner? singleRunner = null)
    {
        _batchRunner = batchRunner
            ?? (static (selection, folder, progress, token) => Task.Run(
                () => TextureBatchExport.Run(
                    selection.Session,
                    folder,
                    selection.Entries,
                    progress,
                    token),
                token));
        _singleRunner = singleRunner
            ?? (static (selection, destination) =>
                TextureExportJob.RunAsync(selection, destination));
    }

    internal bool IsBatchRunning => _batchRunning;

    internal bool IsSingleRunning => _singleRunning;

    internal bool IsBusy => _batchRunning || _singleRunning;

    internal bool CloseAfterExportRequested => _closeAfterExport;

    internal void CancelBatch() => _batchCancel?.Cancel();

    internal void CancelAll() => _batchCancel?.Cancel();

    /// <summary>
    /// Marks that the form should close after the active export settles. A batch export is
    /// cancelled because its cancellation source is owned here; a single commit already in flight
    /// is allowed to finish.
    /// </summary>
    internal void RequestCloseAfterExport()
    {
        _closeAfterExport = true;
        _batchCancel?.Cancel();
    }

    internal bool ConsumeCloseAfterExport()
    {
        bool requested = _closeAfterExport;
        _closeAfterExport = false;
        return requested;
    }

    internal async Task<TextureBatchExportResult> RunBatchAsync(
        TextureBatchSelection selection,
        string folder,
        IProgress<int>? progress)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (IsBusy)
        {
            throw new InvalidOperationException("Another texture export is already running.");
        }

        _batchRunning = true;
        CancellationTokenSource cancel = new();
        _batchCancel = cancel;
        try
        {
            return await _batchRunner(selection, folder, progress, cancel.Token);
        }
        finally
        {
            if (ReferenceEquals(_batchCancel, cancel))
            {
                _batchCancel = null;
            }

            _batchRunning = false;
            cancel.Dispose();
        }
    }

    internal async Task<TextureExportResult> RunSingleAsync(
        TextureExportSelection selection,
        OutputDestination destination)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(destination);
        if (IsBusy)
        {
            throw new InvalidOperationException("Another texture export is already running.");
        }

        _singleRunning = true;
        try
        {
            return await _singleRunner(selection, destination);
        }
        finally
        {
            _singleRunning = false;
        }
    }
}
