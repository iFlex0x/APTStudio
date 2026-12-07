// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Audio;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class AudioWorkspace : UserControl
{
    private readonly ResearchAssets _assets;
    private readonly AudioEntry _entry;
    private readonly CancellationToken _lifetime;
    private readonly AudioExportController _export;
    private readonly AudioView _view;
    private CancellationTokenSource? _playback;
    private bool _disposed;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<AudioEntry, CancellationToken, byte[]> ConvertForTest { get; set; } =
        AudioConversion.ToOgg;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Func<byte[]>, CancellationToken, Task<byte[]>> ScheduleForTest { get; set; } =
        static (work, token) => Task.Run(work, token);

    internal AudioWorkspace(
        ExplorerAppearance appearance,
        ResearchAssets assets,
        AudioEntry entry,
        CancellationToken lifetime)
    {
        _assets = assets;
        _entry = entry;
        _lifetime = lifetime;
        Dock = DockStyle.Fill;
        _export = new AudioExportController(() => _assets.Game, lifetime);
        _view = new AudioView { Dock = DockStyle.Fill };
        appearance.Apply(_view);
        Controls.Add(_view);
        _export.Status += text =>
        {
            if (!_disposed)
            {
                _view.SetStatus(text);
            }
        };
        _view.PlayRequested += () =>
        {
            if (_playback is null)
            {
                _ = AsyncFaults.Observe(PlayAsync(), "audio preview play");
            }
        };
        _view.StopRequested += () =>
        {
            CancellationTokenSource? playback = _playback;
            _playback = null;
            playback?.Cancel();
        };
        _view.ExportRequested += () =>
            _ = AsyncFaults.Observe(ExportAsync(), "audio preview export");
        _view.SetAudio(entry);
        HandleCreated += (_, _) => _view.SetDpiScale(DeviceDpi / 96f);
        DpiChangedAfterParent += (_, _) => _view.SetDpiScale(DeviceDpi / 96f);
    }

    internal Task PlayForTestAsync() => PlayAsync();

    internal void Play() => _view.ActivatePlayback();

    private async Task ExportAsync()
    {
        // The view gate is a presentation duplicate of ExportCommandController's real
        // busy gate; keep it aligned with the controller that owns this workspace.
        _view.SetExportBlocked(true);
        try
        {
            await _export.ExportSingleAsync(FindForm(), _entry);
        }
        finally
        {
            if (!_disposed)
            {
                _view.SetExportBlocked(false);
            }
        }
    }

    private async Task PlayAsync()
    {
        CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        CancellationToken token = cancel.Token;
        CancellationTokenSource? previous = _playback;
        _playback = cancel;
        previous?.Cancel();
        GameSessionLease? lease = null;
        try
        {
            if (_assets.Game.IsDisposed || !_assets.Game.TryAcquireLease(out lease))
            {
                _view.ShowError("The game session is closed.");
                return;
            }

            _view.SetBusy("Converting...");
            byte[] ogg = await ScheduleForTest(
                () => ConvertForTest(_entry, token), token);
            if (_disposed || token.IsCancellationRequested || _assets.Game.IsDisposed)
            {
                return;
            }

            _view.StartPlayback(ogg);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (ResearchAssets.ReadFault(error))
        {
            if (!_disposed && !token.IsCancellationRequested)
            {
                _view.ShowError(error.Message);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_disposed && !token.IsCancellationRequested)
            {
                _view.ShowError($"Unexpected audio failure: {error.Message}");
            }

            AsyncFaults.Report(error, "audio preview play");
        }
        finally
        {
            lease?.Dispose();
            if (ReferenceEquals(_playback, cancel))
            {
                _playback = null;
            }

            cancel.Dispose();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            // The active operation owns its linked source and disposes it after the
            // scheduled conversion ends. Detach after cancelling so that a second
            // cancellation source can never be disposed by this workspace.
            _playback?.Cancel();
            _playback = null;
            _view.Reset();
            _export.Dispose();
        }

        base.Dispose(disposing);
    }
}
