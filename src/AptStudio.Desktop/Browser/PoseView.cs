// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Numerics;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;

namespace AptStudio.Desktop.Browser;

internal sealed class PoseView : Panel
{
    private const string ClosedSessionMessage = "The game session is closed.";

    private readonly GameProfile _profile;
    private readonly IReadOnlyList<AssetEntry> _assets;
    private readonly AssetEntry _skin;
    private readonly ulong _skeletonRoot;
    private readonly ulong _animationHash;
    private readonly AssetEntry? _animationEntry;
    private readonly bool _showAnimation;
    private readonly GameSession? _session;
    private readonly Action? _beforePoseLoadForTest;
    private readonly Action<CancellationToken>? _beforeAnimationLoadForTest;
    private readonly Func<AnimationData, byte[], CancellationToken, AnimationClipReadResult>
        _readClip;
    private readonly LoadGeneration _animationGeneration = new();
    // Serializes the async animation worker. Obsolete waiters exit by cancellation; the
    // synchronous screenshot path deliberately bypasses it and is authoritative instead.
    // Never disposed: no AvailableWaitHandle is used, and disposing while a canceled waiter
    // is unwinding would turn its expected cancellation into ObjectDisposedException.
    private readonly SemaphoreSlim _animationWorkers = new(1, 1);
    private readonly AnimationPlaybackClock _clock;
    private readonly Label _title = new();
    private readonly MeshView _view = new();
    private readonly DataGridView _bones = new();
    private readonly Dictionary<ulong, int> _boneRows = new();
    private readonly Dictionary<int, (float X, float Y, float Z)> _angles = new();
    private readonly NumericUpDown _x = CreateAngle();
    private readonly NumericUpDown _y = CreateAngle();
    private readonly NumericUpDown _z = CreateAngle();
    private readonly CheckBox _wire = new();
    private readonly Button _reset = new();
    private readonly Label _status = new();
    private readonly TextBox _animationBox = new();
    private readonly Button _animationUse = new();
    private readonly Button _animationPlay = new();
    private readonly Label _frameLabel = new();
    private readonly System.Windows.Forms.Timer _timer = new();
    private SkinDeformer? _deformer;
    private SkeletonData? _skeleton;
    private AnimationClipBinding? _binding;
    private Quaternion?[]? _sampleTracks;
    private SkinPoseBuffer? _poseBuffer;
    private CancellationTokenSource? _loadCancel;
    private CancellationTokenSource? _animationCancel;
    private GameSessionLease? _lease;
    private Font? _ownedGridHeaderFont;
    private Font? _ownedStatusFont;
    private int _selectedBone = -1;
    private int _frame;
    private float _animationDuration;
    private bool _suppress;
    private bool _loaded;
    private bool _loading;
    private bool _loadInFlight;
    private bool _releaseLeaseOnLoadEnd;
    private bool _animating;
    private bool _experimental;
    private bool _verified;
    private bool _partial;

    internal bool LoadSucceeded { get; private set; }

    internal string? LoadError { get; private set; }

