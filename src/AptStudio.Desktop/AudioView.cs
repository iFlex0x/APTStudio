// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using AptStudio.Core.Audio;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop;

internal sealed class AudioView : Panel
{
    private const string AudioUnavailableMessage =
        "Audio device unavailable. Restart the application to reinitialize audio.";

    private readonly Label _title = new();
    private readonly Label _subtitle = new();
    private readonly Label _details = new();
    private readonly Label _source = new();
    private readonly Label _status = new();
    private readonly Label _note = new();
    private readonly Label _clock = new();
    private readonly Button _play = new();
    private readonly Button _stop = new();
    private readonly Button _export = new();
    private readonly TrackBar _timeline = new()
    {
        Name = "AudioTimeline", AccessibleName = "Playback position", Dock = DockStyle.Top,
        TickStyle = TickStyle.None, AutoSize = false, Height = 30, Minimum = 0, Maximum = 1,
    };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 125 };
    private readonly AudioPlayer _player;
    private Font? _ownedTitleFont;
    private Font? _ownedDetailsFont;
    private Font? _ownedSourceFont;
    private Font? _ownedStatusFont;
    private Font? _ownedPlayFont;
    private Font? _ownedExportFont;
    private AudioEntry? _entry;
    private bool _busy;
    private bool _exportBlocked;
    private bool _cleanupPending;
    private bool _permanentFault;
    private bool _scrubbing;
    private TimeSpan? _startAt;

    public AudioView()
        : this(new AudioPlayer())
    {
    }

    internal AudioView(AudioPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        _player = player;
        BackColor = Theme.Background;
        DoubleBuffered = true;

        _title.AutoEllipsis = true;
        ReplaceControlFont(
            _title,
            ref _ownedTitleFont,
            new Font("Segoe UI Semibold", 9.5f));
        _title.ForeColor = Theme.Text;
        _title.TextAlign = ContentAlignment.MiddleLeft;
        _title.Padding = new Padding(8, 0, 8, 0);
        _title.Dock = DockStyle.Top;
        _title.Height = 26;

        _subtitle.AutoEllipsis = false;
        _subtitle.ForeColor = Theme.Muted;
        _subtitle.TextAlign = ContentAlignment.MiddleLeft;
        _subtitle.Padding = new Padding(8, 0, 8, 0);
        _subtitle.Dock = DockStyle.Top;
        _subtitle.Height = 34;

        _details.ForeColor = Theme.Text;
        _details.TextAlign = ContentAlignment.TopLeft;
        _details.Padding = new Padding(10, 10, 10, 0);
        _details.Dock = DockStyle.Top;
        _details.Height = 42;

        _source.ForeColor = Theme.Muted;
        _source.TextAlign = ContentAlignment.TopLeft;
        _source.Padding = new Padding(10, 0, 10, 0);
        _source.Dock = DockStyle.Top;
        _source.Height = 44;

        BrowserButtons.Style(_play, BrowserButtonRole.Primary, Theme.Background);
        _play.Text = "Play";
        _play.AutoSize = true;
        _play.Enabled = false;
        _play.Click += (_, _) =>
        {
            if (_player.IsPlaying)
            {
                _player.SetPaused(true);
            }
            else
            {
                ActivatePlayback();
            }
        };

        BrowserButtons.Style(_stop, BrowserButtonRole.Ordinary, Theme.Background);
        _stop.Text = "Stop";
        _stop.AutoSize = true;
        _stop.Click += (_, _) =>
        {
            StopRequested?.Invoke();
            StopPlayback();
        };

        BrowserButtons.Style(_export, BrowserButtonRole.Ordinary, Theme.Background);
        _export.Text = "Export Ogg";
        _export.AutoSize = true;
        _export.Enabled = false;
        _export.Click += (_, _) => ExportRequested?.Invoke();

        _status.AutoEllipsis = true;
        _status.ForeColor = Theme.Muted;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Dock = DockStyle.Fill;

        TableLayoutPanel bar = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Theme.Background,
            Margin = Padding.Empty,
            Padding = new Padding(8, 4, 8, 4),
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.Controls.Add(_play, 0, 0);
        bar.Controls.Add(_stop, 1, 0);
        bar.Controls.Add(_export, 2, 0);
        bar.Controls.Add(_status, 3, 0);

        _clock.ForeColor = Theme.Muted;
        _clock.AccessibleName = "Elapsed and total duration";
        _clock.TextAlign = ContentAlignment.MiddleLeft;
        _clock.Padding = new Padding(10, 0, 10, 0);
        _clock.Dock = DockStyle.Fill;
        _timeline.Margin = new Padding(8, 4, 8, 0);
        _timeline.MouseDown += (_, _) => _scrubbing = true;
        _timeline.MouseUp += (_, _) => EndScrub();
        _timeline.MouseCaptureChanged += (_, _) =>
        {
            if (!_timeline.Capture)
            {
                EndScrub();
            }
        };
        _timeline.Scroll += (_, _) =>
        {
            if (_scrubbing)
            {
                UpdateClock(SliderPosition);
            }
            else
            {
                SeekFromTimeline();
            }
        };

        _note.AutoEllipsis = true;
        _note.ForeColor = Theme.Muted;
        _note.TextAlign = ContentAlignment.TopLeft;
        _note.Padding = new Padding(10, 18, 10, 0);
        _note.Dock = DockStyle.Fill;
        _note.Text = "Wwise Vorbis is converted to Ogg on demand. Playback uses the default audio device; export writes a standard Ogg file.";

        TableLayoutPanel layout = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 8,
            BackColor = Theme.Background,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(_title, 0, 0);
        layout.Controls.Add(_subtitle, 0, 1);
        layout.Controls.Add(_details, 0, 2);
        layout.Controls.Add(_source, 0, 3);
        layout.Controls.Add(bar, 0, 4);
        layout.Controls.Add(_timeline, 0, 5);
        layout.Controls.Add(_clock, 0, 6);
        layout.Controls.Add(_note, 0, 7);
        Controls.Add(layout);

        _timer.Tick += (_, _) => OnTimerTick();
    }

    private void OnTimerTick()
    {
        string? error = TakeDiagnosticText();
        if (error is not null)
        {
            ShowError(error);
            return;
        }

        if (_cleanupPending)
        {
            // CleanupPending stopped the normal playback timer. Keep observing
            // until the worker either clears the session or latches a fault.
            if (_player.IsFaulted)
            {
                _cleanupPending = false;
                _timer.Stop();
                UpdateButtons();
                return;
            }

            if (_player.TrackedSessionCount > 0)
            {
                return;
            }

            _cleanupPending = false;
            _timer.Stop();
            UpdateButtons();
            if (_permanentFault)
            {
                return;
            }

            _status.ForeColor = Theme.Muted;
            _status.Text = _entry is null ? "" : "Ready";
            return;
        }

        bool paused = _player.IsPaused;
        if (paused || _player.IsPlaying)
        {
            _play.Text = paused ? "Resume" : "Pause";
            _status.ForeColor = Theme.Muted;
            _status.Text = paused ? "Paused" : "Playing";
            if (!_scrubbing && !_player.IsSeeking)
            {
                SetPosition(_player.Position);
            }

            return;
        }

        if (_player.TrackedSessionCount > 0)
        {
            // The worker still owns native cleanup. Keep polling so a late
            // release fault is presented instead of a premature "Finished",
            // and do not leave the button presenting a stale playing state.
            _play.Text = "Play";
            UpdateButtons();
            return;
        }

        error = TakeDiagnosticText();
        if (error is not null)
        {
            ShowError(error);
            return;
        }

        _timer.Stop();
        _play.Text = "Play";
        UpdateButtons();
        if (_permanentFault)
        {
            return;
        }

        _status.ForeColor = Theme.Muted;
        _status.Text = "Finished";
        if (!_scrubbing)
        {
            SetPosition(_startAt ?? TimeSpan.FromSeconds(Duration));
        }
    }

    public event Action? PlayRequested;

    public event Action? StopRequested;

    public event Action? ExportRequested;

    public AudioEntry? Entry => _entry;

    public bool IsPlaying => _player.IsPlaying;

    public TimeSpan Position => _player.Position;

    private double Duration => _entry?.DurationSeconds ?? 0;

    private TimeSpan SliderPosition => TimeSpan.FromSeconds(
        Duration * _timeline.Value / _timeline.Maximum);

    public void ActivatePlayback()
    {
        if (_player.IsPaused)
        {
            _player.SetPaused(false);
        }
        else if (!_player.IsPlaying && _play.Enabled)
        {
            PlayRequested?.Invoke();
        }
    }

    private void EndScrub()
    {
        if (_scrubbing)
        {
            _scrubbing = false;
            SeekFromTimeline();
        }
    }

    private void SeekFromTimeline()
    {
        TimeSpan position = SliderPosition;
        if (!_player.Seek(position))
        {
            _startAt = position;
        }

        UpdateClock(position);
    }

    private void SetPosition(TimeSpan position)
    {
        _timeline.Value = Duration > 0
            ? (int)Math.Clamp(Math.Round(position.TotalSeconds * _timeline.Maximum / Duration), 0, _timeline.Maximum)
            : 0;
        UpdateClock(position);
    }

    private void UpdateClock(TimeSpan position) =>
        _clock.Text = _entry is null ? "" : $"{Time(position.TotalSeconds)} / {Time(Duration)}";

    public void SetAudio(AudioEntry entry)
    {
        bool clean = StopPlayback();
        _entry = entry;
        _timeline.Maximum = (int)Math.Clamp(Math.Ceiling(Duration * 1000), 1, int.MaxValue);
        _timeline.SmallChange = Math.Max(1, _timeline.Maximum / 200);
        _timeline.LargeChange = Math.Max(1, _timeline.Maximum / 20);
        SetPosition(TimeSpan.Zero);
        WemInfo info = entry.Info;
        _title.Text = entry.Name ?? $"Audio {entry.IdText}";
        List<string> parts =
        [
            AudioText.Pack(entry.PackName),
            $"bank 0x{entry.BankId:X8}",
        ];
        if (!string.IsNullOrEmpty(entry.Language))
        {
            parts.Add(entry.Language);
        }

        if (!string.IsNullOrEmpty(entry.IdText))
        {
            parts.Add(entry.IdText);
        }

        _subtitle.Text = string.Join(" | ", parts);
        _details.Text =
            $"{info.Codec} | {info.Channels} ch | {info.SampleRate:N0} Hz | {Time(entry.DurationSeconds)}\n"
            + $"{info.SampleCount:N0} samples | {entry.Size:N0} bytes";
        _source.Text =
            $"offset {entry.Offset:N0} | {Path.GetFileName(entry.PackPath)}"
            + (entry.BankId == 0 ? " | header sound table" : " | bank DIDX");
        _busy = false;
        UpdateButtons();
        _play.Text = "Play";
        if (clean)
        {
            _status.ForeColor = Theme.Muted;
            _status.Text = "Ready";
        }
    }

    public void SetBusy(string text)
    {
        _busy = true;
        UpdateButtons();
        if (_permanentFault)
        {
            return;
        }

        _status.ForeColor = Theme.Muted;
        _status.Text = text;
    }

    public void SetExportBlocked(bool blocked)
    {
        _exportBlocked = blocked;
        UpdateButtons();
    }

    public void StartPlayback(byte[] ogg)
    {
        string? pendingError = TakeDiagnosticText();
        if (pendingError is not null)
        {
            ShowError(pendingError);
            return;
        }

        try
        {
            TimeSpan position = _startAt ?? TimeSpan.Zero;
            _player.Play(ogg, position);
            _startAt = null;
            _busy = false;
            _cleanupPending = false;
            UpdateButtons();
            if (_permanentFault)
            {
                return;
            }

            _play.Text = "Pause";
            _status.ForeColor = Theme.Muted;
            _status.Text = "Playing";
            SetPosition(position);
            _timer.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException)
        {
            ShowError(ex.Message);
        }
    }

    public bool StopPlayback()
    {
        _timer.Stop();
        AudioPlayer.StopOutcome outcome = _player.Stop();
        _busy = false;
        _startAt = null;
        _scrubbing = false;
        SetPosition(TimeSpan.Zero);
        _play.Text = "Play";
        string? error = TakeDiagnosticText();
        if (error is not null)
        {
            ShowError(error);
            return false;
        }

        _cleanupPending = false;
        if (outcome is AudioPlayer.StopOutcome.CleanupPending)
        {
            ShowUnavailable("Audio cleanup is still pending; the device cannot start another clip.");
            return false;
        }

        if (outcome is AudioPlayer.StopOutcome.Faulted)
        {
            ShowUnavailable(AudioUnavailableMessage);
            return false;
        }

        if (outcome is AudioPlayer.StopOutcome.Starting)
        {
            // Startup is synchronous on the owner thread today, so the product
            // cannot reach this branch; keep the busy presentation for a future
            // asynchronous startup instead of reporting Ready.
            _status.ForeColor = Theme.Muted;
            _status.Text = "Audio playback is starting.";
            return false;
        }

        if (_entry is not null)
        {
            UpdateButtons();
            _status.ForeColor = Theme.Muted;
            _status.Text = "Ready";
        }

        return true;
    }

    public void SetStatus(string text)
    {
        UpdateButtons();
        if (_busy || _permanentFault)
        {
            return;
        }

        _status.ForeColor = Theme.Muted;
        _status.Text = text;
    }

    public void ShowError(string message)
    {
        _player.Stop();
        ShowUnavailable(message);
    }

    public void Reset()
    {
        bool clean = StopPlayback();
        _entry = null;
        _busy = false;
        _title.Text = "";
        _subtitle.Text = "";
        _details.Text = "";
        _source.Text = "";
        UpdateClock(TimeSpan.Zero);
        if (clean)
        {
            _status.Text = "";
            _status.ForeColor = Theme.Muted;
        }

        UpdateButtons();
    }

    public void SetDpiScale(float scale)
    {
        if (scale <= 0f)
        {
            return;
        }

        ReplaceControlFont(
            _title,
            ref _ownedTitleFont,
            new Font("Segoe UI Semibold", 9.5f * scale));
        ReplaceControlFont(_details, ref _ownedDetailsFont, new Font("Segoe UI", 9f * scale));
        ReplaceControlFont(_source, ref _ownedSourceFont, new Font("Segoe UI", 9f * scale));
        ReplaceControlFont(_status, ref _ownedStatusFont, new Font("Segoe UI", 9f * scale));
        ReplaceControlFont(_play, ref _ownedPlayFont, new Font("Segoe UI Semibold", 9f * scale));
        ReplaceControlFont(_export, ref _ownedExportFont, new Font("Segoe UI", 9f * scale));
    }

    // Control.Font ignores an equal-value assignment, so a same-scale call must keep the installed
    // font live. Only a reference-installed replacement transfers ownership.
    private static void ReplaceControlFont(Control control, ref Font? owned, Font candidate)
    {
        Font? installed = control.Font;
        if (installed is not null && installed.Equals(candidate))
        {
            candidate.Dispose();
            return;
        }

        try
        {
            control.Font = candidate;
        }
        catch
        {
            candidate.Dispose();
            throw;
        }

        if (!ReferenceEquals(control.Font, candidate))
        {
            candidate.Dispose();
            return;
        }

        Font? previous = owned;
        owned = candidate;
        previous?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _player.Dispose();
            _ownedTitleFont?.Dispose();
            _ownedTitleFont = null;
            _ownedDetailsFont?.Dispose();
            _ownedDetailsFont = null;
            _ownedSourceFont?.Dispose();
            _ownedSourceFont = null;
            _ownedStatusFont?.Dispose();
            _ownedStatusFont = null;
            _ownedPlayFont?.Dispose();
            _ownedPlayFont = null;
            _ownedExportFont?.Dispose();
            _ownedExportFont = null;
        }

        base.Dispose(disposing);
    }

    private void UpdateButtons()
    {
        // A worker can latch a player fault while the view is idle, before any
        // Stop or diagnostic presentation has observed it.
        bool faulted = !_permanentFault && _player.IsFaulted;
        _permanentFault |= faulted;

        // A permanent device fault leaves the audio panel unavailable until the
        // player is recreated; export shares that gate. Transient cleanup only
        // blocks playback, because exporting does not use the audio device.
        bool ready = _entry is not null && !_busy && !_permanentFault;
        bool active = _player.IsPlaying || _player.IsPaused;
        bool clean = !_cleanupPending && (_player.TrackedSessionCount == 0 || active);
        _play.Enabled = ready && clean;
        _stop.Enabled = !_permanentFault && (active || _busy);
        _timeline.Enabled = ready && (clean || _scrubbing) && Duration > 0;
        _export.Enabled = ready && !_exportBlocked;
        if (faulted)
        {
            _cleanupPending = false;
            _timer.Stop();
            _play.Text = "Play";
            _status.Text = AudioUnavailableMessage;
            _status.ForeColor = Theme.Error;
        }
    }

    private void ShowUnavailable(string message)
    {
        bool wasPermanent = _permanentFault;
        _cleanupPending = _player.TrackedSessionCount > 0 && !_permanentFault;
        _timer.Stop();
        _play.Text = "Play";
        _busy = false;
        UpdateButtons();
        if (!wasPermanent && _permanentFault)
        {
            // A worker fault landed during the presentation update. UpdateButtons
            // already selected the unavailable message; do not replace it with a
            // stale cleanup or read diagnostic.
            return;
        }

        _status.Text = message;
        _status.ForeColor = Theme.Error;
        if (_cleanupPending && !_permanentFault)
        {
            _timer.Start();
        }
    }

    private string? TakeDiagnosticText()
    {
        AudioPlayer.AudioDiagnostic[] diagnostics = _player.TakeDiagnostics();
        if (diagnostics.Length == 0)
        {
            return null;
        }

        long current = _player.CurrentGeneration;
        return string.Join(
            Environment.NewLine,
            diagnostics.Select(diagnostic => FormatDiagnostic(diagnostic, current)));
    }

    private static string FormatDiagnostic(AudioPlayer.AudioDiagnostic diagnostic, long currentGeneration)
    {
        // Generation 0 is player-level and belongs to no session; only a retired
        // session's message needs the extra identity prefix.
        return diagnostic.Generation == 0 || diagnostic.Generation == currentGeneration
            ? diagnostic.Message
            : $"Audio session {diagnostic.Generation}: {diagnostic.Message}";
    }

    private static string Time(double seconds)
    {
        if (seconds <= 0)
        {
            return "0:00";
        }

        TimeSpan value = TimeSpan.FromSeconds(seconds);
        if (value.TotalHours >= 1)
        {
            return value.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
        }

        return value.TotalMinutes >= 1
            ? value.ToString(@"m\:ss", CultureInfo.InvariantCulture)
            : value.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + "s";
    }
}
