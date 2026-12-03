// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Desktop;

namespace AptStudio.Desktop.Tests;

public sealed class AudioPlayerTests
{
    private const int CompletionStopTimeoutMilliseconds = 2000;
    private const int BlockedStopTimeoutMilliseconds = 50;

    [Fact]
    public void GarbageOggIsANamedError()
    {
        using AudioPlayer player = new();
        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => player.Play(new byte[32]));
        Assert.Contains("Ogg decode failed", error.Message);
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void StopOnIdleIsSafe()
    {
        using AudioPlayer player = new();
        Assert.Equal(AudioPlayer.StopOutcome.Idle, player.Stop());
        Assert.False(player.IsPlaying);
        Assert.Equal(0, player.TrackedSessionCount);
        Assert.Empty(player.TakeDiagnostics());
        Assert.Null(player.TakeError());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void PrepareFailureFreesOnlyUnpreparedBuffers(int failingBuffer)
    {
        FakeWaveOutDevice device = new()
        {
            PrepareFailureIndex = failingBuffer,
            PrepareFailureCode = 4,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Contains("preparation failed", error.Message);
        Assert.Contains("4", error.Message);
        Assert.Equal(failingBuffer + 1, device.PrepareCalls);
        Assert.Equal(failingBuffer, device.UnprepareCalls);
        Assert.Equal(0, device.PreparedCount);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertAllFreed(allocator);
        Assert.Equal(AudioPlayer.StopOutcome.Idle, player.Stop());
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void PrepareFailurePreservesPrimaryErrorWhenCleanupThrows()
    {
        FakeWaveOutDevice device = new()
        {
            PrepareFailureIndex = 0,
            PrepareFailureCode = 4,
        };
        TrackingNativeAllocator allocator = new() { ThrowOnFree = true };
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Contains("preparation failed", error.Message);
        Assert.Contains("4", error.Message);
        Assert.Contains("cleanup failed", error.Message);
        Assert.Contains("simulated free failure", error.Message);
        InvalidOperationException inner = Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Contains("preparation failed", inner.Message);
    }

    [Fact]
    public void OpenFailureFreesAllocationsAndReportsError()
    {
        FakeWaveOutDevice device = new() { OpenFailureCode = 2 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Contains("open failed", error.Message);
        Assert.Contains("2", error.Message);
        Assert.Equal(1, device.OpenCalls);
        Assert.Equal(0, device.PrepareCalls);
        Assert.Equal(0, device.ResetCalls);
        Assert.Equal(0, device.CloseCalls);
        AssertAllFreed(allocator);
    }

    [Fact]
    public void WriteFailureIsReportedAndCleansUp()
    {
        FakeWaveOutDevice device = new() { WriteFailureCode = 5 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        string error = WaitForError(player);
        // CloseCalls counts an attempt; wait for the handle to leave the fake.
        WaitFor(() => device.LiveHandleCount == 0, "device close completion after write failure");

        Assert.Contains("write failed", error);
        Assert.Contains("5", error);
        Assert.Equal(1, device.WriteCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertAllFreed(allocator);
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void StillPlayingUnprepareRetainsBuffersAndReportsError()
    {
        FakeWaveOutDevice device = new() { UnprepareFailureCode = 33 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());

        string error = TakeError(player);
        Assert.Contains("unprepare failed", error);
        Assert.Contains("33", error);
        Assert.Contains("retained", error);
        Assert.Contains("unavailable", error);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        Assert.Equal(0, player.TrackedSessionCount);
        Assert.False(player.IsPlaying);
        player.Dispose();
        AssertOutstanding(allocator, outstanding: 4, freed: 0);
    }

    [Fact]
    public void OneOfTwoUnprepareFailuresRetainsOnlyTheFailedBuffer()
    {
        FakeWaveOutDevice device = new()
        {
            UnprepareFailureCode = 33,
            UnprepareFailureIndex = 0,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());

        Assert.Contains("unprepare failed", TakeError(player));
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        player.Dispose();
        AssertOutstanding(allocator, outstanding: 2, freed: 2);
        Assert.Equal(1, device.CompletePreparedHeaders());
    }

    [Fact]
    public void UnprepareAndCloseFailureRetainsBuffers()
    {
        FakeWaveOutDevice device = new()
        {
            UnprepareFailureCode = 33,
            CloseFailureCode = 7,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());

        string error = TakeError(player);
        Assert.Contains("unprepare failed", error);
        Assert.Contains("33", error);
        Assert.Contains("close failed", error);
        Assert.Contains("7", error);
        Assert.Contains("abandoned", error);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(1, device.LiveHandleCount);
        player.Dispose();
        AssertOutstanding(allocator, outstanding: 4, freed: 0);
        Assert.Equal(1, device.LiveHandleCount);
    }

    [Fact]
    public void LateCompletionAfterStopDoesNotUseReleasedBuffers()
    {
        FakeWaveOutDevice device = new() { UnprepareFailureCode = 33 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());
        Assert.Contains("unprepare failed", TakeError(player));

        player.Dispose();
        Assert.Equal(2, device.CompletePreparedHeaders());
        AssertOutstanding(allocator, outstanding: 4, freed: 0);
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void ResetFailureIsReported()
    {
        FakeWaveOutDevice device = new() { ResetFailureCode = 6 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());

        string error = TakeError(player);
        Assert.Contains("reset failed", error);
        Assert.Contains("6", error);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertAllFreed(allocator);
    }

    [Fact]
    public void CloseFailureIsReportedAndBuffersAreReleased()
    {
        FakeWaveOutDevice device = new() { CloseFailureCode = 7 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());

        string error = TakeError(player);
        Assert.Contains("close failed", error);
        Assert.Contains("7", error);
        Assert.Contains("abandoned", error);
        Assert.Contains("unavailable", error);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(1, device.LiveHandleCount);
        AssertAllFreed(allocator);
        player.Dispose();
        Assert.Equal(1, device.LiveHandleCount);
    }

    [Fact]
    public void StopTimeoutTransfersCleanupToWorker()
    {
        using ManualResetEventSlim unblock = new(false);
        using ManualResetEventSlim unprepareEntered = new(false);
        FakeWaveOutDevice device = new()
        {
            WriteFailureCode = 5,
            BlockUnprepare = unblock,
            UnprepareEntered = unprepareEntered,
        };
        TrackingNativeAllocator allocator = new();
        AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        try
        {
            player.Play(AudioTestData.ToneOgg);
            Assert.True(
                unprepareEntered.Wait(TimeSpan.FromSeconds(5)),
                "worker did not reach unprepare");
            Assert.Equal(1, device.WriteCalls);
            Assert.Equal(1, device.ResetCalls);

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, player.Stop());
            Assert.Contains("timed out", TakeError(player));
            Assert.Equal(1, player.TrackedSessionCount);
            Assert.Equal(0, device.CloseCalls);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);

            long generation = player.CurrentGeneration;
            InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
                () => player.Play(AudioTestData.ToneOgg));
            Assert.Contains($"session {generation}", refused.Message);
            Assert.Contains("Releasing", refused.Message);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(1, player.TrackedSessionCount);

            player.Dispose();
            Assert.Equal(0, device.CloseCalls);
            Assert.Equal(1, player.TrackedSessionCount);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);

            unblock.Set();
            WaitFor(() => device.CloseCalls == 1, "worker cleanup after stop timeout");
            WaitFor(() => player.TrackedSessionCount == 0, "retired session removal");
            Assert.Equal(2, device.UnprepareCalls);
            AssertAllFreed(allocator);
        }
        finally
        {
            unblock.Set();
            player.Dispose();
        }
    }

    [Fact]
    public void WriteAfterStopRequestIsRejected()
    {
        FakeWaveOutDevice device = new();
        TrackingNativeAllocator allocator = new();
        List<AudioPlayer.BufferSlot> slots =
        [
            AudioPlayer.BufferSlot.Allocate(allocator, 8),
            AudioPlayer.BufferSlot.Allocate(allocator, 8),
        ];
        WaveFormatEx format = new();
        Assert.Equal(0, device.Open(out IntPtr handle, ref format));

        AudioPlayer.PlaybackDevice playback = new(device, handle, slots);
        foreach (AudioPlayer.BufferSlot slot in slots)
        {
            Assert.Equal(0, playback.Prepare(slot));
        }

        playback.RequestStop();
        Assert.False(playback.TryWrite(slots[0], 4, 2, out int result));
        Assert.Equal(0, result);
        Assert.Equal(0, device.WriteCalls);

        AudioPlayer.PlaybackReleaseResult release = playback.Release();
        Assert.Empty(release.Errors);
        Assert.False(release.OwnershipUnresolved);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertAllFreed(allocator);
    }

    [Fact]
    public async Task WriteThatReturnsAfterStopIsSerializedBeforeReset()
    {
        using ManualResetEventSlim writeEntered = new(false);
        using ManualResetEventSlim releaseWrite = new(false);
        using ManualResetEventSlim stopReachedJoin = new(false);
        using ManualResetEventSlim releaseJoin = new(false);
        using ManualResetEventSlim resetEntered = new(false);
        using ManualResetEventSlim releaseReset = new(false);
        FakeWaveOutDevice device = new()
        {
            WriteEntered = writeEntered,
            ReleaseWrite = releaseWrite,
            ResetEntered = resetEntered,
            ReleaseReset = releaseReset,
        };
        TrackingNativeAllocator allocator = new();
        AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: 1500,
            beforeStopJoinForTest: () =>
            {
                stopReachedJoin.Set();
                releaseJoin.Wait();
            });
        Task<AudioPlayer.StopOutcome>? stop = null;
        Exception? bodyFailure = null;
        try
        {
            player.Play(AudioTestData.ToneOgg);
            Assert.True(writeEntered.Wait(TimeSpan.FromSeconds(5)), "first write did not start");

            stop = Task.Run(player.Stop);
            Assert.True(
                stopReachedJoin.Wait(TimeSpan.FromSeconds(5)),
                "Stop did not reach the join barrier");
            Assert.False(stop.IsCompleted);

            Assert.Equal(0, device.ResetCalls);
            Assert.Equal(0, device.UnprepareCalls);
            Assert.Equal(0, device.CloseCalls);
            Assert.Equal(1, device.LiveHandleCount);
            Assert.Equal(2, device.PreparedCount);
            Assert.Equal(1, player.TrackedSessionCount);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);
            Assert.Empty(device.WriteLengths);

            releaseWrite.Set();
            Assert.True(
                resetEntered.Wait(TimeSpan.FromSeconds(5)),
                "worker did not reach reset after the blocked write returned");
            Assert.False(stop.IsCompleted);
            Assert.Equal(1, device.WriteCalls);
            Assert.Single(device.WriteLengths);
            Assert.Equal(0, device.WritesAfterReset);
            // ResetEntered is set before the fake increments ResetCalls: this is
            // no completed reset yet, while the reset is blocked at its entry.
            Assert.Equal(0, device.ResetCalls);
            Assert.Equal(0, device.UnprepareCalls);
            Assert.Equal(0, device.CloseCalls);

            releaseReset.Set();
            WaitFor(
                () => player.TrackedSessionCount == 0 && device.LiveHandleCount == 0,
                "worker cleanup after the write/stop ordering fence");

            Assert.Equal(1, device.ResetCalls);
            Assert.Equal(2, device.UnprepareCalls);
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(0, device.WritesAfterReset);
            Assert.Equal(1, device.WriteCalls);
            Assert.Single(device.WriteLengths);
            Assert.Equal(0, device.PreparedCount);
            Assert.Equal(1, player.ReaderDisposalsForTest);
            AssertAllFreed(allocator);
            Assert.Empty(player.TakeDiagnostics());
            Assert.Null(player.TakeError());

            releaseJoin.Set();
            AudioPlayer.StopOutcome outcome = await stop.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(AudioPlayer.StopOutcome.Completed, outcome);
            Assert.Equal(1, device.WriteCalls);
            Assert.Equal(1, device.ResetCalls);
            Assert.Equal(2, device.UnprepareCalls);
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(0, device.WritesAfterReset);
            Assert.Equal(0, device.PreparedCount);
            Assert.Equal(0, device.LiveHandleCount);
            Assert.Equal(0, player.TrackedSessionCount);
            AssertAllFreed(allocator);
            Assert.Empty(player.TakeDiagnostics());
            Assert.Equal(AudioPlayer.StopOutcome.Idle, player.Stop());
        }
        catch (Exception ex)
        {
            bodyFailure = ex;
            throw;
        }
        finally
        {
            releaseJoin.Set();
            releaseWrite.Set();
            releaseReset.Set();
            if (stop is not null)
            {
                try
                {
                    await stop.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (Exception) when (bodyFailure is not null)
                {
                    // Cleanup observation only; a body failure must stay the
                    // reported failure.
                }
            }

            try
            {
                player.Dispose();
            }
            catch (Exception) when (bodyFailure is not null)
            {
                // Cleanup observation only; the body failure stays the reported one.
            }
        }
    }

    [Fact]
    public async Task BlockedWriteRefusesReplacementPlayback()
    {
        using ManualResetEventSlim writeEntered = new(false);
        using ManualResetEventSlim releaseWrite = new(false);
        FakeWaveOutDevice device = new()
        {
            WriteEntered = writeEntered,
            ReleaseWrite = releaseWrite,
        };
        TrackingNativeAllocator allocator = new();
        AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        try
        {
            player.Play(AudioTestData.ToneOgg);
            Assert.True(writeEntered.Wait(TimeSpan.FromSeconds(5)), "first write did not start");

            Task<AudioPlayer.StopOutcome> stop = Task.Run(player.Stop);
            AudioPlayer.StopOutcome outcome = await stop.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, outcome);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(0, device.ResetCalls);
            Assert.Equal(0, device.CloseCalls);

            Stopwatch repeated = Stopwatch.StartNew();
            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, player.Stop());
            repeated.Stop();
            Assert.True(
                repeated.Elapsed < TimeSpan.FromMilliseconds(400),
                $"Repeated Stop waited {repeated.ElapsedMilliseconds} ms.");

            AudioPlayer.AudioDiagnostic[] diagnostics = player.TakeDiagnostics();
            Assert.Single(diagnostics);
            Assert.Contains("timed out", diagnostics[0].Message);
            Assert.Equal(0, device.ResetCalls);
            Assert.Equal(0, device.CloseCalls);

            InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
                () => player.Play(AudioTestData.ToneOgg));
            Assert.Contains("session 1", refused.Message);
            Assert.Contains("Stopping", refused.Message);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(1, player.TrackedSessionCount);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);
        }
        finally
        {
            releaseWrite.Set();
            WaitFor(() => device.CloseCalls == 1, "worker cleanup after blocked write");
            player.Dispose();
        }
    }

    [Fact]
    public async Task BlockedUnprepareRefusesReplacementPlayback()
    {
        using ManualResetEventSlim unblock = new(false);
        using ManualResetEventSlim unprepareEntered = new(false);
        FakeWaveOutDevice device = new()
        {
            BlockUnprepare = unblock,
            UnprepareEntered = unprepareEntered,
        };
        TrackingNativeAllocator allocator = new();
        AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        try
        {
            player.Play(AudioTestData.ToneOgg);
            WaitFor(() => device.WriteCalls > 0, "first write");

            Task<AudioPlayer.StopOutcome> stop = Task.Run(player.Stop);
            Assert.True(
                unprepareEntered.Wait(TimeSpan.FromSeconds(5)),
                "worker did not reach unprepare after stop");
            AudioPlayer.StopOutcome outcome = await stop.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, outcome);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(0, device.CloseCalls);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);

            InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
                () => player.Play(AudioTestData.ToneOgg));
            Assert.Contains("Releasing", refused.Message);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(1, player.TrackedSessionCount);
        }
        finally
        {
            unblock.Set();
            WaitFor(() => device.CloseCalls == 1, "worker cleanup after blocked unprepare");
            player.Dispose();
        }
    }

    [Fact]
    public async Task CleanupPendingWorkerRecoversForNextPlayback()
    {
        using ManualResetEventSlim unblock = new(false);
        FakeWaveOutDevice device = new() { BlockUnprepare = unblock };
        TrackingNativeAllocator allocator = new();
        AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        try
        {
            player.Play(AudioTestData.ToneOgg);
            WaitFor(() => device.WriteCalls > 0, "first write");
            Assert.Equal(1, player.CurrentGeneration);

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, player.Stop());
            Assert.Equal(1, player.TrackedSessionCount);
            Assert.Throws<InvalidOperationException>(() => player.Play(AudioTestData.ToneOgg));
            Assert.Equal(1, device.OpenCalls);

            unblock.Set();
            WaitFor(
                () => device.CloseCalls == 1 && player.TrackedSessionCount == 0,
                "worker cleanup after stop timeout");
            Assert.Equal(0, allocator.OutstandingCount);
            Assert.Equal(0, device.LiveHandleCount);

            player.Play(AudioTestData.ToneOgg);
            Assert.Equal(2, player.CurrentGeneration);
            Assert.Equal(2, device.OpenCalls);
            Assert.Equal(1, device.LiveHandleCount);

            Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());
            Assert.Equal(2, device.CloseCalls);
            Assert.Equal(8, allocator.Allocations);
            Assert.Equal(8, allocator.FreeCalls);
            Assert.Equal(0, allocator.OutstandingCount);
            Assert.Equal(0, allocator.InvalidFrees);
            Assert.Equal(0, device.LiveHandleCount);
        }
        finally
        {
            unblock.Set();
            player.Dispose();
        }
    }

    [Fact]
    public void BlockedResetDoesNotBlockStopAndRecovers()
    {
        using ManualResetEventSlim resetEntered = new(false);
        using ManualResetEventSlim releaseReset = new(false);
        FakeWaveOutDevice device = new()
        {
            ResetEntered = resetEntered,
            ReleaseReset = releaseReset,
        };
        TrackingNativeAllocator allocator = new();
        AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        try
        {
            player.Play(AudioTestData.ToneOgg);
            WaitFor(() => device.WriteCalls > 0, "first write");

            Stopwatch stopwatch = Stopwatch.StartNew();
            AudioPlayer.StopOutcome outcome = player.Stop();
            stopwatch.Stop();

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, outcome);
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                $"Stop waited {stopwatch.ElapsedMilliseconds} ms for a blocked reset.");
            Assert.True(resetEntered.Wait(TimeSpan.FromSeconds(5)), "worker did not enter reset");
            Assert.Equal(0, device.CloseCalls);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);
            Assert.Throws<InvalidOperationException>(() => player.Play(AudioTestData.ToneOgg));
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(1, player.TrackedSessionCount);

            releaseReset.Set();
            WaitFor(
                () => device.CloseCalls == 1 && player.TrackedSessionCount == 0,
                "worker cleanup after blocked reset");
            AssertAllFreed(allocator);
            Assert.Equal(0, device.LiveHandleCount);

            player.Play(AudioTestData.ToneOgg);
            Assert.Equal(2, player.CurrentGeneration);
            Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());
            WaitFor(() => device.CloseCalls == 2, "second device close");
            Assert.Equal(8, allocator.Allocations);
            Assert.Equal(8, allocator.FreeCalls);
            Assert.Equal(0, allocator.OutstandingCount);
        }
        finally
        {
            releaseReset.Set();
            player.Dispose();
        }
    }

    [Fact]
    public void DisposeWhileResetBlockedDoesNotFreeDriverOwnedBuffers()
    {
        using ManualResetEventSlim resetEntered = new(false);
        using ManualResetEventSlim releaseReset = new(false);
        FakeWaveOutDevice device = new()
        {
            ResetEntered = resetEntered,
            ReleaseReset = releaseReset,
        };
        TrackingNativeAllocator allocator = new();
        AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        try
        {
            player.Play(AudioTestData.ToneOgg);
            WaitFor(() => device.WriteCalls > 0, "first write");

            Stopwatch stopwatch = Stopwatch.StartNew();
            player.Dispose();
            stopwatch.Stop();

            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                $"Dispose waited {stopwatch.ElapsedMilliseconds} ms for a blocked reset.");
            Assert.True(resetEntered.Wait(TimeSpan.FromSeconds(5)), "worker did not enter reset");
            Assert.Equal(0, device.CloseCalls);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);
            Assert.Equal(1, player.TrackedSessionCount);
            Assert.False(player.IsPlaying);

            Stopwatch repeated = Stopwatch.StartNew();
            player.Dispose();
            repeated.Stop();
            Assert.True(
                repeated.Elapsed < TimeSpan.FromMilliseconds(400),
                $"Repeated Dispose waited {repeated.ElapsedMilliseconds} ms.");

            releaseReset.Set();
            WaitFor(
                () => device.CloseCalls == 1 && player.TrackedSessionCount == 0,
                "worker cleanup after blocked reset during dispose");
            AssertAllFreed(allocator);
            Assert.Equal(0, device.LiveHandleCount);
        }
        finally
        {
            releaseReset.Set();
            player.Dispose();
        }
    }

    [Theory]
    [InlineData(33, 0, 4, 0, 0)]
    [InlineData(0, 7, 0, 4, 1)]
    public void NativeOwnershipFaultRejectsRestart(
        int unprepareFailure,
        int closeFailure,
        int outstanding,
        int freed,
        int liveHandles)
    {
        FakeWaveOutDevice device = new()
        {
            UnprepareFailureCode = unprepareFailure,
            CloseFailureCode = closeFailure,
        };
        TrackingNativeAllocator allocator = new();
        AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        try
        {
            player.Play(AudioTestData.ToneOgg);
            WaitFor(() => device.WriteCalls > 0, "first write");

            Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());
            Assert.Equal(1, device.CloseCalls);
            AssertOutstanding(allocator, outstanding, freed);
            Assert.Equal(liveHandles, device.LiveHandleCount);
            Assert.Equal(0, player.TrackedSessionCount);

            int code = unprepareFailure != 0 ? unprepareFailure : closeFailure;
            string error = TakeError(player);
            Assert.Contains("unavailable", error);
            Assert.Contains($"MMRESULT {code}", error);
            Assert.Contains("Restart the application", error);

            InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
                () => player.Play(AudioTestData.ToneOgg));
            Assert.Contains("unavailable", refused.Message);
            Assert.Equal(1, device.OpenCalls);
        }
        finally
        {
            player.Dispose();
        }

        Assert.Equal(liveHandles, device.LiveHandleCount);
    }

    [Fact]
    public void DiagnosticsCarryGenerationAcrossSessions()
    {
        FakeWaveOutDevice device = new() { ResetFailureCode = 6 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());
        device.ResetFailureCode = 0;
        device.WriteFailureCode = 5;

        player.Play(AudioTestData.ToneOgg);
        Assert.Equal(2, player.CurrentGeneration);
        WaitFor(() => device.CloseCalls == 2, "second session cleanup");

        AudioPlayer.AudioDiagnostic[] diagnostics = player.TakeDiagnostics();
        Assert.Equal(2, diagnostics.Length);
        Assert.Equal(1, diagnostics[0].Generation);
        Assert.Contains("reset failed", diagnostics[0].Message);
        Assert.Equal(2, diagnostics[1].Generation);
        Assert.Contains("write failed", diagnostics[1].Message);
        Assert.Empty(player.TakeDiagnostics());
    }

    [Theory]
    [InlineData(6, 0, 0, false, 0)]
    [InlineData(0, 33, 0, true, 33)]
    [InlineData(0, 0, 7, true, 7)]
    public void PlaybackReleaseReportsOwnership(
        int resetFailure,
        int unprepareFailure,
        int closeFailure,
        bool unresolved,
        int ownershipResult)
    {
        FakeWaveOutDevice device = new()
        {
            ResetFailureCode = resetFailure,
            UnprepareFailureCode = unprepareFailure,
            CloseFailureCode = closeFailure,
        };
        TrackingNativeAllocator allocator = new();
        List<AudioPlayer.BufferSlot> slots =
        [
            AudioPlayer.BufferSlot.Allocate(allocator, 8),
            AudioPlayer.BufferSlot.Allocate(allocator, 8),
        ];
        WaveFormatEx format = new();
        Assert.Equal(0, device.Open(out IntPtr handle, ref format));

        AudioPlayer.PlaybackDevice playback = new(device, handle, slots);
        foreach (AudioPlayer.BufferSlot slot in slots)
        {
            Assert.Equal(0, playback.Prepare(slot));
        }

        AudioPlayer.PlaybackReleaseResult release = playback.Release();

        Assert.Equal(unresolved, release.OwnershipUnresolved);
        Assert.Equal(ownershipResult, release.OwnershipResult);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        if (unprepareFailure != 0)
        {
            Assert.Contains(release.Errors, error => error.Contains("unprepare failed"));
            Assert.Contains(release.Errors, error => error.Contains("33"));
            AssertOutstanding(allocator, outstanding: 4, freed: 0);
            Assert.Equal(0, device.LiveHandleCount);
        }
        else if (closeFailure != 0)
        {
            Assert.Contains(release.Errors, error => error.Contains("close failed"));
            Assert.Contains(release.Errors, error => error.Contains("7"));
            AssertAllFreed(allocator);
            Assert.Equal(1, device.LiveHandleCount);
        }
        else
        {
            Assert.Contains(release.Errors, error => error.Contains("reset failed"));
            AssertAllFreed(allocator);
            Assert.Equal(0, device.LiveHandleCount);
        }
    }

    [Fact]
    public void PlayDoesNotClearUnshownError()
    {
        FakeWaveOutDevice device = new() { ResetFailureCode = 6 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());

        device.ResetFailureCode = 0;
        player.Play(AudioTestData.ToneOgg);

        string error = TakeError(player);
        Assert.Contains("reset failed", error);
        Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());
        Assert.Equal(8, allocator.Allocations);
        Assert.Equal(8, allocator.FreeCalls);
        Assert.Equal(0, allocator.OutstandingCount);
        Assert.Equal(0, allocator.InvalidFrees);
    }

    [Fact]
    public void SuccessfulPlaybackReportsCompletedFrames()
    {
        FakeWaveOutDevice device = new();
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls >= 2, "two queued buffers");
        Assert.True(player.IsPlaying);
        Assert.Equal(1, player.CurrentGeneration);
        Assert.Equal(TimeSpan.Zero, player.Position);

        Assert.Equal(1, device.CompleteOldest());
        WaitFor(() => player.Position > TimeSpan.Zero, "completed frame position");

        int firstBytes = device.WriteLengths[0];
        int channels = device.Format.Channels;
        int rate = checked((int)device.Format.SamplesPerSec);
        int frames = firstBytes / (channels * 2);
        TimeSpan expected = TimeSpan.FromSeconds((double)frames / rate);
        Assert.Equal(expected, player.Position);

        WaitFor(() => device.WriteCalls >= 3, "buffer rotation");
        Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());

        Assert.False(player.IsPlaying);
        Assert.Empty(player.TakeDiagnostics());
        Assert.Null(player.TakeError());
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.WritesAfterReset);
        Assert.Equal(0, device.LiveHandleCount);
        AssertAllFreed(allocator);
    }

    [Fact]
    public async Task ConcurrentPlayDuringStartIsRejected()
    {
        using ManualResetEventSlim openEntered = new(false);
        using ManualResetEventSlim releaseOpen = new(false);
        FakeWaveOutDevice device = new()
        {
            OpenEntered = openEntered,
            ReleaseOpen = releaseOpen,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        try
        {
            Task first = Task.Run(() => player.Play(AudioTestData.ToneOgg));
            Assert.True(
                openEntered.Wait(TimeSpan.FromSeconds(5)),
                "first Play did not reach the device open");
            Assert.Equal(1, device.OpenCalls);

            Task<Exception?> duplicate = Task.Run<Exception?>(() =>
            {
                try
                {
                    player.Play(AudioTestData.ToneOgg);
                    return null;
                }
                catch (Exception ex)
                {
                    return ex;
                }
            });

            // If the _starting guard regresses, the duplicate blocks in Open;
            // the bounded wait fails the test instead of hanging it.
            Exception? duplicateError = await duplicate.WaitAsync(TimeSpan.FromSeconds(5));
            InvalidOperationException error = Assert.IsType<InvalidOperationException>(duplicateError);
            Assert.Contains("already starting", error.Message);
            Assert.Equal(1, device.OpenCalls);

            releaseOpen.Set();
            await first.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(1, player.CurrentGeneration);
            Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());
            AssertAllFreed(allocator);
        }
        finally
        {
            releaseOpen.Set();
            player.Dispose();
        }
    }

    [Fact]
    public void DiagnosticOverflowReportsSuppressedRange()
    {
        FakeWaveOutDevice device = new() { ResetFailureCode = 6 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        for (int i = 1; i <= 34; i++)
        {
            player.Play(AudioTestData.ToneOgg);
            WaitFor(() => device.WriteCalls >= i, $"write for session {i}");
            Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());
        }

        AudioPlayer.AudioDiagnostic[] diagnostics = player.TakeDiagnostics();
        Assert.Equal(33, diagnostics.Length);
        AudioPlayer.AudioDiagnostic summary = diagnostics[0];
        Assert.Equal(0, summary.Generation);
        Assert.Contains("2 earlier", summary.Message);
        Assert.Contains("sessions 1-2", summary.Message);
        Assert.Equal(3, diagnostics[1].Generation);
        Assert.Equal(34, diagnostics[^1].Generation);
        Assert.Equal(34, player.CurrentGeneration);
        Assert.Equal(34, device.OpenCalls);
        Assert.Equal(34, device.CloseCalls);
        Assert.Equal(136, allocator.Allocations);
        Assert.Equal(136, allocator.FreeCalls);
        Assert.Equal(0, allocator.OutstandingCount);
        Assert.Empty(player.TakeDiagnostics());
    }

    [Theory]
    [InlineData(1, 0, 0, "1 earlier audio diagnostic was suppressed (startup cleanup).")]
    [InlineData(2, 0, 1, "2 earlier audio diagnostics were suppressed (startup cleanup and session 1).")]
    [InlineData(3, 0, 4, "3 earlier audio diagnostics were suppressed (startup cleanup and sessions 1-4).")]
    [InlineData(1, 4, 4, "1 earlier audio diagnostic was suppressed (session 4).")]
    [InlineData(2, 2, 5, "2 earlier audio diagnostics were suppressed (sessions 2-5).")]
    public void SuppressedMessageHandlesGenerationZero(
        int count,
        long oldestGeneration,
        long newestGeneration,
        string expected)
    {
        Assert.Equal(
            expected,
            AudioPlayer.FormatSuppressedMessage(count, oldestGeneration, newestGeneration));
    }

    [Fact]
    public void ReleaseExceptionAfterUnprepareFailurePreservesOwnershipResult()
    {
        FakeWaveOutDevice device = new()
        {
            UnprepareFailureCode = 33,
            UnprepareFailureIndex = 0,
        };
        TrackingNativeAllocator allocator = new() { ThrowOnFree = true };
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());

        AudioPlayer.AudioDiagnostic[] diagnostics = player.TakeDiagnostics();
        AudioPlayer.AudioDiagnostic fault = Assert.Single(
            diagnostics,
            diagnostic => diagnostic.Message.Contains("unavailable"));
        Assert.Contains("MMRESULT 33", fault.Message);
        Assert.DoesNotContain("unexpected cleanup failure", fault.Message);
        Assert.Equal(0, device.CloseCalls);
        Assert.Equal(1, device.LiveHandleCount);
        Assert.Equal(0, allocator.FreeCalls);
        Assert.Equal(4, allocator.OutstandingCount);
        player.Dispose();
    }

    [Fact]
    public async Task StopDuringBlockedOpenCancelsStartupBeforePublish()
    {
        using ManualResetEventSlim openEntered = new(false);
        using ManualResetEventSlim releaseOpen = new(false);
        FakeWaveOutDevice device = new()
        {
            OpenEntered = openEntered,
            ReleaseOpen = releaseOpen,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        try
        {
            Task<Exception?> playback = CapturePlayFailure(player);
            Assert.True(
                openEntered.Wait(TimeSpan.FromSeconds(5)),
                "Play did not reach the device open");
            Assert.True(player.IsStarting);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(0, player.TrackedSessionCount);

            Assert.Equal(AudioPlayer.StopOutcome.Starting, player.Stop());
            Assert.Equal(AudioPlayer.StopOutcome.Starting, player.Stop());
            Assert.True(player.IsStarting);
            Assert.Equal(0, player.TrackedSessionCount);
            Assert.Equal(0, player.CurrentGeneration);

            releaseOpen.Set();
            Exception? failure = await playback.WaitAsync(TimeSpan.FromSeconds(5));
            InvalidOperationException cancelled = Assert.IsType<InvalidOperationException>(failure);
            Assert.Equal("Audio playback startup was cancelled.", cancelled.Message);

            Assert.False(player.IsStarting);
            Assert.False(player.IsPlaying);
            Assert.Equal(0, player.TrackedSessionCount);
            Assert.Equal(0, player.CurrentGeneration);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(1, device.ResetCalls);
            Assert.Equal(0, device.UnprepareCalls);
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(0, device.LiveHandleCount);
            AssertAllFreed(allocator);
            Assert.Equal(AudioPlayer.StopOutcome.Idle, player.Stop());
        }
        finally
        {
            releaseOpen.Set();
            player.Dispose();
        }
    }

    [Fact]
    public async Task DisposeDuringBlockedOpenCancelsStartupWithoutNativeCleanup()
    {
        using ManualResetEventSlim openEntered = new(false);
        using ManualResetEventSlim releaseOpen = new(false);
        FakeWaveOutDevice device = new()
        {
            OpenEntered = openEntered,
            ReleaseOpen = releaseOpen,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        try
        {
            Task<Exception?> playback = CapturePlayFailure(player);
            Assert.True(
                openEntered.Wait(TimeSpan.FromSeconds(5)),
                "Play did not reach the device open");

            Stopwatch dispose = Stopwatch.StartNew();
            player.Dispose();
            dispose.Stop();

            Assert.True(
                dispose.Elapsed < TimeSpan.FromSeconds(2),
                $"Dispose waited {dispose.ElapsedMilliseconds} ms for a blocked open.");
            Assert.True(player.IsStarting);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(0, device.PrepareCalls);
            Assert.Equal(0, device.ResetCalls);
            Assert.Equal(0, device.CloseCalls);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);

            releaseOpen.Set();
            Exception? failure = await playback.WaitAsync(TimeSpan.FromSeconds(5));
            InvalidOperationException cancelled = Assert.IsType<InvalidOperationException>(failure);
            Assert.Equal("Audio playback startup was cancelled.", cancelled.Message);

            Assert.False(player.IsStarting);
            Assert.False(player.IsPlaying);
            Assert.Equal(0, player.TrackedSessionCount);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(0, device.PrepareCalls);
            Assert.Equal(1, device.ResetCalls);
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(0, device.LiveHandleCount);
            AssertAllFreed(allocator);
        }
        finally
        {
            releaseOpen.Set();
            player.Dispose();
        }
    }

    [Fact]
    public async Task StopDuringBlockedPrepareCancelsStartup()
    {
        using ManualResetEventSlim prepareEntered = new(false);
        using ManualResetEventSlim releasePrepare = new(false);
        FakeWaveOutDevice device = new()
        {
            PrepareEntered = prepareEntered,
            ReleasePrepare = releasePrepare,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        try
        {
            Task<Exception?> playback = CapturePlayFailure(player);
            Assert.True(
                prepareEntered.Wait(TimeSpan.FromSeconds(5)),
                "Play did not reach the first prepare");
            Assert.Equal(1, device.PrepareCalls);

            Assert.Equal(AudioPlayer.StopOutcome.Starting, player.Stop());
            Assert.True(player.IsStarting);

            releasePrepare.Set();
            Exception? failure = await playback.WaitAsync(TimeSpan.FromSeconds(5));
            InvalidOperationException cancelled = Assert.IsType<InvalidOperationException>(failure);
            Assert.Equal("Audio playback startup was cancelled.", cancelled.Message);

            Assert.Equal(1, device.PrepareCalls);
            Assert.Equal(1, device.UnprepareCalls);
            Assert.Equal(1, device.ResetCalls);
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(0, device.LiveHandleCount);
            Assert.False(player.IsStarting);
            Assert.Equal(0, player.TrackedSessionCount);
            AssertAllFreed(allocator);
        }
        finally
        {
            releasePrepare.Set();
            player.Dispose();
        }
    }

    [Fact]
    public async Task StopDuringStartupCleanupPreservesPrimaryPrepareError()
    {
        using ManualResetEventSlim closeEntered = new(false);
        using ManualResetEventSlim releaseClose = new(false);
        FakeWaveOutDevice device = new()
        {
            PrepareFailureIndex = 0,
            PrepareFailureCode = 4,
            CloseEntered = closeEntered,
            ReleaseClose = releaseClose,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        try
        {
            Task<Exception?> playback = CapturePlayFailure(player);
            Assert.True(
                closeEntered.Wait(TimeSpan.FromSeconds(5)),
                "startup cleanup did not reach close");
            Assert.Equal(1, device.ResetCalls);
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(1, device.LiveHandleCount);
            AssertOutstanding(allocator, outstanding: 0, freed: 4);

            Assert.Equal(AudioPlayer.StopOutcome.Starting, player.Stop());

            releaseClose.Set();
            Exception? failure = await playback.WaitAsync(TimeSpan.FromSeconds(5));
            InvalidOperationException error = Assert.IsType<InvalidOperationException>(failure);
            Assert.Contains("preparation failed", error.Message);
            Assert.Contains("4", error.Message);
            Assert.DoesNotContain("startup was cancelled", error.Message);

            Assert.Equal(0, device.LiveHandleCount);
            AssertAllFreed(allocator);
            Assert.False(player.IsStarting);
            Assert.Equal(AudioPlayer.StopOutcome.Idle, player.Stop());
        }
        finally
        {
            releaseClose.Set();
            player.Dispose();
        }
    }

    [Fact]
    public async Task PrepareFailureCleanupCompletesUnprepareBeforeClose()
    {
        using ManualResetEventSlim unprepareEntered = new(false);
        using ManualResetEventSlim releaseUnprepare = new(false);
        using ManualResetEventSlim closeEntered = new(false);
        using ManualResetEventSlim releaseClose = new(false);
        FakeWaveOutDevice device = new()
        {
            PrepareFailureIndex = 1,
            PrepareFailureCode = 4,
            UnprepareEntered = unprepareEntered,
            BlockUnprepare = releaseUnprepare,
            CloseEntered = closeEntered,
            ReleaseClose = releaseClose,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        try
        {
            Task<Exception?> playback = CapturePlayFailure(player);
            Assert.True(
                unprepareEntered.Wait(TimeSpan.FromSeconds(5)),
                "cleanup did not reach unprepare");
            Assert.Equal(1, device.ResetCalls);
            Assert.Equal(0, device.UnprepareCalls);
            Assert.Equal(0, device.CloseCalls);
            Assert.False(closeEntered.IsSet);
            Assert.Equal(1, device.LiveHandleCount);

            releaseUnprepare.Set();
            Assert.True(
                closeEntered.Wait(TimeSpan.FromSeconds(5)),
                "cleanup did not reach close after unprepare");
            Assert.Equal(1, device.UnprepareCalls);
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(1, device.LiveHandleCount);

            releaseClose.Set();
            Exception? failure = await playback.WaitAsync(TimeSpan.FromSeconds(5));
            InvalidOperationException error = Assert.IsType<InvalidOperationException>(failure);
            Assert.Contains("preparation failed", error.Message);

            Assert.Equal(0, device.LiveHandleCount);
            AssertAllFreed(allocator);
            Assert.False(player.IsPlaying);
        }
        finally
        {
            releaseUnprepare.Set();
            releaseClose.Set();
            player.Dispose();
        }
    }

    [Fact]
    public async Task BlockedWorkerCloseKeepsSessionTrackedAndStopBounded()
    {
        using ManualResetEventSlim closeEntered = new(false);
        using ManualResetEventSlim releaseClose = new(false);
        FakeWaveOutDevice device = new()
        {
            WriteFailureCode = 5,
            CloseEntered = closeEntered,
            ReleaseClose = releaseClose,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        try
        {
            player.Play(AudioTestData.ToneOgg);
            Assert.True(
                closeEntered.Wait(TimeSpan.FromSeconds(5)),
                "worker cleanup did not reach close");
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(1, device.LiveHandleCount);
            Assert.Equal(1, player.TrackedSessionCount);
            AssertAllFreed(allocator);

            Stopwatch stopwatch = Stopwatch.StartNew();
            AudioPlayer.StopOutcome outcome = player.Stop();
            stopwatch.Stop();

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, outcome);
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                $"Stop waited {stopwatch.ElapsedMilliseconds} ms for a blocked close.");
            Assert.Contains("timed out", TakeError(player));
            Assert.Equal(1, player.TrackedSessionCount);
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(1, device.LiveHandleCount);

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, player.Stop());

            releaseClose.Set();
            WaitFor(
                () => player.TrackedSessionCount == 0 && device.LiveHandleCount == 0,
                "worker cleanup after blocked close");
            Assert.Equal(1, device.CloseCalls);
            Assert.Equal(0, player.TrackedSessionCount);
            AssertAllFreed(allocator);
        }
        finally
        {
            releaseClose.Set();
            player.Dispose();
        }
    }

    [Fact]
    public async Task DisposeWhileWriteBlockedKeepsWorkerOwnership()
    {
        using ManualResetEventSlim writeEntered = new(false);
        using ManualResetEventSlim releaseWrite = new(false);
        FakeWaveOutDevice device = new()
        {
            WriteEntered = writeEntered,
            ReleaseWrite = releaseWrite,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        try
        {
            player.Play(AudioTestData.ToneOgg);
            Assert.True(
                writeEntered.Wait(TimeSpan.FromSeconds(5)),
                "worker did not enter write");

            Stopwatch dispose = Stopwatch.StartNew();
            player.Dispose();
            dispose.Stop();

            Assert.True(
                dispose.Elapsed < TimeSpan.FromSeconds(2),
                $"Dispose waited {dispose.ElapsedMilliseconds} ms for a blocked write.");
            Assert.Equal(1, player.TrackedSessionCount);
            Assert.False(player.IsPlaying);
            Assert.Equal(0, device.ResetCalls);
            Assert.Equal(0, device.CloseCalls);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);

            releaseWrite.Set();
            WaitFor(
                () => player.TrackedSessionCount == 0 && device.LiveHandleCount == 0,
                "worker cleanup after dispose during write");
            Assert.Equal(1, device.ResetCalls);
            Assert.Equal(1, device.CloseCalls);
            AssertAllFreed(allocator);
        }
        finally
        {
            releaseWrite.Set();
            player.Dispose();
        }
    }

    [Fact]
    public void ThreadStartFailureReleasesStartupAndAllowsRetry()
    {
        FakeWaveOutDevice device = new();
        TrackingNativeAllocator allocator = new();
        int starts = 0;
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds,
            startThread: thread =>
            {
                if (Interlocked.Increment(ref starts) == 1)
                {
                    throw new InvalidOperationException("simulated start failure");
                }

                thread.Start();
            });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Contains("worker failed to start", error.Message);
        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Equal(1, starts);
        Assert.Equal(1, player.CurrentGeneration);
        Assert.Equal(0, player.TrackedSessionCount);
        Assert.False(player.IsStarting);
        Assert.Equal(1, device.OpenCalls);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertAllFreed(allocator);

        player.Play(AudioTestData.ToneOgg);
        Assert.Equal(2, player.CurrentGeneration);
        Assert.Equal(2, device.OpenCalls);
        WaitFor(() => device.WriteCalls > 0, "second playback write");
        Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());
        WaitFor(() => device.CloseCalls == 2, "second playback cleanup");
        Assert.Equal(8, allocator.Allocations);
        Assert.Equal(8, allocator.FreeCalls);
        Assert.Equal(0, allocator.OutstandingCount);
        Assert.Equal(0, allocator.InvalidFrees);
    }

    [Fact]
    public void WorkerConstructionFailureReleasesStartupAndAllowsRetry()
    {
        FakeWaveOutDevice device = new();
        TrackingNativeAllocator allocator = new();
        int attempts = 0;
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds,
            beforeCreateThreadForTest: () =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    throw new InvalidOperationException("simulated thread construction failure");
                }
            });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Contains("simulated thread construction failure", error.Message);
        Assert.Equal(1, attempts);
        Assert.Equal(0, player.CurrentGeneration);
        Assert.Equal(0, player.TrackedSessionCount);
        Assert.False(player.IsStarting);
        Assert.Equal(1, player.ReaderDisposalsForTest);
        Assert.Equal(1, device.OpenCalls);
        Assert.Equal(0, device.WriteCalls);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertAllFreed(allocator);

        player.Play(AudioTestData.ToneOgg);
        Assert.Equal(1, player.CurrentGeneration);
        Assert.Equal(2, device.OpenCalls);
        WaitFor(() => device.WriteCalls > 0, "retry playback write");
        Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());
        WaitFor(() => device.CloseCalls == 2, "retry playback cleanup");
        Assert.Equal(8, allocator.Allocations);
        Assert.Equal(8, allocator.FreeCalls);
        Assert.Equal(0, allocator.OutstandingCount);
        Assert.Equal(0, allocator.InvalidFrees);
    }

    [Fact]
    public void WorkerConstructionFailureWithUnprepareFailureLatchesFault()
    {
        FakeWaveOutDevice device = new() { UnprepareFailureCode = 33 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds,
            beforeCreateThreadForTest: () =>
                throw new InvalidOperationException("simulated thread construction failure"));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Contains("simulated thread construction failure", error.Message);
        Assert.Contains("unprepare failed", error.Message);
        Assert.True(player.IsFaulted);
        Assert.Equal(1, device.OpenCalls);
        Assert.Equal(0, device.WriteCalls);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertOutstanding(allocator, outstanding: 4, freed: 0);

        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());
        string fault = TakeError(player);
        Assert.Contains("unavailable", fault);
        Assert.Contains("MMRESULT 33", fault);

        Assert.Throws<InvalidOperationException>(() => player.Play(AudioTestData.ToneOgg));
        Assert.Equal(1, device.OpenCalls);
    }

    [Fact]
    public void ThreadStartFailureWithUnprepareFailureLatchesFault()
    {
        FakeWaveOutDevice device = new() { UnprepareFailureCode = 33 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds,
            startThread: _ => throw new InvalidOperationException("simulated start failure"));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Contains("worker failed to start", error.Message);
        Assert.Contains("unprepare failed", error.Message);
        Assert.Equal(1, player.CurrentGeneration);
        Assert.Equal(0, player.TrackedSessionCount);
        Assert.Equal(1, device.OpenCalls);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertOutstanding(allocator, outstanding: 4, freed: 0);

        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());
        string fault = TakeError(player);
        Assert.Contains("unavailable", fault);
        Assert.Contains("MMRESULT 33", fault);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));
        Assert.Contains("unavailable", refused.Message);
        Assert.Equal(1, device.OpenCalls);
        Assert.Equal(1, player.CurrentGeneration);

        player.Dispose();
        AssertOutstanding(allocator, outstanding: 4, freed: 0);
    }

    [Fact]
    public void StartupCloseFailureLatchesFaultAndRefusesPlay()
    {
        FakeWaveOutDevice device = new()
        {
            PrepareFailureIndex = 0,
            PrepareFailureCode = 4,
            CloseFailureCode = 7,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Contains("preparation failed", error.Message);
        Assert.Contains("close failed", error.Message);
        Assert.Contains("abandoned", error.Message);
        Assert.Equal(1, device.OpenCalls);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(1, device.LiveHandleCount);
        AssertAllFreed(allocator);

        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());
        string fault = TakeError(player);
        Assert.Contains("unavailable", fault);
        Assert.Contains("MMRESULT 7", fault);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));
        Assert.Contains("unavailable", refused.Message);
        Assert.Equal(1, device.OpenCalls);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(1, device.CloseCalls);
        AssertAllFreed(allocator);

        player.Dispose();
        Assert.Equal(1, device.LiveHandleCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CommitLockCancellationReleasesWithoutStartingWorker(bool dispose)
    {
        FakeWaveOutDevice device = new();
        TrackingNativeAllocator allocator = new();
        int starts = 0;
        Action? cancel = null;
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds,
            startThread: thread =>
            {
                Interlocked.Increment(ref starts);
                thread.Start();
            },
            beforeCommitForTest: () => cancel?.Invoke());
        cancel = dispose ? () => player.Dispose() : () => player.Stop();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Equal("Audio playback startup was cancelled.", error.Message);
        Assert.Equal(0, starts);
        Assert.Equal(0, player.CurrentGeneration);
        Assert.Equal(0, player.TrackedSessionCount);
        Assert.False(player.IsStarting);
        Assert.False(player.IsPlaying);
        Assert.Equal(1, device.OpenCalls);
        Assert.Equal(2, device.PrepareCalls);
        Assert.Equal(1, device.ResetCalls);
        Assert.Equal(2, device.UnprepareCalls);
        Assert.Equal(1, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertAllFreed(allocator);
        Assert.Equal(AudioPlayer.StopOutcome.Idle, player.Stop());
        Assert.Empty(player.TakeDiagnostics());
    }

    [Fact]
    public void PreOpenCancellationReleasesSlotsAndReaderWithoutDeviceCalls()
    {
        FakeWaveOutDevice device = new();
        TrackingNativeAllocator allocator = new();
        Action? cancel = null;
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds,
            beforeOpenForTest: () => cancel?.Invoke());
        cancel = () => player.Stop();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => player.Play(AudioTestData.ToneOgg));

        Assert.Equal("Audio playback startup was cancelled.", error.Message);
        Assert.Equal(0, device.OpenCalls);
        Assert.Equal(0, device.PrepareCalls);
        Assert.Equal(0, device.ResetCalls);
        Assert.Equal(0, device.UnprepareCalls);
        Assert.Equal(0, device.CloseCalls);
        Assert.Equal(0, device.LiveHandleCount);
        AssertAllFreed(allocator);
        Assert.Equal(1, player.ReaderDisposalsForTest);
        Assert.Equal(0, player.CurrentGeneration);
        Assert.Equal(0, player.TrackedSessionCount);
        Assert.False(player.IsStarting);
        Assert.Equal(AudioPlayer.StopOutcome.Idle, player.Stop());
        Assert.Empty(player.TakeDiagnostics());
    }

    [Fact]
    public async Task CancelledStartupDoesNotConsumeGenerationAndRetrySucceeds()
    {
        using ManualResetEventSlim openEntered = new(false);
        using ManualResetEventSlim releaseOpen = new(false);
        FakeWaveOutDevice device = new()
        {
            OpenEntered = openEntered,
            ReleaseOpen = releaseOpen,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        try
        {
            long priorGeneration = player.CurrentGeneration;
            Task<Exception?> playback = CapturePlayFailure(player);
            Assert.True(
                openEntered.Wait(TimeSpan.FromSeconds(5)),
                "Play did not reach the device open");
            Assert.Equal(AudioPlayer.StopOutcome.Starting, player.Stop());

            releaseOpen.Set();
            Exception? failure = await playback.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsType<InvalidOperationException>(failure);
            Assert.Equal(priorGeneration, player.CurrentGeneration);

            player.Play(AudioTestData.ToneOgg);
            Assert.Equal(priorGeneration + 1, player.CurrentGeneration);
            Assert.Equal(2, device.OpenCalls);
            WaitFor(() => device.WriteCalls > 0, "retry playback write");
            Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());
            WaitFor(() => device.CloseCalls == 2, "retry playback cleanup");

            Assert.Equal(8, allocator.Allocations);
            Assert.Equal(8, allocator.FreeCalls);
            Assert.Equal(0, allocator.OutstandingCount);
            Assert.Equal(0, allocator.InvalidFrees);
            Assert.Equal(0, device.LiveHandleCount);
        }
        finally
        {
            releaseOpen.Set();
            player.Dispose();
        }
    }

    private static Task<Exception?> CapturePlayFailure(AudioPlayer player)
    {
        return Task.Run<Exception?>(() =>
        {
            try
            {
                player.Play(AudioTestData.ToneOgg);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        });
    }

    private static void AssertAllFreed(TrackingNativeAllocator allocator)
    {
        Assert.Equal(4, allocator.Allocations);
        Assert.Equal(4, allocator.FreeCalls);
        Assert.Equal(0, allocator.OutstandingCount);
        Assert.Equal(0, allocator.InvalidFrees);
    }

    private static void AssertOutstanding(
        TrackingNativeAllocator allocator,
        int outstanding,
        int freed)
    {
        Assert.Equal(4, allocator.Allocations);
        Assert.Equal(freed, allocator.FreeCalls);
        Assert.Equal(outstanding, allocator.OutstandingCount);
        Assert.Equal(0, allocator.InvalidFrees);
    }

    private static string WaitForError(AudioPlayer player)
    {
        string? error = null;
        bool received = SpinWait.SpinUntil(
            () => (error = player.TakeError()) is not null,
            TimeSpan.FromSeconds(5));
        Assert.True(received, "Timed out waiting for a playback error.");
        return error ?? throw new InvalidOperationException("Playback error was not recorded.");
    }

    private static string TakeError(AudioPlayer player)
    {
        return player.TakeError() ?? throw new InvalidOperationException("Playback error was not recorded.");
    }

    private static void WaitFor(Func<bool> condition, string description)
    {
        Assert.True(
            SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)),
            $"Timed out waiting for {description}.");
    }
}
