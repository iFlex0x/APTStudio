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

internal sealed class AnimationPlayback : IDisposable
{
    public const int TimerIntervalMilliseconds = 33;

    // Animated deformation is not supported: playback stays inert even if a disabled
    // control or a programmatic caller tries to start it.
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
