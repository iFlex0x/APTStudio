// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Globalization;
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
    private readonly Label _hint = new();
    private readonly PosePreview _preview = new();
    private readonly Button _play = new();
    private readonly Button _large = new();
    private readonly Button _bind = new();
    private readonly TrackBar _scrub = new();
    private readonly Label _frame = new();
    private readonly ComboBox _skin = new();
    private readonly Label _skinLabel = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
    private readonly AnimationPlaybackClock _clock;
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
    private bool _playing;
    private bool _suppressScrub;
    private bool _loading;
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
        _clock = new AnimationPlaybackClock(playbackTimestamp);
        BackColor = Theme.Surface;
        Padding = new Padding(14, 13, 14, 10);

        _type.Text = "ANIMATION_Z · CLIP";
        _type.ForeColor = BrowserVisual.Faint;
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
        _subtitle.Height = 18;
        _subtitle.AutoEllipsis = true;

        _candidate.Font = BrowserVisual.UiSmall;
        _candidate.ForeColor = Theme.Muted;
        _candidate.Dock = DockStyle.Top;
        _candidate.Height = 18;
        _candidate.AutoEllipsis = true;

        _hint.Font = BrowserVisual.RowSmall;
        _hint.ForeColor = BrowserVisual.Faint;
        _hint.Dock = DockStyle.Top;
        _hint.Height = 16;
        _hint.AutoEllipsis = true;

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

            if (_playing)
            {
                _playing = false;
                _timer.Stop();
                _clock.Stop();
                _play.Text = "Play";
            }

            if (!_preview.SetFrame(_scrub.Value))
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
            if (_loading || _skin.SelectedIndex < 0 || _skin.SelectedIndex >= _candidates.Count)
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
            RowCount = 6,
            BackColor = Theme.Surface,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        TableLayoutPanel header = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = Theme.Surface,
        };
        header.Controls.Add(_type, 0, 0);
        header.Controls.Add(_hash, 0, 1);
        header.Controls.Add(_subtitle, 0, 2);
        header.Controls.Add(_candidate, 0, 3);
        header.Controls.Add(_hint, 0, 4);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(_preview, 0, 1);
        layout.Controls.Add(playRow, 0, 2);
        layout.Controls.Add(skinRow, 0, 3);
        layout.Controls.Add(actions, 0, 4);
        Controls.Add(layout);

        _timer.Tick += (_, _) => AdvancePlayback();
        ShowEmpty();
    }

    public event EventHandler<AnimationLargeState>? LargeRequested;

    public void ShowEmpty()
    {
        _generation.Begin();
        _loadCancel?.Cancel();
        _loadCancel = null;
        _loading = false;
        _playing = false;
        _timer.Stop();
        _clock.Stop();
        _animation = null;
        _session = null;
        _clip = null;
        _candidates = Array.Empty<AnimationSkinCandidate>();
        _candidateResult = EmptyCandidateResult();
        _skin.Items.Clear();
        _play.Enabled = false;
        _scrub.Enabled = false;
        _skin.Enabled = false;
        _large.Enabled = false;
        _bind.Enabled = false;
        _hash.Text = "";
        _discovery = "";
        _subtitle.Text = "Select a clip.";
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
        if (!_playing)
        {
            return;
        }

        _playing = false;
        _timer.Stop();
        _clock.Stop();
        _play.Text = "Play";
    }

    public void SetClip(
        AssetEntry animation,
        IReadOnlyList<AssetEntry> assets,
        GameProfile profile,
        GameSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(animation);
        if (_clip is not null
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
            _timer.Dispose();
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
        left.NameHash == right.NameHash
        && left.ArchivePath.Equals(right.ArchivePath, StringComparison.Ordinal)
        && left.BodyArchivePath.Equals(right.BodyArchivePath, StringComparison.Ordinal)
        && left.Row.BodyOffset == right.Row.BodyOffset
        && left.Revision == right.Revision;

    private void CancelLoad()
    {
        CancellationTokenSource? cancel = _loadCancel;
        _loadCancel = null;
        cancel?.Cancel();
    }

    private void ShowLoading(AssetEntry animation)
    {
        _clip = null;
        _candidates = Array.Empty<AnimationSkinCandidate>();
        _candidateResult = EmptyCandidateResult();
        _skin.Items.Clear();
        _playing = false;
        _timer.Stop();
        _clock.Stop();
        _play.Text = "Play";
        _hash.Text = $"0x{animation.NameHash:X16}";
        _discovery = "";
        _subtitle.Text = $"{AnimationText.SourceLabel(animation)} · reading clip...";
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

    private void ShowClosedSession(AssetEntry animation)
    {
        _loading = false;
        _subtitle.Text = $"{AnimationText.SourceLabel(animation)} · session closed.";
        _candidate.Text = "";
        _frame.Text = "frame -";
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
                  $"{data.FrameTerminators} track terminators";
            _discovery = AnimationText.DiscoveryStatus(data);
            _subtitle.Text = WithDiscovery(subtitle);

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
            _skin.SelectedIndex = 0;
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

        CancellationTokenSource cancel = ReplaceLoadCancel();
        int token = _generation.Begin();
        _loading = true;
        try
        {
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

            cancel.Dispose();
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

        _playing = false;
        _timer.Stop();
        _clock.Stop();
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
                skeletonOccurrence: candidate.SkeletonOccurrence);
            if (!CanPublish(token, cancellationToken))
            {
                return;
            }

            if (!loaded)
            {
                UpdateFrameLabel();
                return;
            }

            _hint.Text = AnimationText.WithDiagnostics(
                _hint.Text, _preview.Diagnostics);
            _scrub.Maximum = Math.Max(0, _preview.FrameCount - 1);
            _scrub.Value = 0;
            _scrub.Enabled = _preview.FrameCount > 1;
            _play.Enabled = _preview.FrameCount > 1;
            _large.Enabled = _preview.HasPose;
            _bind.Enabled = _preview.HasPose;
            _subtitle.Text = WithDiscovery(
                $"{AnimationText.SourceLabel(animation)} · {_duration:F3} s · " +
                $"{_preview.FrameCount} frames · {_boneCount} bones · " +
                AnimationText.NominalPlayback);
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
        if (!_preview.HasPose || _preview.FrameCount <= 1)
        {
            return;
        }

        if (!_preview.IsApplied)
        {
            if (!_preview.SetFrame(0))
            {
                StopPlayback();
                UpdateFrameLabel();
                return;
            }

            UpdateFrameLabel();
        }

        _playing = !_playing;
        _play.Text = _playing ? "Stop" : "Play";
        if (_playing)
        {
            if (_preview.Frame >= _preview.FrameCount - 1)
            {
                if (!_preview.SetFrame(0))
                {
                    StopPlayback();
                    UpdateFrameLabel();
                    return;
                }

                UpdateFrameLabel();
            }

            _clock.Start(AnimationPlaybackClock.OffsetForFrame(
                _preview.Frame, _preview.FrameCount, PlaybackDuration));
            _timer.Start();
        }
        else
        {
            _clock.Stop();
            _timer.Stop();
        }
    }

    private float PlaybackDuration => _clip?.Duration ?? _duration;

    private void AdvancePlayback()
    {
        if (!_playing || _preview.FrameCount <= 1)
        {
            return;
        }

        int frame = AnimationPlaybackClock.FrameAt(
            _clock.ElapsedSeconds, _preview.FrameCount, PlaybackDuration);
        if (frame != _preview.Frame && !_preview.SetFrame(frame))
        {
            StopPlayback();
        }

        UpdateFrameLabel();
    }

    private void StopPlayback()
    {
        _playing = false;
        _timer.Stop();
        _clock.Stop();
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
        string text = kind switch
        {
            AnimationClipReadKind.RotationOutsideUnitSphere =>
                AnimationText.PackedRotationModelRejected,
            AnimationClipReadKind.NoReadableRotationBlock =>
                AnimationText.PackedRotationNoReadableBlock,
            AnimationClipReadKind.DecodedBudgetExceeded =>
                $"{AnimationText.PackedRotationBudgetExceeded} {message}",
            _ => message,
        };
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

    private CancellationTokenSource ReplaceLoadCancel()
    {
        CancellationTokenSource cancel = new();
        CancellationTokenSource? previous = _loadCancel;
        _loadCancel = cancel;
        previous?.Cancel();
        return cancel;
    }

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
        _playing = false;
        _timer.Stop();
        _clock.Stop();
        _play.Text = "Play";
        _preview.ShowBind();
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
            DuplicateTracks: candidate.DuplicateTracks);
        Pause();
        LargeRequested?.Invoke(this, large);
    }

    private static AnimationBody ReadBody(
        AssetEntry animation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!animation.BodyAvailable)
        {
            throw new InvalidDataException(
                $"{AnimationText.SourceLabel(animation)} has no readable body: {animation.BodyError}");
        }

        using FileStream stream = new(
            animation.BodyArchivePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        AnimationBody body = AnimationDecoder.ReadBody(
            stream, animation.BodyArchivePath, animation.Row);
        cancellationToken.ThrowIfCancellationRequested();
        return body;
    }
}
