// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Browser;

internal enum PlaybackToggle
{
    Ignored,
    Changed,
    Failed,
}

internal enum PlaybackStep
{
    Idle,
    Updated,
    Stopped,
}

/// <summary>
/// Playback request state shared by the animation inspector and its large preview.
/// It owns the monotonic clock, the 33 ms UI timer, and the play/seek/stop decisions;
/// <see cref="PosePreview"/> owns the displayed frame and the host keeps the buttons,
/// labels and enabled state. Duration stays a callback because the inspector falls
/// back to decoded metadata before the clip is bound.
/// </summary>
internal sealed class AnimationPlayback : IDisposable
{
    public const int TimerIntervalMilliseconds = 33;

    // Pose application is unverified and still produces distorted skinned geometry.
    // Ordinary UI playback is therefore inert even if a button state or a programmatic
    // caller bypasses the disabled controls. The explicit diagnostic CLI screenshot
    // path does not use this class.
    private static readonly bool PoseApplicationEnabled = false;

    private readonly PosePreview _preview;
    private readonly Func<double> _durationSeconds;
    private readonly AnimationPlaybackClock _clock;
    private readonly System.Windows.Forms.Timer _timer = new()
    {
        Interval = TimerIntervalMilliseconds,
    };
    private bool _playing;

    public AnimationPlayback(
        PosePreview preview,
        Func<double> durationSeconds,
        Action advance,
        Func<long>? timestampMilliseconds = null)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(durationSeconds);
        ArgumentNullException.ThrowIfNull(advance);
        _preview = preview;
        _durationSeconds = durationSeconds;
        _clock = new AnimationPlaybackClock(timestampMilliseconds);
        _timer.Tick += (_, _) => advance();
    }

    public bool IsPlaying => _playing;

    /// <summary>
    /// Starts, resumes or pauses playback. Frame 0 is applied first when the
    /// preview is on the bind pose or at the last frame. <see cref="PlaybackToggle.Failed"/>
    /// means the preview rejected that frame and the caller must render its stopped state.
    /// </summary>
    public PlaybackToggle Toggle()
    {
        if (!PoseApplicationEnabled || !_preview.HasPose || _preview.FrameCount <= 1)
        {
            return PlaybackToggle.Ignored;
        }

        if (!_preview.IsApplied)
        {
            if (!_preview.SetFrame(0))
            {
                return Fail();
            }
        }

        if (_playing)
        {
            Halt();
            return PlaybackToggle.Changed;
        }

        if (_preview.Frame >= _preview.FrameCount - 1)
        {
            if (!_preview.SetFrame(0))
            {
                return Fail();
            }
        }

        _playing = true;
        _clock.Start(AnimationPlaybackClock.OffsetForFrame(
            _preview.Frame,
            _preview.FrameCount,
            _preview.KeyCount,
            _durationSeconds(),
            _preview.KeyRate,
            _preview.HasVerifiedTiming));
        _timer.Start();
        return PlaybackToggle.Changed;
    }

    /// <summary>
    /// Samples one timer tick. <see cref="PlaybackStep.Stopped"/> means the
    /// preview rejected the sampled frame and playback has been halted.
    /// </summary>
    public PlaybackStep Advance()
    {
        if (!PoseApplicationEnabled || !_playing || _preview.FrameCount <= 1)
        {
            return PlaybackStep.Idle;
        }

        int frame = AnimationPlaybackClock.FrameAt(
            _clock.ElapsedSeconds,
            _preview.FrameCount,
            _preview.KeyCount,
            _durationSeconds(),
            _preview.KeyRate,
            _preview.HasVerifiedTiming);
        if (frame == _preview.Frame)
        {
            return PlaybackStep.Updated;
        }

        if (!_preview.SetFrame(frame))
        {
            Halt();
            return PlaybackStep.Stopped;
        }

        return PlaybackStep.Updated;
    }

    /// <summary>
    /// Stops playback and applies an explicit frame. Returns false when the pose
    /// rejected the frame; the caller then renders its stopped presentation.
    /// </summary>
    public bool Seek(int frame)
    {
        if (!PoseApplicationEnabled)
        {
            return false;
        }

        Halt();
        return _preview.SetFrame(frame);
    }

    public bool Pause()
    {
        if (!_playing)
        {
            return false;
        }

        Halt();
        return true;
    }

    public void Stop() => Halt();

    public void ShowBind()
    {
        Halt();
        _preview.ShowBind();
    }

    public void Dispose()
    {
        Halt();
        _timer.Dispose();
    }

    private PlaybackToggle Fail()
    {
        Halt();
        return PlaybackToggle.Failed;
    }

    private void Halt()
    {
        _playing = false;
        _timer.Stop();
        _clock.Stop();
    }
}
