// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Monotonic elapsed-time driver shared by the animation playback surfaces.
/// Counted-layout clips use the verified 30/60 Hz key grid: frame f is at
/// f / KeyRate, and the clip wraps after the final key. Legacy inferred clips
/// keep the old nominal duration mapping. The runtime interpolates between
/// keys; this preview selects a discrete key and does not claim interpolation.
/// </summary>
internal sealed class AnimationPlaybackClock
{
    /// <summary>Measured fallback key rate for legacy clips with no usable duration.</summary>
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

    public static double OffsetForFrame(
        int frame, int frameCount, double durationSeconds) =>
        OffsetForFrame(frame, frameCount, frameCount, durationSeconds);

    /// <summary>
    /// Maps a decoded frame to its nominal key position on the declared span.
    /// The final declared key maps to <paramref name="durationSeconds"/>;
    /// decoded frames beyond <paramref name="frameCount"/> are clamped to the
    /// last decoded frame, so the assumed tail is held rather than compressed.
    /// </summary>
    public static double OffsetForFrame(
        int frame, int frameCount, int keyCount, double durationSeconds)
    {
        if (frameCount <= 1)
        {
            return 0;
        }

        int keys = keyCount > 1 ? keyCount : frameCount;
        double duration = EffectiveDuration(keys, durationSeconds);
        int at = Math.Clamp(frame, 0, frameCount - 1);
        return at * duration / (keys - 1);
    }

    /// <summary>
    /// Maps a decoded frame on the verified key grid. Used for counted-layout
    /// clips; <paramref name="durationSeconds"/> is not consulted.
    /// </summary>
    public static double OffsetForFrame(
        int frame, int frameCount, int keyCount, double durationSeconds,
        int keyRate, bool verifiedTiming)
    {
        if (!verifiedTiming || keyRate <= 0)
        {
            return OffsetForFrame(frame, frameCount, keyCount, durationSeconds);
        }

        if (frameCount <= 1)
        {
            return 0;
        }

        int at = Math.Clamp(frame, 0, frameCount - 1);
        return at / (double)keyRate;
    }

    /// <summary>
    /// Samples a frame on the verified key grid using an explicit discrete
    /// preview endpoint policy: each key occupies one 1/keyRate interval, so the
    /// final key is held for a full interval before the loop wraps. This is a
    /// preview hold, not native interpolation; native key times remain f/keyRate.
    /// </summary>
    public static int FrameAt(
        double elapsedSeconds, int frameCount, int keyCount, double durationSeconds,
        int keyRate, bool verifiedTiming)
    {
        if (!verifiedTiming || keyRate <= 0)
        {
            return FrameAt(elapsedSeconds, frameCount, keyCount, durationSeconds);
        }

        if (frameCount <= 1)
        {
            return 0;
        }

        int keys = keyCount > 1 ? keyCount : frameCount;
        double span = keys / (double)keyRate;
        if (!(span > 0))
        {
            return 0;
        }

        double position = elapsedSeconds % span;
        if (position < 0)
        {
            position += span;
        }

        int key = (int)Math.Floor(position * keyRate + 1e-6);
        return Math.Clamp(key, 0, frameCount - 1);
    }

    /// <summary>
    /// Samples a frame index from the monotonic elapsed position. An elapsed
    /// position at or beyond the declared duration wraps to the first frame.
    /// </summary>
    public static int FrameAt(
        double elapsedSeconds, int frameCount, double durationSeconds) =>
        FrameAt(elapsedSeconds, frameCount, frameCount, durationSeconds);

    /// <summary>
    /// Samples a frame index from the monotonic elapsed position using the
    /// declared key grid. A position inside the unverified tail clamps to the
    /// last decoded frame; the duration boundary wraps to frame 0.
    /// </summary>
    public static int FrameAt(
        double elapsedSeconds, int frameCount, int keyCount, double durationSeconds)
    {
        if (frameCount <= 1)
        {
            return 0;
        }

        int keys = keyCount > 1 ? keyCount : frameCount;
        double duration = EffectiveDuration(keys, durationSeconds);
        if (duration <= 0)
        {
            return 0;
        }

        double position = elapsedSeconds % duration;
        if (position < 0)
        {
            position += duration;
        }

        double scaled = position / duration * (keys - 1);
        // Playback chooses the nearest decoded key. The runtime sampler itself
        // interpolates between the floor key and its successor; this preview does
        // not yet interpolate, so nearest-key selection is the explicit policy.
        int key = (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
        return Math.Clamp(key, 0, frameCount - 1);
    }

    private static double EffectiveDuration(int keyCount, double durationSeconds)
    {
        if (double.IsFinite(durationSeconds) && durationSeconds > 0)
        {
            return durationSeconds;
        }

        // Only an unusable footer duration falls back to the measured key grid.
        return keyCount > 1 ? (keyCount - 1) / MeasuredKeyRate : 0;
    }
}
