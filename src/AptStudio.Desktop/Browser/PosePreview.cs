// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skins;

namespace AptStudio.Desktop.Browser;

internal sealed class PosePreview : Panel
{
    private readonly MeshView _view = new();
    private readonly LoadGeneration _generation = new();
    private readonly Action<CancellationToken>? _beforeLoadForTest;
    private readonly Action? _afterLoadForTest;
    // Bounds the pose load to one worker; a superseded load exits while waiting
    // on its canceled token instead of stacking scene, skin and skeleton reads.
    // Never disposed: no AvailableWaitHandle is used, and disposing during a
    // canceled waiter's unwind would replace cancellation with ObjectDisposedException.
    private readonly SemaphoreSlim _workerGate = new(1, 1);
    private int _activeWorkers;
    private int _waitingWorkers;
    private PoseScene? _scene;
    private AnimationClipBinding? _binding;
    private CancellationTokenSource? _loadCancel;
    private IReadOnlyList<string> _diagnostics = Array.Empty<string>();
    private int _frame;
    private bool _applied;

    public PosePreview()
        : this(null)
    {
    }

    internal PosePreview(
        Action<CancellationToken>? beforeLoadForTest,
        Action? afterLoadForTest = null)
    {
        _beforeLoadForTest = beforeLoadForTest;
        _afterLoadForTest = afterLoadForTest;
        BackColor = Theme.Background;
        _view.Dock = DockStyle.Fill;
        Controls.Add(_view);
        ShowMessage("Select an animation clip.", false);
    }

    public bool HasPose => _scene is not null && _binding is not null;

    public bool IsExperimental => _binding?.IsExperimental ?? false;

    public bool IsVerified => _binding?.IsVerified ?? false;

    public bool IsPartial => _binding?.IsPartial ?? false;

    public bool HasVerifiedTiming => _binding?.HasVerifiedTiming ?? false;

    public int KeyRate => _binding?.KeyRate ?? 30;

    public bool IsApplied => _applied;

    public int Frame => _frame;

    public int FrameCount => _binding?.FrameCount ?? 0;

    public int KeyCount => _binding?.KeyCount ?? 0;

    public int MissingTailFrames => _binding?.MissingTailFrames ?? 0;

    /// <summary>
    /// Non-fatal occurrence-resolution notices for the loaded pose, such as a
    /// same-hash fallback to the only decodable body. Empty after a clean load.
    /// </summary>
    public IReadOnlyList<string> Diagnostics => _diagnostics;

    public void ShowMessage(string text, bool error) =>
        _view.ShowMessage(text, error);

    public void Clear()
    {
        _generation.Begin();
        _loadCancel?.Cancel();
        _loadCancel = null;
        _scene = null;
        _binding = null;
        _diagnostics = Array.Empty<string>();
        _frame = 0;
        _applied = false;
    }

