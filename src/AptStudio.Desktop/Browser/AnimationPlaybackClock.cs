// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Browser;

internal sealed class AnimationPlaybackClock
{
    public const double DefaultKeyRate = 30.0;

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

    public static int FrameAt(
        double elapsedSeconds, int frameCount, double durationSeconds) =>
        FrameAt(elapsedSeconds, frameCount, frameCount, durationSeconds);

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
        // Playback picks the nearest decoded key; this preview does not interpolate.
        int key = (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
        return Math.Clamp(key, 0, frameCount - 1);
    }

    private static double EffectiveDuration(int keyCount, double durationSeconds)
    {
        if (double.IsFinite(durationSeconds) && durationSeconds > 0)
        {
            return durationSeconds;
        }

        // Only an unusable footer duration falls back to the default key rate.
        return keyCount > 1 ? (keyCount - 1) / DefaultKeyRate : 0;
    }
}