    public PoseView(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry skin,
        ulong skeletonRoot,
        bool showAnimation,
        ulong animationHash = 0,
        AssetEntry? animationEntry = null,
        GameSession? session = null,
        // Test-only synchronous hook at the start of LoadPose. It cannot supply a pose result
        // and is null in production.
        Action? beforePoseLoadForTest = null,
        // Test-only worker-thread hook immediately before the animation body is opened. It must
        // not touch controls; null in production.
        Action<CancellationToken>? beforeAnimationLoadForTest = null,
        // Test-only clip reader override. Production uses the token-aware Core reader.
        Func<AnimationData, byte[], CancellationToken, AnimationClipReadResult>? readClipForTest = null,
        // Test-only monotonic timestamp source for deterministic playback tests.
        Func<long>? clockTimestampForTest = null)
    {
        _clock = new AnimationPlaybackClock(clockTimestampForTest);
        _profile = profile;
        _assets = assets;
        _skin = skin;
        _skeletonRoot = skeletonRoot;
        _animationHash = animationHash;
        _animationEntry = animationEntry;
        _showAnimation = showAnimation;
        _session = session;
        _beforePoseLoadForTest = beforePoseLoadForTest;
        _beforeAnimationLoadForTest = beforeAnimationLoadForTest;
        _readClip = readClipForTest ?? AnimationClipReader.TryRead;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        DoubleBuffered = true;

        _title.Text =
            $"Pose 0x{skin.NameHash:X16} · skeleton 0x{skeletonRoot:X16}";
        _title.AutoEllipsis = true;
        _title.Dock = DockStyle.Fill;
        _title.Height = 23;
        _title.Font = BrowserVisual.Title;
        _title.ForeColor = Theme.Text;
        _title.TextAlign = ContentAlignment.MiddleLeft;
        _title.Padding = new Padding(8, 0, 8, 0);

        ConfigureToolbar();
        ConfigureBones();
        _view.Dock = DockStyle.Fill;

        TableLayoutPanel content = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Background,
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.Controls.Add(_bones, 0, 0);
        content.Controls.Add(_view, 1, 0);

        Control animationBar = CreateAnimationBar();
        animationBar.Visible = _showAnimation;
        TableLayoutPanel root = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = Theme.Background,
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        root.Controls.Add(_title, 0, 0);
        root.Controls.Add(CreateBar(), 0, 1);
        root.Controls.Add(animationBar, 0, 2);
        root.Controls.Add(content, 0, 3);
        root.Controls.Add(_status, 0, 4);
        Controls.Add(root);

        _status.Text = "select a bone, set X/Y/Z | drag to orbit, right-drag to pan, wheel to zoom";
        _status.AutoEllipsis = true;
        _status.AutoSize = false;
        _status.Dock = DockStyle.Fill;
        _status.Height = 24;
        _status.ForeColor = Theme.Muted;
        _status.Padding = new Padding(8, 4, 8, 6);

        _timer.Interval = 33;
        _timer.Tick += (_, _) => AdvanceFrame();
    }

    internal async Task LoadAsync()
    {
        if (IsDisposed)
        {
            return;
        }

        if (_loaded)
        {
            LoadSucceeded = true;
            LoadError = null;
            return;
        }

        if (_loading)
        {
            return;
        }

        LoadSucceeded = false;
        LoadError = null;
        GameSessionLease? acquired = null;
        CancellationTokenSource? cancel = null;
        bool started = false;
        try
        {
            if (_lease is null && _session is { } session)
            {
                if (!session.TryAcquireLease(out acquired))
                {
                    LoadError = ClosedSessionMessage;
                    ShowClosedSession();
                    return;
                }

                _lease = acquired;
            }

            cancel = _lease is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(_lease.Token);
            try
            {
                _loadCancel = cancel;
                _loadInFlight = true;
                _loading = true;
                CancellationToken token = cancel.Token;
                _status.Text = "loading skin...";
                started = true;
                PoseLoad result = await Task.Run(() => LoadPose(token), token);
                if (IsDisposed)
                {
                    return;
                }

                _deformer = result.Deformer;
                _skeleton = result.Skeleton;
                _poseBuffer = null;
                _view.SetMesh(result.Bind);
                FillBones();
                _loaded = true;
                LoadSucceeded = true;
                LoadError = null;
                _status.Text =
                    $"{result.Deformer.Parts.Count:N0} parts | " +
                    $"{result.Deformer.Bones.Count:N0} bones | bind pose";
                if (result.Diagnostics.Count > 0)
                {
                    _status.Text += " · " + string.Join(" ", result.Diagnostics);
                }
                if (_animationHash != 0 && _skeleton is not null && !IsDisposed)
                {
                    _animationBox.Text = _animationHash.ToString(
                        "X16", CultureInfo.InvariantCulture);
                    await UseAnimationAsync();
                }
            }
            catch (OperationCanceledException)
            {
                LoadError = "Pose load was cancelled.";
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                or UnauthorizedAccessException or NotSupportedException
                or AmbiguousBodyException)
            {
                LoadError = ex.Message;
                if (!IsDisposed)
                {
                    _view.ShowMessage(ex.Message, true);
                    _status.Text = ex.Message;
                }
            }
            finally
            {
                if (started)
                {
                    if (ReferenceEquals(_loadCancel, cancel))
                    {
                        _loadCancel = null;
                    }

                    cancel.Dispose();
                    _loading = false;
                }
            }
        }
        finally
        {
            if (!started)
            {
                // Setup failed or was refused before the load started. Undo partial ownership
                // without hiding the primary exception.
                if (cancel is not null)
                {
                    if (ReferenceEquals(_loadCancel, cancel))
                    {
                        _loadCancel = null;
                    }

                    cancel.Dispose();
                }

                if (acquired is not null)
                {
                    _lease = null;
                    acquired.Dispose();
                    _releaseLeaseOnLoadEnd = false;
                }

                _loadInFlight = false;
                _loading = false;
            }
            else
            {
                if (_releaseLeaseOnLoadEnd)
                {
                    // Dispose deferred the release until the scheduled delegate actually ended.
                    _lease?.Dispose();
                    _lease = null;
                    _releaseLeaseOnLoadEnd = false;
                }

                _loadInFlight = false;
            }
        }
    }