    internal (int Active, int Waiting, int GateCount) WorkerStateForTest =>
        (Volatile.Read(ref _activeWorkers),
            Volatile.Read(ref _waitingWorkers),
            _workerGate.CurrentCount);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _generation.Begin();
            _loadCancel?.Cancel();
            _loadCancel = null;
        }

        base.Dispose(disposing);
    }

    public Task<bool> LoadAsync(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry skin,
        ulong skeletonRoot,
        AssetEntry animation,
        CancellationToken cancellationToken,
        int frame = 0,
        bool applied = false) =>
        LoadAsync(
            profile,
            assets,
            skin,
            skeletonRoot,
            animation,
            cancellationToken,
            frame,
            applied,
            skeletonOccurrence: null);

    public Task<bool> LoadAsync(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry skin,
        ulong skeletonRoot,
        AssetEntry animation,
        CancellationToken cancellationToken,
        int frame,
        bool applied,
        AnimationSkeletonOccurrence? skeletonOccurrence,
        MeshBodyResolver? meshBodies = null) =>
        LoadAsync(
            profile,
            assets,
            skin,
            skeletonRoot,
            token => ReadClip(animation, token),
            cancellationToken,
            frame,
            applied,
            skeletonOccurrence,
            meshBodies);

    public Task<bool> LoadAsync(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry skin,
        ulong skeletonRoot,
        AnimationClip clip,
        CancellationToken cancellationToken,
        int frame = 0,
        bool applied = false)
    {
        ArgumentNullException.ThrowIfNull(clip);
        return LoadAsync(
            profile,
            assets,
            skin,
            skeletonRoot,
            clip,
            cancellationToken,
            frame,
            applied,
            skeletonOccurrence: null);
    }

    public Task<bool> LoadAsync(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry skin,
        ulong skeletonRoot,
        AnimationClip clip,
        CancellationToken cancellationToken,
        int frame,
        bool applied,
        AnimationSkeletonOccurrence? skeletonOccurrence,
        MeshBodyResolver? meshBodies = null)
    {
        ArgumentNullException.ThrowIfNull(clip);
        return LoadAsync(
            profile,
            assets,
            skin,
            skeletonRoot,
            _ => clip,
            cancellationToken,
            frame,
            applied,
            skeletonOccurrence,
            meshBodies);
    }

    private async Task<bool> LoadAsync(
        GameProfile profile,
        IReadOnlyList<AssetEntry> assets,
        AssetEntry skin,
        ulong skeletonRoot,
        Func<CancellationToken, AnimationClip> readClip,
        CancellationToken cancellationToken,
        int frame,
        bool applied,
        AnimationSkeletonOccurrence? skeletonOccurrence,
        MeshBodyResolver? meshBodies)
    {
        if (IsDisposed)
        {
            return false;
        }

        CancellationTokenSource cancel =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationTokenSource? previous = _loadCancel;
        _loadCancel = cancel;
        previous?.Cancel();
        int token = _generation.Begin();
        CancellationToken loadToken = cancel.Token;
        _scene = null;
        _binding = null;
        _diagnostics = Array.Empty<string>();
        _frame = 0;
        _applied = false;
        ShowMessage("Loading clip...", false);
        try
        {
            (PoseScene Scene, AnimationClip Clip) result = await Task.Run(() =>
            {
                Interlocked.Increment(ref _waitingWorkers);
                try
                {
                    _workerGate.Wait(loadToken);
                }
                finally
                {
                    Interlocked.Decrement(ref _waitingWorkers);
                }

                Interlocked.Increment(ref _activeWorkers);
                try
                {
                    _beforeLoadForTest?.Invoke(loadToken);
                    PoseScene scene = PoseScene.Load(
                        profile,
                        assets,
                        skin,
                        skeletonRoot,
                        loadToken,
                        skeletonOccurrence,
                        meshBodies);
                    loadToken.ThrowIfCancellationRequested();
                    AnimationClip clip = readClip(loadToken);
                    scene.BindAnimation(clip);

                    // Deform only when the caller explicitly asks for a frame. The
                    // ordinary UI requests the bind pose, so its metadata load does not
                    // evaluate the unverified skinned pose at all.
                    if (applied)
                    {
                        loadToken.ThrowIfCancellationRequested();
                        scene.DeformPose(0);
                    }

                    _afterLoadForTest?.Invoke();
                    return (scene, clip);
                }
                finally
                {
                    Interlocked.Decrement(ref _activeWorkers);
                    _workerGate.Release();
                }
            }, loadToken);

            if (IsDisposed || loadToken.IsCancellationRequested
                || !_generation.IsCurrent(token))
            {
                return false;
            }

            _scene = result.Scene;
            _binding = _scene.Binding;
            _diagnostics = result.Scene.Diagnostics;
            _view.SetMesh(_scene.BindPose);
            _frame = 0;
            _applied = false;
            if (applied && !SetFrame(frame))
            {
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException
            or IOException or UnauthorizedAccessException or AmbiguousBodyException)
        {
            if (!IsDisposed && !loadToken.IsCancellationRequested
                && _generation.IsCurrent(token))
            {
                ShowMessage(ex.Message, true);
            }

            return false;
        }
        finally
        {
            if (ReferenceEquals(_loadCancel, cancel))
            {
                _loadCancel = null;
            }

            cancel.Dispose();
        }
    }

    private static AnimationClip ReadClip(
        AssetEntry animation,
        CancellationToken cancellationToken)
    {
        AnimationBody body = AnimationBodyReader.Read(animation, cancellationToken);
        return AnimationClipReader.Read(body.Data, body.Body, cancellationToken);
    }

    public bool SetFrame(int frame)
    {
        if (_scene is null || _binding is null)
        {
            return false;
        }

        int at = Math.Clamp(frame, 0, Math.Max(0, _binding.FrameCount - 1));
        SkinPoseBuffer pose;
        try
        {
            pose = _scene.DeformPose(at);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            // A pose rejection is data, not a programming error. Drop the
            // binding so no caller can keep replaying the rejected clip.
            _binding = null;
            _frame = 0;
            _applied = false;
            _view.ShowMessage($"Cannot preview this pose: {ex.Message}", true);
            return false;
        }

        _frame = at;
        _applied = true;
        _view.SetPositions(pose.Positions);
        return true;
    }

    public void ShowBind()
    {
        if (_scene is null)
        {
            return;
        }

        _frame = 0;
        _applied = false;
        _view.SetMesh(_scene.BindPose);
    }

    public void SetWireframe(bool wireframe) => _view.SetWireframe(wireframe);

    public void Fit() => _view.Fit();

    public void Reset()
    {
        if (_scene is null)
        {
            return;
        }

        _view.SetMesh(_scene.BindPose);
        _frame = 0;
        _applied = false;
    }
}
