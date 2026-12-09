// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;

namespace AptStudio.Desktop.Browser;

internal sealed class AnimationInspector : Panel
{
    private const string ClosedSessionMessage = "The game session is closed.";

    private readonly Label _type = new();
    private readonly Label _hash = new();
    private readonly Label _subtitle = new();
    private readonly Label _candidate = new();
    private readonly Label _limitation = new();
    private readonly Label _hint = new();
    private readonly Label _summary = new();
    private readonly PosePreview _preview = new();
    private readonly Button _play = new();
    private readonly Button _large = new();
    private readonly Button _bind = new();
    private readonly TrackBar _scrub = new();
    private readonly Label _frame = new();
    private readonly ComboBox _skin = new();
    private readonly Label _skinLabel = new();
    private readonly AnimationPlayback _playback;
    private readonly LoadGeneration _generation = new();
    private readonly Func<AssetEntry, CancellationToken, AnimationBody> _readBody;
    private readonly Func<AnimationData, byte[], CancellationToken, AnimationClipReadResult>
        _readClip;
    private readonly Func<GameProfile, IReadOnlyList<AssetEntry>, AnimationData,
        CancellationToken, AnimationSkinCandidateResult> _loadCandidates;
    // Bounds the expensive animation stages to one worker. Superseded selections exit while
    // waiting on their canceled token instead of stacking full scans and decodes. Never
    // disposed: no AvailableWaitHandle is used, and disposing during waiter unwinding would
    // replace expected cancellation with ObjectDisposedException.
    private readonly SemaphoreSlim _workerGate = new(1, 1);
    private int _activeWorkers;
    private int _waitingWorkers;
    private GameProfile? _profile;
    private GameSession? _session;
    private IReadOnlyList<AssetEntry> _assets = Array.Empty<AssetEntry>();
    private AssetEntry? _animation;
    private IReadOnlyList<AnimationSkinCandidate> _candidates = Array.Empty<AnimationSkinCandidate>();
    private AnimationSkinCandidateResult _candidateResult = EmptyCandidateResult();
    private CancellationTokenSource? _loadCancel;
    private AnimationClip? _clip;
    private bool _suppressScrub;
    private bool _suppressSkin;
    private bool _loading;
    private bool _previewFailed;
    private float _duration;
    private int _boneCount;
    private string _discovery = "";

    public AnimationInspector()
        : this(ReadBody, AnimationClipReader.TryRead)
    {
    }

