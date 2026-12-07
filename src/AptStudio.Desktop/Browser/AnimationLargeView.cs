// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;

namespace AptStudio.Desktop.Browser;

internal sealed class AnimationLargeView : Panel
{
    private readonly Label _title = new();
    private readonly Label _subtitle = new();
    private readonly Label _candidate = new();
    private readonly Label _limitation = new();
    private readonly Label _hint = new();
    private readonly PosePreview _preview = new();
    private readonly Button _play = new();
    private readonly Button _bind = new();
    private readonly Button _back = new();
    private readonly TrackBar _scrub = new();
    private readonly Label _frame = new();
    private readonly AnimationPlayback _playback;
    private CancellationTokenSource? _loadCancel;
    private bool _suppress;
    private bool _loading;
    private float _duration;

    public AnimationLargeView()
        : this(null)
    {
    }

    internal AnimationLargeView(Func<long>? playbackTimestamp)
    {
        _playback = new AnimationPlayback(
            _preview, () => _duration, AdvancePlayback, playbackTimestamp);
        BackColor = Theme.Background;
        Padding = new Padding(14, 12, 14, 10);

        _title.Font = BrowserVisual.MonoStrong;
        _title.ForeColor = Theme.Text;
        _title.Dock = DockStyle.Top;
        _title.Height = 24;
        _title.AutoEllipsis = true;

        _subtitle.Font = BrowserVisual.UiSmall;
        _subtitle.ForeColor = Theme.Muted;
        _subtitle.Dock = DockStyle.Top;
        _subtitle.Height = 18;
        _subtitle.AutoEllipsis = true;

        _candidate.Font = BrowserVisual.UiSmall;
        _candidate.ForeColor = Theme.Muted;
        _candidate.Dock = DockStyle.Top;
        _candidate.Height = 18;
        _candidate.AutoEllipsis = true;

        _limitation.Font = BrowserVisual.RowSmall;
        _limitation.ForeColor = Theme.Text;
        _limitation.Dock = DockStyle.Top;
        _limitation.Height = 16;
        _limitation.Text = AnimationText.BindPoseOnly;

        // The full warning and candidate diagnostics wrap instead of being ellipsized in
        // one 16 px row. The short limitation above stays visible on its own line.
        _hint.Font = BrowserVisual.RowSmall;
        _hint.ForeColor = BrowserVisual.Faint;
        _hint.Dock = DockStyle.Top;
        _hint.AutoSize = false;
        _hint.Height = 44;

        Panel header = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = Theme.Background,
        };
        header.Controls.Add(_hint);
        header.Controls.Add(_limitation);
        header.Controls.Add(_candidate);
        header.Controls.Add(_subtitle);
        header.Controls.Add(_title);

        _preview.Dock = DockStyle.Fill;
        BrowserVisual.Frame(_preview);

        BrowserButtons.Style(_play, BrowserButtonRole.Primary, Theme.Background);
        _play.Text = "Play";
        _play.AutoSize = true;
        _play.Enabled = false;
        _play.Click += (_, _) => TogglePlay();

        _scrub.Minimum = 0;
        _scrub.Maximum = 0;
        _scrub.TickStyle = TickStyle.None;
        _scrub.AutoSize = false;
        _scrub.Height = 28;
        _scrub.Dock = DockStyle.Fill;
        _scrub.Margin = new Padding(8, 0, 8, 0);
        _scrub.Enabled = false;
        _scrub.ValueChanged += (_, _) =>
        {
            if (_suppress || _loading)
            {
                return;
            }

            bool applied = _playback.Seek(_scrub.Value);
            _play.Text = "Play";
            if (!applied)
            {
                StopPlayback();
            }

            UpdateFrameLabel();
        };

        _frame.Text = "frame -";
        _frame.Font = BrowserVisual.RowSmall;
        _frame.ForeColor = Theme.Muted;
        _frame.AutoSize = true;
        _frame.Anchor = AnchorStyles.Right;
        _frame.Margin = new Padding(0, 8, 10, 0);

        BrowserButtons.Style(_bind, BrowserButtonRole.Ordinary, Theme.Background);
        _bind.Text = "Bind pose";
        _bind.AutoSize = true;
        _bind.Enabled = false;
        _bind.Click += (_, _) => ShowBind();

        BrowserButtons.Style(_back, BrowserButtonRole.Ordinary, Theme.Background);
        _back.Text = "Back to clip";
        _back.AutoSize = true;
        _back.Click += (_, _) => FindForm()?.Close();

        TableLayoutPanel controls = new()
        {
            Dock = DockStyle.Top,
            Height = 38,
            ColumnCount = 5,
            RowCount = 1,
            BackColor = Theme.Background,
            Padding = new Padding(0, 5, 0, 0),
        };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.Controls.Add(_play, 0, 0);
        controls.Controls.Add(_scrub, 1, 0);
        controls.Controls.Add(_frame, 2, 0);
        controls.Controls.Add(_bind, 3, 0);
        controls.Controls.Add(_back, 4, 0);

