// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class AnimationPlaybackClockTests
{
    [Fact]
    public void FrameAtUsesDeclaredDurationForEqualFrameCounts()
    {
        Assert.Equal(15, AnimationPlaybackClock.FrameAt(0.5, 30, 1.0));
        Assert.Equal(7, AnimationPlaybackClock.FrameAt(0.5, 30, 2.0));
    }

    [Fact]
    public void DelayedTickJumpsToTheElapsedFrameInsteadOfOneStep()
    {
        long now = 1000;
        AnimationPlaybackClock clock = new(() => now);
        clock.Start(0);
        now += 500;

        Assert.Equal(
            15,
            AnimationPlaybackClock.FrameAt(clock.ElapsedSeconds, 60, 2.0));
    }

    [Fact]
    public void EndBoundaryWrapsAndLoopUsesDeclaredDuration()
    {
        Assert.Equal(0, AnimationPlaybackClock.FrameAt(1.0, 30, 1.0));
        Assert.Equal(15, AnimationPlaybackClock.FrameAt(1.5, 30, 1.0));
    }

    [Fact]
    public void StopResetsElapsedAndRestartUsesTheSuppliedOffset()
    {
        long now = 0;
        AnimationPlaybackClock clock = new(() => now);
        clock.Start(0);
        now = 250;
        Assert.Equal(0.25, clock.ElapsedSeconds, 6);

        clock.Stop();
        now = 10_250;
        Assert.Equal(0, clock.ElapsedSeconds, 6);

        clock.Start(0.25);
        now = 10_500;
        Assert.Equal(0.5, clock.ElapsedSeconds, 6);
    }

    [Fact]
    public void NegativeAndVeryLargeElapsedStayInRange()
    {
        Assert.Equal(
            28,
            AnimationPlaybackClock.FrameAt(-1.0 / 30, 30, 1.0));
        Assert.Equal(
            15,
            AnimationPlaybackClock.FrameAt(1_000_000.5, 30, 1.0));
    }

    [Fact]
    public void SingleFrameStaysAtZero()
    {
        Assert.Equal(0, AnimationPlaybackClock.FrameAt(123, 1, 1.0));
        Assert.Equal(0, AnimationPlaybackClock.OffsetForFrame(5, 1, 1.0));
    }

    [Fact]
    public void TwoFrameClipHitsBothEndpoints()
    {
        Assert.Equal(0, AnimationPlaybackClock.FrameAt(0, 2, 1.0));
        Assert.Equal(0, AnimationPlaybackClock.FrameAt(0.49, 2, 1.0));
        Assert.Equal(1, AnimationPlaybackClock.FrameAt(0.5, 2, 1.0));
        Assert.Equal(1, AnimationPlaybackClock.FrameAt(0.99, 2, 1.0));
        Assert.Equal(0, AnimationPlaybackClock.FrameAt(1.0, 2, 1.0));
    }

    [Fact]
    public void LastFrameSamplesJustBeforeDuration()
    {
        Assert.Equal(29, AnimationPlaybackClock.FrameAt(1.0 - 1e-9, 30, 1.0));
        Assert.Equal(1.0, AnimationPlaybackClock.OffsetForFrame(29, 30, 1.0));
    }

    [Fact]
    public void UnknownDurationUsesTheMeasuredNominalKeyGrid()
    {
        Assert.Equal(15, AnimationPlaybackClock.FrameAt(0.5, 31, 0));
        Assert.Equal(15, AnimationPlaybackClock.FrameAt(0.5, 31, float.NaN));
        Assert.Equal(15, AnimationPlaybackClock.FrameAt(0.5, 31, -1));
        Assert.Equal(
            15,
            AnimationPlaybackClock.FrameAt(0.5, 31, double.PositiveInfinity));
    }

    [Fact]
    public void StartTwiceRestartsElapsedAndNegativeOffsetClampsToZero()
    {
        long now = 0;
        AnimationPlaybackClock clock = new(() => now);
        clock.Start(0);
        now = 100;
        clock.Start(0.5);
        now = 200;
        Assert.Equal(0.6, clock.ElapsedSeconds, 6);

        clock.Start(-5);
        Assert.Equal(0, clock.ElapsedSeconds, 6);
    }

    [Fact]
    public void OffsetForFrameRoundTripsInteriorFrames()
    {
        for (int frame = 0; frame < 29; frame++)
        {
            double offset = AnimationPlaybackClock.OffsetForFrame(frame, 30, 1.0);
            Assert.Equal(frame, AnimationPlaybackClock.FrameAt(offset, 30, 1.0));
        }
    }
}