    internal AnimationInspector(
        Func<AssetEntry, CancellationToken, AnimationBody> readBody,
        Func<AnimationData, byte[], CancellationToken, AnimationClipReadResult> readClip,
        Func<GameProfile, IReadOnlyList<AssetEntry>, AnimationData,
            CancellationToken, AnimationSkinCandidateResult>? loadCandidates = null,
        Func<long>? playbackTimestamp = null)
    {
        ArgumentNullException.ThrowIfNull(readBody);
        ArgumentNullException.ThrowIfNull(readClip);
        _readBody = readBody;
        _readClip = readClip;
        _loadCandidates = loadCandidates ?? LoadCandidates;
        _playback = new AnimationPlayback(
            _preview, () => PlaybackDuration, AdvancePlayback, playbackTimestamp);
        BackColor = Theme.Surface;
        Padding = new Padding(14, 13, 14, 10);

        _type.Text = "ANIMATION_Z · CLIP";
        _type.ForeColor = Theme.Muted;
        _type.Font = BrowserVisual.Section;
        _type.Dock = DockStyle.Top;
        _type.Height = 15;

        _hash.Font = BrowserVisual.MonoStrong;
        _hash.ForeColor = Theme.Text;
        _hash.Dock = DockStyle.Top;
        _hash.Height = 22;
        _hash.AutoEllipsis = true;

        _subtitle.Font = BrowserVisual.UiSmall;
        _subtitle.ForeColor = Theme.Muted;
        _subtitle.Dock = DockStyle.Top;
        _subtitle.Height = 34;
        _subtitle.TextAlign = ContentAlignment.MiddleLeft;

        _candidate.Font = BrowserVisual.UiSmall;
        _candidate.ForeColor = Theme.Muted;
        _candidate.Dock = DockStyle.Top;
        _candidate.Height = 52;
        _candidate.TextAlign = ContentAlignment.MiddleLeft;

        _limitation.Font = BrowserVisual.RowSmall;
        _limitation.ForeColor = Theme.Text;
        _limitation.Dock = DockStyle.Top;
        _limitation.Height = 32;
        _limitation.Text = "Bind-pose preview. Animated pose application is unsupported.";

        _summary.Font = BrowserVisual.UiSmall;
        _summary.ForeColor = Theme.Muted;
        _summary.Dock = DockStyle.Top;
        _summary.Height = 22;
        _hint.Font = BrowserVisual.RowSmall;
        _hint.ForeColor = Theme.Muted;

        _preview.Dock = DockStyle.Fill;
        BrowserVisual.Frame(_preview);

        BrowserButtons.Style(_play, BrowserButtonRole.Primary, Theme.Surface);
        _play.Text = "Play";
        _play.AutoSize = true;
        _play.Enabled = false;
        _play.Click += (_, _) => TogglePlay();

        _scrub.Minimum = 0;
        _scrub.Maximum = 0;
        _scrub.TickStyle = TickStyle.None;
        _scrub.AutoSize = false;
        _scrub.Height = 26;
        _scrub.Dock = DockStyle.Fill;
        _scrub.Margin = new Padding(8, 0, 8, 0);
        _scrub.Enabled = false;
        _scrub.ValueChanged += (_, _) =>
        {
            if (_suppressScrub || _loading)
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
        _frame.Margin = new Padding(0);

        _skinLabel.Text = "Skin by name";
        _skinLabel.Font = BrowserVisual.RowSmall;
        _skinLabel.ForeColor = Theme.Muted;
        _skinLabel.AutoSize = true;
        _skinLabel.Margin = new Padding(0, 6, 6, 0);

        _skin.DropDownStyle = ComboBoxStyle.DropDownList;
        _skin.Width = 210;
        _skin.DropDownWidth = 320;
        _skin.Font = BrowserVisual.UiSmall;
        _skin.BackColor = Theme.Background;
        _skin.ForeColor = Theme.Text;
        _skin.FlatStyle = FlatStyle.Flat;
        _skin.Enabled = false;
        _skin.Dock = DockStyle.Fill;
        _skin.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _skin.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressSkin || _skin.SelectedIndex < 0
                || _skin.SelectedIndex >= _candidates.Count)
            {
                return;
            }

            UpdateCandidateLabel(_candidates[_skin.SelectedIndex]);
            AsyncFaults.Observe(
                LoadSkinAsync(_candidates[_skin.SelectedIndex]),
                "animation skin preview");
        };

        BrowserButtons.Style(_large, BrowserButtonRole.Quiet, Theme.Surface);
        _large.Text = "Large preview";
        _large.AutoSize = true;
        _large.Enabled = false;
        _large.Click += (_, _) => OpenLargePreview();

        BrowserButtons.Style(_bind, BrowserButtonRole.Quiet, Theme.Surface);
        _bind.Text = "Bind pose";
        _bind.AutoSize = true;
        _bind.Enabled = false;
        _bind.Click += (_, _) => ShowBind();