        TableLayoutPanel root = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.Background,
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(_preview, 0, 1);
        root.Controls.Add(controls, 0, 2);
        Controls.Add(root);
    }

    public void ShowState(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry skin,
        AssetEntry clip,
        AnimationLargeState state)
    {
        if (IsDisposed)
        {
            return;
        }

        _duration = state.Duration;
        _title.Text = $"Animation_Z 0x{clip.NameHash:X16}";
        _subtitle.Text =
            $"{AnimationText.SourceLabel(clip)} · {state.Duration:F3} s · " +
            $"{state.BoneCount} bones · " +
            AnimationText.PlaybackStatus(
                state.IsExperimental, state.IsVerified, state.IsPartial);
        _candidate.Text = HasValidTrackCounts(state)
            ? AnimationCandidateText.Label(
                state.Matched,
                state.UniqueTrackNames,
                state.TotalTracks,
                state.DuplicateTracks,
                $"preview skin 0x{state.SkinHash:X16}")
            : $"Bone names: counts unavailable · preview skin 0x{state.SkinHash:X16}";
        _hint.Text =
            $"Rig fit not verified · skeleton 0x{state.SkeletonRoot:X16} · " +
            $"{state.SkeletonBones} bones · {AnimationText.AnimatedDeformationDisabled}";
        CancellationTokenSource cancel = new();
        CancellationTokenSource? previous = _loadCancel;
        _loadCancel = cancel;
        previous?.Cancel();
        AsyncFaults.Observe(
            LoadAsync(profile, assets, skin, clip, state, cancel),
            "large animation preview");
    }

    private static bool HasValidTrackCounts(AnimationLargeState state) =>
        state.Matched >= 0
        && state.UniqueTrackNames >= state.Matched
        && state.TotalTracks >= state.UniqueTrackNames
        && state.DuplicateTracks == state.TotalTracks - state.UniqueTrackNames;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _loadCancel?.Cancel();
            _loadCancel = null;
            _playback.Dispose();
        }

        base.Dispose(disposing);
    }

    private async Task LoadAsync(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry skin,
        AssetEntry clip,
        AnimationLargeState state,
        CancellationTokenSource cancel)
    {
        _playback.Stop();
        _play.Text = "Play";
        _loading = true;
        _play.Enabled = false;
        _scrub.Enabled = false;
        _bind.Enabled = false;
        try
        {
            bool loaded = await _preview.LoadAsync(
                profile,
                assets,
                skin,
                state.SkeletonRoot,
                clip,
                cancel.Token,
                frame: 0,
                applied: false,
                state.SkeletonOccurrence);
            if (IsDisposed || cancel.IsCancellationRequested)
            {
                return;
            }

            if (!loaded)
            {
                UpdateFrameLabel();
                return;
            }

            bool experimental = state.IsExperimental || _preview.IsExperimental;
            _hint.Text = AnimationText.WithPackedWarning(
                _hint.Text, experimental, _preview.IsVerified, _preview.IsPartial);
            _hint.Text = AnimationText.WithDiagnostics(
                _hint.Text, _preview.Diagnostics);
            _hint.AccessibleDescription = _hint.Text;
            _limitation.Text = AnimationText.BindPoseOnly;
            _subtitle.Text =
                $"{AnimationText.SourceLabel(clip)} · {state.Duration:F3} s · " +
                $"{state.BoneCount} bones · " +
                AnimationText.PlaybackStatus(
                    experimental, _preview.IsVerified, _preview.IsPartial);
            _scrub.Maximum = Math.Max(0, _preview.FrameCount - 1);
            _scrub.Enabled = false;
            _play.Enabled = false;
            _bind.Enabled = _preview.HasPose;
            _preview.Fit();
            UpdateFrameLabel();
        }
        finally
        {
            if (ReferenceEquals(_loadCancel, cancel))
            {
                _loadCancel = null;
                _loading = false;
            }

            cancel.Dispose();
        }
    }

    private void TogglePlay()
    {
        PlaybackToggle result = _playback.Toggle();
        if (result == PlaybackToggle.Ignored)
        {
            return;
        }

        if (result == PlaybackToggle.Failed)
        {
            StopPlayback();
        }

        _play.Text = _playback.IsPlaying ? "Stop" : "Play";
        UpdateFrameLabel();
    }

    private void AdvancePlayback()
    {
        PlaybackStep step = _playback.Advance();
        if (step == PlaybackStep.Stopped)
        {
            StopPlayback();
        }

        if (step != PlaybackStep.Idle)
        {
            UpdateFrameLabel();
        }
    }

    private void StopPlayback()
    {
        _playback.Stop();
        _play.Text = "Play";
        _play.Enabled = false;
        _scrub.Enabled = false;
        _bind.Enabled = _preview.HasPose;
    }

    private void ShowBind()
    {
        _playback.ShowBind();
        _play.Text = "Play";
        UpdateFrameLabel();
    }

    private void UpdateFrameLabel()
    {
        _frame.Text = _preview.FrameCount == 0
            ? "frame -"
            : _preview.IsApplied
                ? $"frame {_preview.Frame} / {_preview.FrameCount - 1}"
                : "bind pose";
        _suppress = true;
        try
        {
            _scrub.Value = _preview.Frame;
        }
        finally
        {
            _suppress = false;
        }
    }
}
