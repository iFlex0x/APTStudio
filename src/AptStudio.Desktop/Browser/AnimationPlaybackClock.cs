// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Monotonic elapsed-time driver shared by the animation playback surfaces.
/// The first decoded frame sits at 0 and the last sits at the clip's declared
/// duration, so a delayed UI tick samples the elapsed position instead of
/// stepping one frame. The 30 Hz key grid is a measured fallback, not a format
/// invariant: an earlier 382-clip sample matched <c>(keyCount - 1) / 30</c>
/// within 1.2e-4; a later 400-body sample (375 keyed packed clips) matched
/// 374/375 and found an 81-key clip whose declared duration was half that
/// span. The declared footer duration is authoritative. Decoded frame counts
/// can be smaller than the key count when
/// the reader drops group bases, so the per-frame key mapping for multi-group
/// clips remains unverified and this is nominal playback.
/// </summary>
internal sealed class AnimationPlaybackClock
{
    /// <summary>Measured key timebase used only when the footer duration is unusable.</summary>
    public const double MeasuredKeyRate = 30.0;

    private readonly Func<long> _timestampMilliseconds;
    private long _startedAt;
    private double _offsetSeconds;
    private bool _running;

    public AnimationPlaybackClock(Func<long>? timestampMilliseconds = null)
    {
        _timestampMilliseconds = timestampMilliseconds
            ?? (() => Environment.TickCount64);
    }

    public double ElapsedSeconds => _running
        ? _offsetSeconds
            + Math.Max(0, _timestampMilliseconds() - _startedAt) / 1000.0
        : _offsetSeconds;

    public void Start(double offsetSeconds)
    {
        _offsetSeconds = Math.Max(0, offsetSeconds);
        _startedAt = _timestampMilliseconds();
        _running = true;
    }

    public void Stop()
    {
        _running = false;
        _offsetSeconds = 0;
    }

    /// <summary>
    /// Maps a frame to its nominal offset on the declared span. The final frame
    /// maps to the declared duration; callers restart at frame 0 at the end.
    /// </summary>
    public static double OffsetForFrame(
        int frame, int frameCount, double durationSeconds)
    {
        if (frameCount <= 1)
        {
            return 0;
        }

        double duration = EffectiveDuration(frameCount, durationSeconds);
        int at = Math.Clamp(frame, 0, frameCount - 1);
        return at * duration / (frameCount - 1);
    }

    /// <summary>
    /// Samples a frame index from the monotonic elapsed position. An elapsed
    /// position at or beyond the duration wraps to the first frame.
    /// </summary>
    public static int FrameAt(
        double elapsedSeconds, int frameCount, double durationSeconds)
    {
        if (frameCount <= 1)
        {
            return 0;
        }

        double duration = EffectiveDuration(frameCount, durationSeconds);
        if (duration <= 0)
        {
            return 0;
        }

        double position = elapsedSeconds % duration;
        if (position < 0)
        {
            position += duration;
        }

        double scaled = position / duration * (frameCount - 1);
        return Math.Clamp(
            (int)Math.Round(scaled, MidpointRounding.AwayFromZero),
            0,
            frameCount - 1);
    }

    private static double EffectiveDuration(int frameCount, double durationSeconds)
    {
        if (double.IsFinite(durationSeconds) && durationSeconds > 0)
        {
            return durationSeconds;
        }

        // Only an unusable footer duration falls back to the measured key grid.
        return frameCount > 1 ? (frameCount - 1) / MeasuredKeyRate : 0;
    }
}