        TableLayoutPanel playRow = new()
        {
            Dock = DockStyle.Top,
            Height = 30,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Theme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0, 2, 0, 2),
        };
        playRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        playRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        playRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        playRow.Controls.Add(_play, 0, 0);
        playRow.Controls.Add(_scrub, 1, 0);
        playRow.Controls.Add(_frame, 2, 0);

        TableLayoutPanel skinRow = new()
        {
            Dock = DockStyle.Top,
            Height = 30,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0, 3, 0, 0),
        };
        skinRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        skinRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        skinRow.Controls.Add(_skinLabel, 0, 0);
        skinRow.Controls.Add(_skin, 1, 0);

        FlowLayoutPanel actions = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = false,
            BackColor = Theme.Surface,
            Padding = new Padding(0, 8, 0, 0),
        };
        actions.Controls.Add(_large);
        actions.Controls.Add(_bind);

        TableLayoutPanel layout = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Theme.Surface,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        TableLayoutPanel header = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Theme.Surface,
        };
        header.Controls.Add(_type, 0, 0);
        header.Controls.Add(_hash, 0, 1);
        header.Controls.Add(_summary, 0, 2);
        header.Controls.Add(_limitation, 0, 3);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(_preview, 0, 1);
        layout.Controls.Add(skinRow, 0, 2);
        layout.Controls.Add(actions, 0, 3);
        Controls.Add(layout);

        FlowLayoutPanel details = new()
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            AutoScroll = true, WrapContents = false, Padding = new Padding(8),
            BackColor = Theme.Surface,
        };
        foreach (Label label in new[] { _subtitle, _candidate, _hint })
        {
            label.Dock = DockStyle.None;
            label.AutoSize = true;
            label.Margin = new Padding(0, 0, 0, 8);
            details.Controls.Add(label);
        }

        playRow.Visible = false;
        details.Controls.Add(playRow);
        details.ClientSizeChanged += (_, _) =>
        {
            int width = Math.Max(1, details.ClientSize.Width - details.Padding.Horizontal
                - SystemInformation.VerticalScrollBarWidth);
            foreach (Label label in details.Controls.OfType<Label>())
            {
                label.MaximumSize = new Size(width, 0);
            }
        };
        Diagnostics.Controls.Add(details);

        ShowEmpty();
    }

    public event EventHandler<AnimationLargeState>? LargeRequested;
    internal TabPage Diagnostics { get; } = new("Diagnostics");

    public void ShowEmpty()
    {
        _generation.Begin();
        _loadCancel?.Cancel();
        _loadCancel = null;
        _loading = false;
        _playback.Stop();
        _animation = null;
        _session = null;
        _clip = null;
        _candidates = Array.Empty<AnimationSkinCandidate>();
        _candidateResult = EmptyCandidateResult();
        _skin.Items.Clear();
        _play.Text = "Play";
        _play.Enabled = false;
        _scrub.Enabled = false;
        _skin.Enabled = false;
        _large.Enabled = false;
        _bind.Enabled = false;
        _hash.Text = "";
        _discovery = "";
        _subtitle.Text = "Select a clip.";
        _summary.Text = _subtitle.Text;
        _candidate.Text = "";
        _hint.Text = "";
        _frame.Text = "frame -";
        _preview.Clear();
        _preview.ShowMessage("Select an animation clip.", false);
    }

    public void ResetForGame()
    {
        _assets = Array.Empty<AssetEntry>();
        _profile = null;
        ShowEmpty();
    }

    public void Pause()
    {
        if (_playback.Pause())
        {
            _play.Text = "Play";
        }
    }

    public void SetClip(
        AssetEntry animation,
        IReadOnlyList<AssetEntry> assets,
        GameProfile profile,
        GameSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(animation);
        if (_clip is not null
            && !_previewFailed
            && _animation is not null
            && _profile is not null
            && ReferenceEquals(_session, session)
            && (session is null || !session.IsDisposed)
            && ReferenceEquals(_profile, profile)
            && SameIdentity(_animation, animation))
        {
            _assets = assets;
            return;
        }

        CancelLoad();
        _animation = animation;
        _assets = assets;
        _profile = profile;
        _session = session;
        ShowLoading(animation);

        GameSessionLease? lease = null;
        CancellationTokenSource? cancel = null;
        bool scheduled = false;
        try
        {
            if (session is not null && !session.TryAcquireLease(out lease))
            {
                ShowClosedSession(animation);
                return;
            }

            // The lease keeps the session token source alive until this scheduled delegate ends,
            // including when a non-cooperative body read ignores cancellation.
            cancel = lease is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
            _loadCancel = cancel;
            scheduled = true;
            AsyncFaults.Observe(LoadAsync(cancel, lease), "animation clip load");
        }
        finally
        {
            if (!scheduled)
            {
                if (cancel is not null && ReferenceEquals(_loadCancel, cancel))
                {
                    _loadCancel = null;
                }

                cancel?.Dispose();
                lease?.Dispose();
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _loadCancel?.Cancel();
            _loadCancel = null;
            _playback.Dispose();
            Diagnostics.Dispose();
        }

        base.Dispose(disposing);
    }

    private static AnimationSkinCandidateResult LoadCandidates(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AnimationData data,
        CancellationToken cancellationToken) =>
        AnimationSkinCandidates.LoadWithDiagnostics(
            profile, assets, data, null, cancellationToken);

    private static AnimationSkinCandidateResult EmptyCandidateResult() =>
        new(
            Array.Empty<AnimationSkinCandidate>(),
            Array.Empty<AnimationCandidateDiagnostic>(),
            IsComplete: true);

    private static bool SameIdentity(AssetEntry left, AssetEntry right) =>
        AssetOccurrenceKey.TryCreate(left, out AssetOccurrenceKey first, out _)
        && AssetOccurrenceKey.TryCreate(right, out AssetOccurrenceKey second, out _)
        && first == second;

    private void CancelLoad()
    {
        CancellationTokenSource? cancel = _loadCancel;
        _loadCancel = null;
        cancel?.Cancel();
    }

    private void ShowLoading(AssetEntry animation)
    {
        _clip = null;
        _previewFailed = false;
        _candidates = Array.Empty<AnimationSkinCandidate>();
        _candidateResult = EmptyCandidateResult();
        _skin.Items.Clear();
        _playback.Stop();
        _play.Text = "Play";
        _hash.Text = $"0x{animation.NameHash:X16}";
        _discovery = "";
        _subtitle.Text = $"{AnimationText.SourceLabel(animation)} · reading clip...";
        _summary.Text = "Reading clip…";
        _candidate.Text = "Finding skins by bone name...";
        _hint.Text = "";
        _play.Enabled = false;
        _scrub.Enabled = false;
        _skin.Enabled = false;
        _large.Enabled = false;
        _bind.Enabled = false;
        _frame.Text = "frame -";
        _suppressScrub = true;
        try
        {
            _scrub.Maximum = 0;
            _scrub.Value = 0;
        }
        finally
        {
            _suppressScrub = false;
        }

        _preview.Clear();
        _preview.ShowMessage("Loading animation...", false);
    }

    private void ShowClosedSession(AssetEntry? animation)
    {
        _loading = false;
        _playback.Stop();
        _clip = null;
        _play.Text = "Play";
        _play.Enabled = false;
        _scrub.Enabled = false;
        _skin.Enabled = false;
        _large.Enabled = false;
        _bind.Enabled = false;
        _subtitle.Text = animation is null
            ? "Session closed."
            : $"{AnimationText.SourceLabel(animation)} · session closed.";
        _summary.Text = ClosedSessionMessage;
        _candidate.Text = "";
        _frame.Text = "frame -";
        _suppressScrub = true;
        try
        {
            _scrub.Maximum = 0;
            _scrub.Value = 0;
        }
        finally
        {
            _suppressScrub = false;
        }

        _preview.Clear();
        _preview.ShowMessage(ClosedSessionMessage, true);
    }

    private async Task LoadAsync(CancellationTokenSource cancel, GameSessionLease? lease)
    {
        int token = _generation.Begin();
        _loading = true;
        CancellationToken cancellationToken = cancel.Token;
        try
        {
            AssetEntry? animation = _animation;
            GameProfile? profile = _profile;
            IReadOnlyList<AssetEntry> assets = _assets;
            if (animation is null || profile is null)
            {
                return;
            }

            AnimationBody body = await Task.Run(
                () => RunBounded(() => _readBody(animation, cancellationToken), cancellationToken),
                cancellationToken);
            if (!CanPublish(token, cancellationToken))
            {
                return;
            }

            AnimationData data = body.Data;
            _duration = data.Duration;
            _boneCount = data.Bones.Count;
            string subtitle = data.Encoding == AnimationEncoding.Packed
                ? $"{AnimationText.SourceLabel(animation)} · {data.Duration:F3} s · " +
                  $"{data.KeyCount} keys · {data.Bones.Count} bones"
                : $"{AnimationText.SourceLabel(animation)} · {data.Duration:F3} s · " +
                  $"{data.FrameEntries} frame entries · " +
                  $"{data.FrameTerminators} entries at max frame";
            _discovery = AnimationText.DiscoveryStatus(data);
            _subtitle.Text = WithDiscovery(subtitle);
            _summary.Text = data.Encoding == AnimationEncoding.Packed
                ? $"{data.Duration:0.###} s · {data.KeyCount:N0} keys · {data.Bones.Count:N0} bones"
                : $"{data.Duration:0.###} s · {data.FrameEntries:N0} frame entries";

            AnimationSkinCandidateResult candidateResult = await Task.Run(
                () => RunBounded(
                    () => _loadCandidates(profile, assets, data, cancellationToken),
                    cancellationToken),
                cancellationToken);
            if (!CanPublish(token, cancellationToken))
            {
                return;
            }

            PublishCandidates(candidateResult);
            IReadOnlyList<AnimationSkinCandidate> candidates = candidateResult.Candidates;

            if (data.Encoding != AnimationEncoding.Packed)
            {
                ShowClipFailure(
                    AnimationClipReadKind.UnrecognizedEncoding,
                    AnimationText.FrameClipPreviewUnsupported,
                    candidateResult);
                return;
            }

            AnimationClipReadResult result = await Task.Run(
                () => RunBounded(() => _readClip(data, body.Body, cancellationToken), cancellationToken),
                cancellationToken);
            if (!CanPublish(token, cancellationToken))
            {
                return;
            }

            if (result.Clip is not { } clip)
            {
                ShowClipFailure(result.Kind, result.Message, candidateResult);
                return;
            }

            _clip = clip;
            if (candidates.Count == 0)
            {
                ShowNoSkin(candidateResult);
                return;
            }

            _skin.Enabled = true;
            _suppressSkin = true;
            try
            {
                _skin.SelectedIndex = 0;
            }
            finally
            {
                _suppressSkin = false;
            }

            UpdateCandidateLabel(candidates[0]);
            await LoadSkinCoreAsync(candidates[0], clip, cancellationToken, token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            if (CanPublish(token, cancellationToken))
            {
                _clip = null;
                _subtitle.Text = _animation is { } animation
                    ? $"{AnimationText.SourceLabel(animation)} · clip unavailable"
                    : "Clip unavailable.";
                _summary.Text = ex.Message;
                _candidate.Text = ex.Message;
                _preview.ShowMessage(ex.Message, true);
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCancel, cancel))
            {
                _loadCancel = null;
            }

            cancel.Dispose();

            // The scheduled delegate has ended; only now may the session lifetime drop the lease.
            lease?.Dispose();
            if (_generation.IsCurrent(token))
            {
                _loading = false;
            }
        }
    }

    private async Task LoadSkinAsync(AnimationSkinCandidate candidate)
    {
        AnimationClip? clip = _clip;
        if (clip is null || IsDisposed)
        {
            return;
        }

        // A new selection supersedes the previous preview even when session
        // acquisition below refuses the request.
        int token = _generation.Begin();
        CancelLoad();
        GameSessionLease? lease = null;
        CancellationTokenSource? cancel = null;
        try
        {
            if (_session is { } session && !session.TryAcquireLease(out lease))
            {
                ShowClosedSession(_animation);
                return;
            }

            cancel = lease is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
            _loadCancel = cancel;
            _loading = true;
            await LoadSkinCoreAsync(candidate, clip, cancel.Token, token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_loadCancel, cancel))
            {
                _loadCancel = null;
            }

            cancel?.Dispose();

            // The scheduled delegate has ended; only now may the session lifetime drop the lease.
            lease?.Dispose();
            if (_generation.IsCurrent(token))
            {
                _loading = false;
            }
        }
    }

    private async Task LoadSkinCoreAsync(
        AnimationSkinCandidate candidate,
        AnimationClip clip,
        CancellationToken cancellationToken,
        int token)
    {
        AssetEntry? animation = _animation;
        GameProfile? profile = _profile;
        IReadOnlyList<AssetEntry> assets = _assets;
        if (animation is null || profile is null
            || !CanPublish(token, cancellationToken))
        {
            return;
        }

        _playback.Stop();
        _play.Text = "Play";
        _play.Enabled = false;
        _scrub.Enabled = false;
        _large.Enabled = false;
        _bind.Enabled = false;
        _preview.ShowMessage("Loading preview...", false);
        try
        {
            bool loaded = await _preview.LoadAsync(
                profile,
                assets,
                candidate.Skin,
                candidate.SkeletonRoot,
                clip,
                cancellationToken,
                frame: 0,
                applied: false,
                skeletonOccurrence: candidate.SkeletonOccurrence,
                meshBodies: _session is { } session
                    && ReferenceEquals(session.Assets, assets)
                    ? session.MeshBodies
                    : null);
            if (!CanPublish(token, cancellationToken))
            {
                return;
            }

            if (!loaded)
            {
                // Keep the decoded clip for skin switching, but allow the same clip to be
                // selected again after a failed skin preview. Without this flag the early
                // identity reuse in SetClip made the failure permanent for that clip.
                _previewFailed = true;
                UpdateFrameLabel();
                return;
            }

            _previewFailed = false;
            _hint.Text = AnimationText.WithPackedWarning(_hint.Text, clip);
            _hint.Text = AnimationText.WithDiagnostics(
                _hint.Text, _preview.Diagnostics);
            // Ordinary UI is metadata and bind-pose inspection only. Pose application is
            // unverified and still produces distorted skinned geometry, so playback and
            // frame deformation stay disabled here; the diagnostic CLI retains its
            // explicit evidence path.
            _hint.Text = AnimationText.WithDiagnostics(
                _hint.Text, [AnimationText.AnimatedDeformationDisabled]);
            _hint.AccessibleDescription = _hint.Text;
            _scrub.Maximum = Math.Max(0, _preview.FrameCount - 1);
            _scrub.Value = 0;
            _scrub.Enabled = false;
            _play.Enabled = false;
            _large.Enabled = _preview.HasPose;
            _bind.Enabled = _preview.HasPose;
            _subtitle.Text = WithDiscovery(
                $"{AnimationText.SourceLabel(animation)} · {_duration:F3} s · " +
                $"{_preview.FrameCount} frames" +
                (_preview.MissingTailFrames > 0
                    ? _preview.MissingTailFrames == 1
                        ? " · 1 tail key held"
                        : $" · {_preview.MissingTailFrames} tail keys held"
                    : string.Empty) +
                $" · {_boneCount} bones · " +
                AnimationText.PlaybackStatus(clip));
            _preview.Fit();
            UpdateFrameLabel();
        }
        finally
        {
            if (_generation.IsCurrent(token))
            {
                _loading = false;
            }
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

    private float PlaybackDuration => _clip?.Duration ?? _duration;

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
        _large.Enabled = false;
    }

    private void ShowClipFailure(
        AnimationClipReadKind kind,
        string message,
        AnimationSkinCandidateResult candidateResult)
    {
        string text = AnimationText.ClipFailureText(kind, message, frameClip: false);
        StopPlayback();
        _clip = null;
        _skin.Enabled = false;
        _bind.Enabled = false;
        _candidate.Text = kind == AnimationClipReadKind.UnrecognizedEncoding
            ? AnimationText.FrameBoneNamesNotEvaluated
            : CandidateLabel(candidateResult);
        _hint.Text = AnimationText.WithDiagnostics("", candidateResult.Diagnostics);
        _preview.Clear();
        _preview.ShowMessage(text, true);
        UpdateFrameLabel();
    }

    private void ShowNoSkin(AnimationSkinCandidateResult candidateResult)
    {
        _play.Enabled = false;
        _scrub.Enabled = false;
        _skin.Enabled = false;
        _large.Enabled = false;
        _bind.Enabled = false;
        _candidate.Text = CandidateLabel(candidateResult);
        _hint.Text = AnimationText.WithDiagnostics("", candidateResult.Diagnostics);
        string message = candidateResult.IsAmbiguous
            ? "No skin can be selected while same-hash skeleton occurrences are ambiguous."
            : !candidateResult.IsComplete
                ? "No matching skin was found in a partial scan."
                : "No skin shares this clip's bone names.";
        _preview.Clear();
        _preview.ShowMessage(message, true);
        UpdateFrameLabel();
    }

    private static string CandidateLabel(AnimationSkinCandidateResult candidateResult)
    {
        if (candidateResult.Candidates.Count == 0)
        {
            return candidateResult.IsAmbiguous
                ? "No unique skin match: skeleton occurrences are ambiguous."
                : !candidateResult.IsComplete
                    ? "No matching skin found in a partial scan."
                    : "No skin shares these bone names.";
        }

        AnimationSkinCandidate candidate = candidateResult.Candidates[0];
        string label = AnimationCandidateText.Label(
            candidate.Matched,
            candidate.UniqueTrackNames,
            candidate.TotalTracks,
            candidate.DuplicateTracks,
            $"skin 0x{candidate.SkinHash:X16}");
        if (!candidateResult.IsComplete)
        {
            label += " · partial scan";
        }

        if (candidateResult.IsAmbiguous)
        {
            label += " · occurrence ambiguous";
        }

        return label;
    }

    private void PublishCandidates(AnimationSkinCandidateResult candidateResult)
    {
        _candidateResult = candidateResult;
        _candidates = candidateResult.Candidates;
        _skin.Items.Clear();
        foreach (AnimationSkinCandidate candidate in _candidates)
        {
            _skin.Items.Add(AnimationCandidateText.ComboItem(
                candidate.SkinHash,
                candidate.Matched,
                candidate.UniqueTrackNames,
                candidate.TotalTracks,
                candidate.DuplicateTracks));
        }
    }

    private bool CanPublish(int token, CancellationToken cancellationToken) =>
        !IsDisposed && !cancellationToken.IsCancellationRequested
        && _session?.IsDisposed != true
        && _generation.IsCurrent(token);

    private T RunBounded<T>(Func<T> work, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _waitingWorkers);
        try
        {
            _workerGate.Wait(cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _waitingWorkers);
        }

        Interlocked.Increment(ref _activeWorkers);
        try
        {
            return work();
        }
        finally
        {
            Interlocked.Decrement(ref _activeWorkers);
            _workerGate.Release();
        }
    }

    internal (int Active, int Waiting, int GateCount) WorkerStateForTest =>
        (Volatile.Read(ref _activeWorkers),
            Volatile.Read(ref _waitingWorkers),
            _workerGate.CurrentCount);

    private string WithDiscovery(string text) =>
        _discovery.Length == 0 ? text : $"{text} · {_discovery}";

    private void UpdateFrameLabel()
    {
        _frame.Text = _preview.FrameCount == 0
            ? "frame -"
            : _preview.IsApplied
                ? $"frame {_preview.Frame} / {_preview.FrameCount - 1}"
                : "bind pose";
        _suppressScrub = true;
        try
        {
            _scrub.Value = _preview.Frame;
        }
        finally
        {
            _suppressScrub = false;
        }
    }

    private void UpdateCandidateLabel(AnimationSkinCandidate candidate)
    {
        string label = AnimationCandidateText.Label(
            candidate.Matched,
            candidate.UniqueTrackNames,
            candidate.TotalTracks,
            candidate.DuplicateTracks,
            $"preview skin 0x{candidate.SkinHash:X16}");
        if (!_candidateResult.IsComplete)
        {
            label += " · partial scan";
        }

        if (_candidateResult.IsAmbiguous)
        {
            label += " · occurrence ambiguous";
        }

        _candidate.Text = label;
        string skeleton = candidate.SkeletonOccurrence is { } occurrence
            ? $"{Path.GetFileName(occurrence.ArchivePath)}@{occurrence.Offset:X}"
            : $"0x{candidate.SkeletonRoot:X16}";
        _hint.Text =
            $"Rig fit not verified · skeleton {skeleton} · " +
            $"{candidate.SkeletonBones} bones";
        _hint.Text = AnimationText.WithDiagnostics(
            _hint.Text, _candidateResult.Diagnostics);
    }

    private void ShowBind()
    {
        _playback.ShowBind();
        _play.Text = "Play";
        _suppressScrub = true;
        try
        {
            _scrub.Value = 0;
        }
        finally
        {
            _suppressScrub = false;
        }

        UpdateFrameLabel();
    }

    private void OpenLargePreview()
    {
        AssetEntry? animation = _animation;
        if (animation is null || _skin.SelectedIndex < 0
            || _skin.SelectedIndex >= _candidates.Count
            || !_preview.HasPose)
        {
            return;
        }

        AnimationSkinCandidate candidate = _candidates[_skin.SelectedIndex];
        AnimationLargeState large = new(
            candidate.SkinHash,
            candidate.Skin.ArchivePath,
            candidate.Skin.Row.BodyOffset,
            candidate.SkeletonRoot,
            _preview.IsApplied ? _preview.Frame : 0,
            _preview.IsApplied,
            candidate.Matched,
            candidate.TotalTracks,
            candidate.SkeletonBones,
            _duration,
            _boneCount,
            UniqueTrackNames: candidate.UniqueTrackNames,
            DuplicateTracks: candidate.DuplicateTracks,
            IsExperimental: _clip?.IsExperimental == true,
            IsVerified: _clip?.IsVerified == true,
            IsPartial: _clip?.IsPartial == true,
            SkinBodyArchivePath: candidate.Skin.BodyArchivePath,
            SkeletonOccurrence: candidate.SkeletonOccurrence);
        Pause();
        LargeRequested?.Invoke(this, large);
    }

    private static AnimationBody ReadBody(
        AssetEntry animation,
        CancellationToken cancellationToken) =>
        AnimationBodyReader.Read(animation, cancellationToken);
}