    private void ShowClosedSession()
    {
        _view.ShowMessage(ClosedSessionMessage, true);
        _status.Text = ClosedSessionMessage;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Stop();
            _timer.Dispose();
            _animationGeneration.Begin();
            CancelAnimation();
            _loadCancel?.Cancel();
            _loadCancel = null;
            if (_loadInFlight)
            {
                // The scheduled delegate may still be blocked in a non-cooperative read.
                // LoadAsync releases the lease in its outer finally after that delegate ends.
                _releaseLeaseOnLoadEnd = true;
            }
            else
            {
                _lease?.Dispose();
                _lease = null;
            }

            _ownedGridHeaderFont?.Dispose();
            _ownedGridHeaderFont = null;
            _ownedStatusFont?.Dispose();
            _ownedStatusFont = null;
        }

        base.Dispose(disposing);
    }

    internal bool PoseForShot(ulong boneHash, float x, float y, float z)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
        {
            return false;
        }

        if (!_boneRows.TryGetValue(boneHash, out int row))
        {
            return false;
        }

        _bones.CurrentCell = _bones.Rows[row].Cells[0];
        _bones.Rows[row].Selected = true;
        SelectBone(row);
        _suppress = true;
        try
        {
            _x.Value = (decimal)x;
            _y.Value = (decimal)y;
            _z.Value = (decimal)z;
        }
        finally
        {
            _suppress = false;
        }

        ApplyAngles();
        return true;
    }

    internal void SetDpiScale(float scale)
    {
        if (scale <= 0f)
        {
            return;
        }

        _bones.RowTemplate.Height = (int)Math.Round(20 * scale);
        _bones.ColumnHeadersHeight = (int)Math.Round(22 * scale);
        ReplaceGridHeaderFont(new Font("Segoe UI Semibold", 8.5f * scale));
        foreach (DataGridViewColumn column in _bones.Columns)
        {
            if (column.Tag is int width)
            {
                column.Width = (int)Math.Round(width * scale);
            }
        }

        ReplaceStatusFont(new Font("Segoe UI", 8.5f * scale));
    }

    private void ReplaceGridHeaderFont(Font font)
    {
        Font? installed = _bones.ColumnHeadersDefaultCellStyle.Font;
        if (installed is not null && installed.Equals(font))
        {
            // The style keeps the installed font when the replacement is equal. Disposing
            // the previous owned font here would leave the grid painting a dead font.
            font.Dispose();
            return;
        }

        try
        {
            _bones.ColumnHeadersDefaultCellStyle.Font = font;
        }
        catch
        {
            font.Dispose();
            throw;
        }

        if (!ReferenceEquals(_bones.ColumnHeadersDefaultCellStyle.Font, font))
        {
            // The style refused the replacement; the previous font remains installed.
            font.Dispose();
            return;
        }

        Font? previous = _ownedGridHeaderFont;
        _ownedGridHeaderFont = font;
        previous?.Dispose();
    }

    private void ReplaceStatusFont(Font font)
    {
        Font? installed = _status.Font;
        if (installed is not null && installed.Equals(font))
        {
            // Control.Font ignores an equal-value assignment. The previous owned font is
            // still installed, so it must stay alive until a distinct font replaces it.
            font.Dispose();
            return;
        }

        try
        {
            _status.Font = font;
        }
        catch
        {
            font.Dispose();
            throw;
        }

        if (!ReferenceEquals(_status.Font, font))
        {
            // The control kept a different font; the replacement was never installed.
            font.Dispose();
            return;
        }

        Font? previous = _ownedStatusFont;
        _ownedStatusFont = font;
        previous?.Dispose();
    }

    private static NumericUpDown CreateAngle()
    {
        NumericUpDown number = new()
        {
            Minimum = -180,
            Maximum = 180,
            DecimalPlaces = 0,
            Increment = 5,
            Width = 62,
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = HorizontalAlignment.Right,
            Margin = new Padding(2, 3, 8, 3),
        };
        return number;
    }

    private void ConfigureToolbar()
    {
        _reset.Text = "Reset";
        BrowserButtons.Style(_reset, BrowserButtonRole.Ordinary, Theme.Background);
        _reset.AutoSize = true;
        _reset.Click += (_, _) => ResetPose();

        _wire.Text = "Wireframe";
        _wire.AutoSize = true;
        _wire.ForeColor = Theme.Text;
        _wire.FlatStyle = FlatStyle.Flat;
        _wire.Margin = new Padding(0, 6, 14, 3);
        _wire.CheckedChanged += (_, _) => _view.SetWireframe(_wire.Checked);

        _x.ValueChanged += (_, _) => ApplyAngles();
        _y.ValueChanged += (_, _) => ApplyAngles();
        _z.ValueChanged += (_, _) => ApplyAngles();
    }

    private Control CreateBar()
    {
        FlowLayoutPanel bar = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = Theme.Background,
            Padding = new Padding(6, 2, 6, 2),
            WrapContents = false,
        };
        bar.Controls.Add(_reset);
        bar.Controls.Add(_wire);
        bar.Controls.Add(AngleLabel("X"));
        bar.Controls.Add(_x);
        bar.Controls.Add(AngleLabel("Y"));
        bar.Controls.Add(_y);
        bar.Controls.Add(AngleLabel("Z"));
        bar.Controls.Add(_z);
        return bar;
    }

    private Control CreateAnimationBar()
    {
        Label label = new()
        {
            Text = "Anim",
            AutoSize = true,
            ForeColor = Theme.Muted,
            Margin = new Padding(0, 7, 4, 3),
        };
        _animationBox.Width = 150;
        _animationBox.MaxLength = 18;
        _animationBox.CharacterCasing = CharacterCasing.Upper;
        _animationBox.BackColor = Theme.Surface;
        _animationBox.ForeColor = Theme.Text;
        _animationBox.BorderStyle = BorderStyle.FixedSingle;
        _animationBox.Margin = new Padding(2, 4, 4, 3);
        _animationBox.PlaceholderText = "Animation_Z hash";

        _animationUse.Text = "Load";
        BrowserButtons.Style(_animationUse, BrowserButtonRole.Ordinary, Theme.Background);
        _animationUse.AutoSize = true;
        _animationUse.Click += async (_, _) => await UseAnimationAsync();

        _animationPlay.Text = "Play";
        _animationPlay.Enabled = false;
        BrowserButtons.Style(_animationPlay, BrowserButtonRole.Primary, Theme.Background);
        _animationPlay.AutoSize = true;
        _animationPlay.Click += (_, _) => TogglePlay();

        _frameLabel.Text = "frame -";
        _frameLabel.AutoSize = true;
        _frameLabel.ForeColor = Theme.Muted;
        _frameLabel.Margin = new Padding(4, 7, 4, 3);

        FlowLayoutPanel bar = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = Theme.Background,
            Padding = new Padding(6, 2, 6, 2),
            WrapContents = false,
        };
        bar.Controls.Add(label);
        bar.Controls.Add(_animationBox);
        bar.Controls.Add(_animationUse);
        bar.Controls.Add(_animationPlay);
        bar.Controls.Add(_frameLabel);
        return bar;
    }

    private async Task UseAnimationAsync()
    {
        if (IsDisposed)
        {
            return;
        }

        // Every request is authoritative over the previous one, including a rejected request:
        // bump the generation and cancel the older load before validating this one.
        int generation = _animationGeneration.Begin();
        CancelAnimation();

        if (_skeleton is null)
        {
            _animationUse.Enabled = true;
            return;
        }

        if (!TryHash(_animationBox.Text, out ulong hash))
        {
            _status.Text = "animation hash must be 16 hex digits.";
            _animationUse.Enabled = true;
            return;
        }

        GameSessionLease? lease = null;
        CancellationTokenSource? cancel = null;
        CancellationToken token = default;
        bool scheduled = false;
        try
        {
            // Retain a lifetime for this operation instead of reusing the view lease: Dispose
            // may release the view lease before a secondary load finishes.
            if (_session is { } session && !session.TryAcquireLease(out lease))
            {
                ShowClosedSession();
                _animationUse.Enabled = true;
                return;
            }

            cancel = lease is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
            _animationCancel = cancel;
            token = cancel.Token;
            _animationUse.Enabled = false;
            scheduled = true;
            AnimationLoad load = await Task.Run(
                () => LoadClip(hash, token, runTestHook: true, boundWorker: true), token);
            if (!CanPublishAnimation(generation, token))
            {
                return;
            }

            if (!load.IsDecoded)
            {
                ShowAnimationFailure(load.Kind, load.Message);
                return;
            }

            if (load.Clip is not { } clip || !BindAnimation(clip))
            {
                return;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException or AmbiguousBodyException)
        {
            if (CanPublishAnimation(generation, token))
            {
                ShowTechnicalFailure(ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_animationCancel, cancel))
            {
                _animationCancel = null;
            }

            cancel?.Dispose();
            lease?.Dispose();
            // A disposed session is closing the form; leaving the button disabled is the
            // fail-closed convention. The acquisition-refusal path above is different: it
            // shows the closed-session message immediately and keeps the control usable.
            if (scheduled && !IsDisposed && _session?.IsDisposed != true
                && _animationGeneration.IsCurrent(generation))
            {
                _animationUse.Enabled = true;
            }
        }
    }

    // Cancels the current animation load without disposing its source; that operation's finally
    // owns the exactly-once dispose.
    private void CancelAnimation()
    {
        CancellationTokenSource? cancel = _animationCancel;
        _animationCancel = null;
        cancel?.Cancel();
    }

    private bool CanPublishAnimation(int generation, CancellationToken token) =>
        !IsDisposed
        && _session?.IsDisposed != true
        && _animationGeneration.IsCurrent(generation)
        && !token.IsCancellationRequested;

    private AnimationLoad LoadClip(
        ulong hash,
        CancellationToken cancellationToken,
        bool runTestHook,
        bool boundWorker)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (boundWorker)
        {
            _animationWorkers.Wait(cancellationToken);
        }

        try
        {
            AssetEntry entry = PoseScene.ResolveAnimation(_assets, _animationEntry, hash);
            cancellationToken.ThrowIfCancellationRequested();
            if (runTestHook)
            {
                _beforeAnimationLoadForTest?.Invoke(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }

            AnimationBody body = AnimationBodyReader.Read(entry, cancellationToken);
            AnimationClipReadResult result = _readClip(body.Data, body.Body, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new AnimationLoad(result.Clip, result.Kind, result.Message);
        }
        finally
        {
            if (boundWorker)
            {
                _animationWorkers.Release();
            }
        }
    }

    private bool BindAnimation(AnimationClip clip)
    {
        if (_skeleton is null)
        {
            return false;
        }

        _binding = AnimationClipBinding.Create(clip, _skeleton);
        _experimental = clip.IsExperimental;
        _verified = clip.IsVerified;
        _partial = clip.IsPartial;
        _sampleTracks = new Quaternion?[_binding.BoneCount];
        _animationDuration = clip.Duration;
        _clock.Stop();
        _frame = 0;
        if (!TryApplyAnimation())
        {
            return false;
        }

        if (clip.FrameCount <= 1)
        {
            _animating = false;
            _timer.Stop();
            _clock.Stop();
            _animationPlay.Text = "Play";
        }
        else if (_animating)
        {
            _clock.Start(0);
        }

        _animationPlay.Enabled = clip.FrameCount > 1;
        return true;
    }

    private bool TryApplyAnimation()
    {
        if (_deformer is null || _binding is null)
        {
            return false;
        }

        _frame = Math.Clamp(_frame, 0, _binding.FrameCount - 1);
        SkinPoseBuffer pose;
        try
        {
            _sampleTracks ??= new Quaternion?[_binding.BoneCount];
            _binding.SampleTracksInto(_sampleTracks, _frame);
            _poseBuffer ??= _deformer.CreatePoseBuffer();
            _deformer.DeformAbsoluteTracksInto(_poseBuffer, _sampleTracks);
            pose = _poseBuffer;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            // A pose rejection is data, not a programming error. Drop the
            // binding, stop playback, and return to the bind pose.
            ClearAnimation();
            _status.Text = ex.Message;
            _view.SetMesh(_deformer.Deform(null));
            return false;
        }

        _view.SetPositions(pose.Positions);
        _frameLabel.Text = $"frame {_frame}/{_binding.FrameCount - 1}";
        _status.Text =
            $"{_deformer.Parts.Count:N0} parts | {_deformer.Bones.Count:N0} bones | " +
            $"{_binding.MappedBones:N0} animated | frame {_frame} of " +
            $"{_binding.FrameCount - 1} | " +
            AnimationText.PlaybackStatus(_experimental, _verified, _partial);
        return true;
    }

    private void AdvanceFrame()
    {
        if (!_animating || _binding is null)
        {
            return;
        }

        int frame = AnimationPlaybackClock.FrameAt(
            _clock.ElapsedSeconds, _binding.FrameCount, _binding.KeyCount, _animationDuration,
            _binding.KeyRate, _binding.HasVerifiedTiming);
        if (frame == _frame)
        {
            return;
        }

        _frame = frame;
        TryApplyAnimation();
    }

    private void TogglePlay()
    {
        if (_binding is null)
        {
            return;
        }

        _animating = !_animating;
        _animationPlay.Text = _animating ? "Stop" : "Play";
        if (_animating)
        {
            if (_frame >= _binding.FrameCount - 1)
            {
                _frame = 0;
                if (!TryApplyAnimation())
                {
                    return;
                }
            }

            _clock.Start(AnimationPlaybackClock.OffsetForFrame(
                _frame, _binding.FrameCount, _binding.KeyCount, _animationDuration,
                _binding.KeyRate, _binding.HasVerifiedTiming));
            _timer.Start();
        }
        else
        {
            _clock.Stop();
            _timer.Stop();
        }
    }

    private void ClearAnimation()
    {
        _animating = false;
        _timer.Stop();
        _clock.Stop();
        _animationDuration = 0;
        _experimental = false;
        _verified = false;
        _partial = false;
        _animationPlay.Text = "Play";
        _animationPlay.Enabled = false;
        _binding = null;
        _sampleTracks = null;
        _frame = 0;
        _frameLabel.Text = "frame -";
    }

    private void ShowAnimationFailure(AnimationClipReadKind kind, string message)
    {
        if (IsDisposed)
        {
            return;
        }

        ClearAnimation();
        if (_deformer is not null)
        {
            _view.SetMesh(_deformer.Deform(null));
        }

        _status.Text = AnimationText.ClipFailureText(kind, message, frameClip: true);
    }

    private void ShowTechnicalFailure(string message)
    {
        if (IsDisposed)
        {
            return;
        }

        ClearAnimation();
        if (_deformer is not null)
        {
            _view.SetMesh(_deformer.Deform(null));
        }

        _status.Text = message;
    }

    internal bool AnimationForShot(ulong hash, int frame)
    {
        // Standalone screenshot mode passes no session. A session-bound shot fails closed
        // once the session is disposed instead of reading files for a closed game.
        if (IsDisposed || _session?.IsDisposed == true || _skeleton is null || _deformer is null)
        {
            return false;
        }

        // The screenshot path is synchronous and authoritative over a pending async use.
        _animationGeneration.Begin();
        CancelAnimation();
        _animationUse.Enabled = true;

        try
        {
            // The screenshot path is synchronous and user-initiated. It is deliberately not
            // cancellable and bypasses the async worker gate instead of blocking the UI thread
            // behind a non-cooperative async read.
            AnimationLoad load = LoadClip(
                hash, CancellationToken.None, runTestHook: false, boundWorker: false);
            if (!load.IsDecoded)
            {
                ShowAnimationFailure(load.Kind, load.Message);
                return false;
            }

            if (load.Clip is not { } clip
                || !BindAnimation(clip)
                || _binding is null)
            {
                return false;
            }

            _frame = Math.Clamp(frame, 0, _binding.FrameCount - 1);
            if (_animating)
            {
                _clock.Start(AnimationPlaybackClock.OffsetForFrame(
                    _frame, _binding.FrameCount, _binding.KeyCount, _animationDuration,
                    _binding.KeyRate, _binding.HasVerifiedTiming));
            }

            return TryApplyAnimation();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException or AmbiguousBodyException)
        {
            ShowTechnicalFailure(ex.Message);
            return false;
        }
    }

    private static bool TryHash(string text, out ulong hash) =>
        ulong.TryParse(
            text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text,
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out hash);

    private static Label AngleLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = Theme.Muted,
        Margin = new Padding(0, 7, 2, 3),
    };

    private void ConfigureBones()
    {
        _bones.Dock = DockStyle.Fill;
        _bones.BackgroundColor = Theme.Background;
        _bones.GridColor = Theme.Border;
        _bones.BorderStyle = BorderStyle.None;
        _bones.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _bones.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        _bones.EnableHeadersVisualStyles = false;
        _bones.ColumnHeadersHeight = 22;
        _bones.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _bones.RowHeadersVisible = false;
        _bones.AllowUserToAddRows = false;
        _bones.AllowUserToDeleteRows = false;
        _bones.AllowUserToResizeRows = false;
        _bones.ReadOnly = true;
        _bones.MultiSelect = false;
        _bones.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _bones.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _bones.RowTemplate.Height = 20;
        _bones.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.GridHeader,
            ForeColor = Theme.Text,
            SelectionBackColor = Theme.GridHeader,
            SelectionForeColor = Theme.Text,
            Font = BrowserVisual.GridHeader,
            Padding = new Padding(4, 0, 4, 0),
            Alignment = DataGridViewContentAlignment.MiddleLeft,
        };
        _bones.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Background,
            ForeColor = Theme.Text,
            SelectionBackColor = Theme.Selection,
            SelectionForeColor = Color.White,
            Padding = new Padding(4, 0, 4, 0),
        };
        _bones.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.GridAlt,
            ForeColor = Theme.Text,
            SelectionBackColor = Theme.Selection,
            SelectionForeColor = Color.White,
        };

        DataGridViewTextBoxColumn name = new()
        {
            HeaderText = "Bone",
            Width = 160,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            Tag = 160,
            DefaultCellStyle = new DataGridViewCellStyle { Font = BrowserVisual.MonoSmall },
        };
        DataGridViewTextBoxColumn index = new()
        {
            HeaderText = "Index",
            Width = 50,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            Tag = 50,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                Alignment = DataGridViewContentAlignment.MiddleRight,
            },
        };
        DataGridViewTextBoxColumn parent = new()
        {
            HeaderText = "Parent",
            Width = 60,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            Tag = 60,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                Alignment = DataGridViewContentAlignment.MiddleRight,
            },
        };
        _bones.Columns.Add(name);
        _bones.Columns.Add(index);
        _bones.Columns.Add(parent);
        _bones.CurrentCellChanged += (_, _) => SelectBone(_bones.CurrentCell?.RowIndex ?? -1);
    }

    private PoseLoad LoadPose(CancellationToken cancellationToken)
    {
        _beforePoseLoadForTest?.Invoke();
        MeshBodyResolver? meshBodies = _session is { } session
            && ReferenceEquals(session.Assets, _assets)
            ? session.MeshBodies
            : null;
        PoseScene scene = PoseScene.Load(
            _profile,
            _assets,
            _skin,
            _skeletonRoot,
            cancellationToken,
            meshBodies: meshBodies);
        return new PoseLoad(
            scene.Deformer, scene.Skeleton, scene.BindPose, scene.Diagnostics);
    }

    private void FillBones()
    {
        if (_deformer is null || _skeleton is null)
        {
            return;
        }

        _bones.Rows.Clear();
        _boneRows.Clear();
        foreach (SkinPaletteBone bone in _deformer.Bones)
        {
            int parent = _skeleton.Bones[bone.SkeletonBone].ParentIndex;
            int row = _bones.Rows.Add(
                $"0x{bone.NameHash:X16}",
                bone.SkeletonBone.ToString(CultureInfo.InvariantCulture),
                parent.ToString(CultureInfo.InvariantCulture));
            _bones.Rows[row].Tag = bone.SkeletonBone;
            _boneRows[bone.NameHash] = row;
        }

        if (_bones.Rows.Count > 0)
        {
            _bones.CurrentCell = _bones.Rows[0].Cells[0];
            _bones.Rows[0].Selected = true;
            SelectBone(0);
        }
    }

    private void SelectBone(int row)
    {
        if (row < 0 || row >= _bones.Rows.Count || _bones.Rows[row].Tag is not int bone)
        {
            return;
        }

        _selectedBone = bone;
        (float x, float y, float z) = _angles.GetValueOrDefault(bone);
        _suppress = true;
        try
        {
            _x.Value = (decimal)x;
            _y.Value = (decimal)y;
            _z.Value = (decimal)z;
        }
        finally
        {
            _suppress = false;
        }
    }

    private void ApplyAngles()
    {
        if (_suppress || _deformer is null || _selectedBone < 0)
        {
            return;
        }

        (float x, float y, float z) = ((float)_x.Value, (float)_y.Value, (float)_z.Value);
        if (x == 0 && y == 0 && z == 0)
        {
            _angles.Remove(_selectedBone);
        }
        else
        {
            _angles[_selectedBone] = (x, y, z);
        }

        ApplyPose();
    }

    private void ApplyPose()
    {
        if (_deformer is null)
        {
            return;
        }

        if (_binding is not null)
        {
            TryApplyAnimation();
            return;
        }

        Dictionary<int, Quaternion> rotations = new();
        foreach ((int bone, (float x, float y, float z)) in _angles)
        {
            if (x == 0 && y == 0 && z == 0)
            {
                continue;
            }

            rotations[bone] = Quaternion.CreateFromYawPitchRoll(
                y * MathF.PI / 180f,
                x * MathF.PI / 180f,
                z * MathF.PI / 180f);
        }

        MeshGeometry mesh;
        try
        {
            mesh = _deformer.Deform(rotations);
        }
        catch (InvalidDataException ex)
        {
            // A pose rejection is data, not a programming error. Keep the
            // current view and let the user adjust the angles and retry.
            _status.Text = ex.Message;
            return;
        }

        _view.SetPositions(mesh.Positions);
        _status.Text = rotations.Count == 0
            ? $"{_deformer.Parts.Count:N0} parts | {_deformer.Bones.Count:N0} bones | bind pose"
            : $"{_deformer.Parts.Count:N0} parts | {_deformer.Bones.Count:N0} bones | {rotations.Count:N0} posed";
    }

    private void ResetPose()
    {
        _angles.Clear();
        ClearAnimation();
        _suppress = true;
        try
        {
            _x.Value = 0;
            _y.Value = 0;
            _z.Value = 0;
        }
        finally
        {
            _suppress = false;
        }

        ApplyPose();
    }

    private sealed record AnimationLoad(
        AnimationClip? Clip,
        AnimationClipReadKind Kind,
        string Message)
    {
        public bool IsDecoded => Kind == AnimationClipReadKind.Decoded;
    }

    private sealed record PoseLoad(
        SkinDeformer Deformer,
        SkeletonData Skeleton,
        MeshGeometry Bind,
        IReadOnlyList<string> Diagnostics);
}
