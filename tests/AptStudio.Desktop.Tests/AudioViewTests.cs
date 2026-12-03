// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using AptStudio.Core.Audio;

namespace AptStudio.Desktop.Tests;

public sealed class AudioViewTests
{
    private const int CompletionStopTimeoutMilliseconds = 2000;
    private const int BlockedStopTimeoutMilliseconds = 50;

    private static readonly AudioEntry Entry = new(
        "C:\\game\\SOUNDBANKS\\MUS_MEDIA.PC.PCK",
        "MUS_MEDIA.PC.PCK",
        0x676418D8,
        0x27F2B,
        74_880,
        2_831_292,
        0,
        "sfx",
        new WemInfo(0xFFFF, 2, 44_100, 4_456_421, "mus_test"),
        "mus_test");

    [Fact]
    public void SetAudioShowsEntryAndEnablesButtons()
    {
        using AudioView view = new();
        view.CreateControl();
        view.SetAudio(Entry);

        Assert.Same(Entry, view.Entry);
        Assert.True(FindButton(view, "Play").Enabled);
        Assert.True(FindButton(view, "Export Ogg").Enabled);
    }

    [Fact]
    public void ResetClearsEntry()
    {
        using AudioView view = new();
        view.CreateControl();
        view.SetAudio(Entry);
        view.Reset();

        Assert.Null(view.Entry);
        Assert.False(FindButton(view, "Play").Enabled);
        Assert.False(FindButton(view, "Export Ogg").Enabled);
    }

    [Fact]
    public void PlayAndExportRaiseRequests()
    {
        using AudioView view = new();
        view.CreateControl();
        view.SetAudio(Entry);
        int plays = 0;
        int exports = 0;
        view.PlayRequested += () => plays++;
        view.ExportRequested += () => exports++;

        FindButton(view, "Play").PerformClick();
        FindButton(view, "Export Ogg").PerformClick();

        Assert.Equal(1, plays);
        Assert.Equal(1, exports);
    }

    [Fact]
    public void ExportStatusRestoresButtons()
    {
        using AudioView view = new();
        view.CreateControl();
        view.SetAudio(Entry);
        view.SetBusy("Exporting...");
        Assert.False(FindButton(view, "Play").Enabled);
        Assert.False(FindButton(view, "Export Ogg").Enabled);

        view.SetStatus("Exported file.ogg");

        Assert.True(FindButton(view, "Play").Enabled);
        Assert.True(FindButton(view, "Export Ogg").Enabled);
    }

    [Fact]
    public void ScalesWithoutThrowing()
    {
        using AudioView view = new();
        view.CreateControl();
        view.SetDpiScale(1.5f);
        view.SetAudio(Entry);
        view.SetDpiScale(2f);
    }

    [Fact]
    public void ExportFollowsTheSharedWriteGateAcrossSelectionAndBusyStates()
    {
        using AudioView view = new();
        view.CreateControl();
        Button export = FindButton(view, "Export Ogg");
        Button play = FindButton(view, "Play");

        view.SetExportBlocked(true);
        view.SetAudio(Entry);

        Assert.False(export.Enabled);
        Assert.True(play.Enabled);

        view.SetBusy("Converting...");
        view.SetExportBlocked(false);

        Assert.False(export.Enabled);
        Assert.False(play.Enabled);

        view.SetStatus("Ready");

        Assert.True(export.Enabled);
        Assert.True(play.Enabled);

        view.SetExportBlocked(true);
        view.SetAudio(Entry);

        Assert.False(export.Enabled);

        view.SetExportBlocked(false);
        view.SetStatus("Ready");

        Assert.True(export.Enabled);
    }

    [Fact]
    public void PlaybackCompletionKeepsExportBlocked()
    {
        using AudioView view = new();
        view.CreateControl();
        view.SetAudio(Entry);
        Button export = FindButton(view, "Export Ogg");
        view.SetExportBlocked(true);

        InvokeTimerTick(view);

        Assert.False(export.Enabled);

        view.SetExportBlocked(false);

        Assert.True(export.Enabled);
    }

    [Fact]
    public void StopPlaybackShowsCleanupErrorInsteadOfReady()
    {
        FakeWaveOutDevice device = new() { ResetFailureCode = 6 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);

        view.StartPlayback(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");

        Assert.False(view.StopPlayback());

        Label status = FindLabel(view, "_status");
        Assert.Contains("reset failed", status.Text);
        Assert.Contains("6", status.Text);
        Assert.NotEqual("Ready", status.Text);
        Assert.Equal("Play", FindButton(view, "Play").Text);
    }

    [Fact]
    public void StartPlaybackShowsPendingStopErrorWithoutStarting()
    {
        FakeWaveOutDevice device = new() { ResetFailureCode = 6 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        player.Stop();
        device.ResetFailureCode = 0;

        view.StartPlayback(AudioTestData.ToneOgg);

        Label status = FindLabel(view, "_status");
        Assert.Contains("reset failed", status.Text);
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void SetAudioKeepsStopErrorInsteadOfShowingReady()
    {
        FakeWaveOutDevice device = new() { ResetFailureCode = 6 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        player.Stop();
        device.ResetFailureCode = 0;

        view.SetAudio(Entry);

        Label status = FindLabel(view, "_status");
        Assert.Contains("reset failed", status.Text);
        Assert.NotEqual("Ready", status.Text);
    }

    [Fact]
    public void CleanupPendingStopShowsUnavailableStatus()
    {
        using ManualResetEventSlim unblock = new(false);
        using ManualResetEventSlim unprepareEntered = new(false);
        FakeWaveOutDevice device = new()
        {
            BlockUnprepare = unblock,
            UnprepareEntered = unprepareEntered,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);
        try
        {
            view.StartPlayback(AudioTestData.ToneOgg);
            WaitFor(() => device.WriteCalls > 0, "first write");

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, player.Stop());
            Assert.True(
                unprepareEntered.Wait(TimeSpan.FromSeconds(5)),
                "worker did not reach unprepare");
            Assert.NotEmpty(player.TakeDiagnostics());

            // The diagnostic is already consumed, so this exercises the
            // CleanupPending presentation branch, not ShowError.
            Assert.False(view.StopPlayback());

            Label status = FindLabel(view, "_status");
            Assert.Contains("cleanup is still pending", status.Text);
            Assert.DoesNotContain("timed out", status.Text);
            Assert.NotEqual("Ready", status.Text);
            Assert.Equal("Play", FindButton(view, "Play").Text);
            Assert.False(FindButton(view, "Play").Enabled);
            Assert.True(FindButton(view, "Export Ogg").Enabled);
            Assert.True(FindTimer(view).Enabled);
        }
        finally
        {
            unblock.Set();
            WaitFor(() => device.CloseCalls == 1, "worker cleanup");
        }
    }

    [Fact]
    public void ImmediateWorkerFaultAfterStartKeepsUnavailableStatus()
    {
        FakeWaveOutDevice device = new()
        {
            WriteFailureCode = 5,
            UnprepareFailureCode = 33,
        };
        TrackingNativeAllocator allocator = new();
        AudioPlayer? player = null;
        using AudioPlayer created = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds,
            afterStartForTest: () => SpinWait.SpinUntil(
                () => player?.IsFaulted == true,
                TimeSpan.FromSeconds(5)));
        player = created;
        using AudioView view = new(created);
        view.CreateControl();
        view.SetAudio(Entry);
        Button play = FindButtonField(view, "_play");
        Button export = FindButtonField(view, "_export");

        view.StartPlayback(AudioTestData.ToneOgg);

        Assert.True(player.IsFaulted, "the worker did not latch its cleanup fault.");
        Label status = FindLabel(view, "_status");
        Assert.Contains("Audio device unavailable", status.Text);
        Assert.DoesNotContain("0:00", status.Text);
        Assert.Equal("Play", play.Text);
        Assert.False(play.Enabled);
        Assert.False(export.Enabled);
        Assert.False(FindTimer(view).Enabled);
        Assert.False(view.IsPlaying);
    }

    [Fact]
    public void CleanupPendingPollsUntilLateWorkerFaultIsVisible()
    {
        using ManualResetEventSlim unblock = new(false);
        using ManualResetEventSlim unprepareEntered = new(false);
        FakeWaveOutDevice device = new()
        {
            BlockUnprepare = unblock,
            UnprepareEntered = unprepareEntered,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);
        try
        {
            view.StartPlayback(AudioTestData.ToneOgg);
            WaitFor(() => device.WriteCalls > 0, "first write");

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, player.Stop());
            Assert.True(
                unprepareEntered.Wait(TimeSpan.FromSeconds(5)),
                "worker did not reach unprepare");
            Assert.NotEmpty(player.TakeDiagnostics());

            Assert.False(view.StopPlayback());

            Button play = FindButton(view, "Play");
            Button export = FindButton(view, "Export Ogg");
            Assert.True(FindTimer(view).Enabled);
            Assert.False(play.Enabled);
            Assert.True(export.Enabled);

            device.UnprepareFailureCode = 33;
            unblock.Set();
            Assert.True(
                SpinWait.SpinUntil(
                    () => player.IsFaulted,
                    TimeSpan.FromSeconds(5)),
                "the late worker cleanup did not latch a fault.");

            InvokeTimerTick(view);

            Label status = FindLabel(view, "_status");
            Assert.Contains("Audio device unavailable", status.Text);
            Assert.False(play.Enabled);
            Assert.False(export.Enabled);
            Assert.False(FindTimer(view).Enabled);
        }
        finally
        {
            unblock.Set();
        }
    }

    [Fact]
    public void CleanupPendingCompletesToReadyAndReenablesControls()
    {
        using ManualResetEventSlim unblock = new(false);
        using ManualResetEventSlim unprepareEntered = new(false);
        FakeWaveOutDevice device = new()
        {
            BlockUnprepare = unblock,
            UnprepareEntered = unprepareEntered,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);
        try
        {
            view.StartPlayback(AudioTestData.ToneOgg);
            WaitFor(() => device.WriteCalls > 0, "first write");

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, player.Stop());
            Assert.True(
                unprepareEntered.Wait(TimeSpan.FromSeconds(5)),
                "worker did not reach unprepare");
            Assert.NotEmpty(player.TakeDiagnostics());

            Assert.False(view.StopPlayback());

            Button play = FindButtonField(view, "_play");
            Button export = FindButtonField(view, "_export");
            Assert.True(FindTimer(view).Enabled);
            Assert.False(play.Enabled);
            Assert.True(export.Enabled);

            unblock.Set();
            WaitFor(
                () => player.TrackedSessionCount == 0,
                "worker cleanup to release the session");
            InvokeTimerTick(view);

            Assert.False(FindTimer(view).Enabled);
            Assert.True(play.Enabled);
            Assert.True(export.Enabled);
            Assert.Equal("Ready", FindLabel(view, "_status").Text);
        }
        finally
        {
            unblock.Set();
        }
    }

    [Fact]
    public void FaultLatchedBeforeCleanupPresentationKeepsUnavailableStatus()
    {
        FakeWaveOutDevice device = new() { UnprepareFailureCode = 33 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);

        view.StartPlayback(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());
        Assert.NotEmpty(player.TakeDiagnostics());

        MethodInfo showUnavailable = typeof(AudioView).GetMethod(
            "ShowUnavailable",
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("ShowUnavailable not found.");
        showUnavailable.Invoke(
            view,
            ["Audio cleanup is still pending; the device cannot start another clip."]);

        Label status = FindLabel(view, "_status");
        Assert.Contains("Audio device unavailable", status.Text);
        Assert.DoesNotContain("cleanup is still pending", status.Text);
        Assert.False(FindButtonField(view, "_play").Enabled);
        Assert.False(FindButtonField(view, "_export").Enabled);
    }

    [Fact]
    public void StaleDiagnosticIsLabeledWithItsSession()
    {
        FakeWaveOutDevice device = new() { ResetFailureCode = 6 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);

        player.Play(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Completed, player.Stop());

        device.ResetFailureCode = 0;
        device.WriteFailureCode = 5;
        player.Play(AudioTestData.ToneOgg);
        Assert.Equal(2, player.CurrentGeneration);
        WaitFor(() => device.CloseCalls == 2, "second session cleanup");

        InvokeTimerTick(view);

        Label status = FindLabel(view, "_status");
        Assert.Contains("Audio session 1:", status.Text);
        Assert.Contains("reset failed", status.Text);
        Assert.Contains("write failed", status.Text);
    }

    [Fact]
    public void CleanupPendingTimerShowsPlayButton()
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
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);
        try
        {
            view.StartPlayback(AudioTestData.ToneOgg);
            Assert.True(
                unprepareEntered.Wait(TimeSpan.FromSeconds(5)),
                "worker did not reach unprepare");

            Assert.Equal(AudioPlayer.StopOutcome.CleanupPending, player.Stop());
            Assert.NotEmpty(player.TakeDiagnostics());

            Button play = FindButtonField(view, "_play");
            Assert.Equal("Stop", play.Text);

            InvokeTimerTick(view);

            Assert.Equal("Play", play.Text);
            Assert.NotEqual("Ready", FindLabel(view, "_status").Text);
            Assert.Equal(0, device.CloseCalls);
        }
        finally
        {
            unblock.Set();
            WaitFor(() => device.CloseCalls == 1, "worker cleanup");
        }
    }

    [Fact]
    public void FaultedStopShowsUnavailableStatusAndPlayButton()
    {
        FakeWaveOutDevice device = new() { UnprepareFailureCode = 33 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);

        view.StartPlayback(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");

        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());
        Assert.NotEmpty(player.TakeDiagnostics());

        // With no pending diagnostic left, this must render the Faulted branch.
        Assert.False(view.StopPlayback());

        Label status = FindLabel(view, "_status");
        Assert.Contains("Audio device unavailable", status.Text);
        Assert.NotEqual("Ready", status.Text);
        Assert.Equal("Play", FindButton(view, "Play").Text);
        Assert.False(FindTimer(view).Enabled);
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void PermanentFaultKeepsPlayAndExportDisabledAcrossPresentationUpdates()
    {
        FakeWaveOutDevice device = new() { UnprepareFailureCode = 33 };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);

        view.StartPlayback(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "first write");
        Assert.Equal(AudioPlayer.StopOutcome.Faulted, player.Stop());
        Assert.NotEmpty(player.TakeDiagnostics());

        Button play = FindButtonField(view, "_play");
        Button export = FindButtonField(view, "_export");

        // A generic presentation update can arrive before the view observes a
        // fault raised directly on its player.
        view.SetStatus("Ready");
        Assert.False(play.Enabled);
        Assert.False(export.Enabled);
        Label status = FindLabel(view, "_status");
        Assert.Contains("Audio device unavailable", status.Text);
        Assert.DoesNotContain("Ready", status.Text);

        view.SetExportBlocked(false);
        Assert.False(play.Enabled);
        Assert.False(export.Enabled);

        view.SetBusy("Converting...");
        Assert.False(play.Enabled);
        Assert.False(export.Enabled);
        Assert.Contains("Audio device unavailable", status.Text);
        Assert.DoesNotContain("Converting", status.Text);

        InvokeTimerTick(view);
        Assert.Contains("Audio device unavailable", status.Text);
        Assert.DoesNotContain("Finished", status.Text);

        Assert.False(view.StopPlayback());
        Assert.False(play.Enabled);
        Assert.False(export.Enabled);

        view.SetAudio(Entry);
        Assert.False(play.Enabled);

        view.Reset();
        view.SetAudio(Entry);
        Assert.False(play.Enabled);
        Assert.False(export.Enabled);
    }

    [Fact]
    public void PrepareFailureShowsErrorAndRestoresPlayButton()
    {
        FakeWaveOutDevice device = new()
        {
            PrepareFailureIndex = 0,
            PrepareFailureCode = 4,
        };
        TrackingNativeAllocator allocator = new();
        using AudioPlayer player = new(
            device,
            allocator,
            stopJoinTimeoutMilliseconds: CompletionStopTimeoutMilliseconds);
        using AudioView view = new(player);
        view.CreateControl();
        view.SetAudio(Entry);

        view.StartPlayback(AudioTestData.ToneOgg);

        Label status = FindLabel(view, "_status");
        Assert.Contains("preparation failed", status.Text);
        Assert.Contains("4", status.Text);
        Assert.NotEqual("Ready", status.Text);
        Button play = FindButton(view, "Play");
        Button export = FindButton(view, "Export Ogg");
        Assert.Equal("Play", play.Text);
        Assert.True(play.Enabled);
        Assert.True(export.Enabled);
        Assert.Equal(0, player.TrackedSessionCount);
        Assert.False(player.IsStarting);
        AssertAllFreed(allocator);

        device.PrepareFailureIndex = null;
        view.StartPlayback(AudioTestData.ToneOgg);
        WaitFor(() => device.WriteCalls > 0, "retry playback write");
        Assert.True(view.IsPlaying);
        Assert.True(view.StopPlayback());
        WaitFor(() => device.CloseCalls == 2, "retry playback cleanup");
    }

    [Fact]
    public void StopDuringStartupShowsStartingInsteadOfReady()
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
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        using AudioView view = new(player);
        using PlaybackStartup playback = new(player);
        view.CreateControl();
        view.SetAudio(Entry);
        // BrowserForm leaves the view busy while the synchronous startup runs.
        view.SetBusy("Converting...");
        try
        {
            playback.Start();
            playback.WaitForDeviceOpen(openEntered, "Play did not reach the device open");

            Assert.False(view.StopPlayback());

            Label status = FindLabel(view, "_status");
            Assert.Equal("Audio playback is starting.", status.Text);
            Assert.NotEqual("Ready", status.Text);
            Assert.False(FindButton(view, "Play").Enabled);
            Assert.False(FindTimer(view).Enabled);

            releaseOpen.Set();
            Assert.True(
                playback.Join(TimeSpan.FromSeconds(5)),
                "Play did not finish after the device open was released.");
            Assert.IsType<InvalidOperationException>(playback.Failure);
        }
        finally
        {
            releaseOpen.Set();
            playback.Join(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void DisposeDuringStartupDoesNotFreeNativeResources()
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
            stopJoinTimeoutMilliseconds: BlockedStopTimeoutMilliseconds);
        AudioView view = new(player);
        using PlaybackStartup playback = new(player);
        view.CreateControl();
        view.SetAudio(Entry);
        view.SetBusy("Converting...");
        try
        {
            playback.Start();
            playback.WaitForDeviceOpen(openEntered, "Play did not reach the device open");

            Stopwatch dispose = Stopwatch.StartNew();
            view.Dispose();
            dispose.Stop();

            Assert.True(
                dispose.Elapsed < TimeSpan.FromSeconds(2),
                $"View dispose waited {dispose.ElapsedMilliseconds} ms for a blocked open.");
            Assert.True(player.IsStarting);
            Assert.Equal(1, device.OpenCalls);
            Assert.Equal(0, device.PrepareCalls);
            Assert.Equal(0, device.ResetCalls);
            Assert.Equal(0, device.CloseCalls);
            AssertOutstanding(allocator, outstanding: 4, freed: 0);

            releaseOpen.Set();
            Assert.True(
                playback.Join(TimeSpan.FromSeconds(5)),
                "Play did not finish after the device open was released.");
            InvalidOperationException cancelled =
                Assert.IsType<InvalidOperationException>(playback.Failure);
            Assert.Equal("Audio playback startup was cancelled.", cancelled.Message);

            Assert.False(player.IsStarting);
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
            playback.Join(TimeSpan.FromSeconds(5));
            view.Dispose();
        }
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

    // Play is synchronous, so the concurrent-dispose tests run it on a dedicated thread
    // instead of depending on ThreadPool scheduling. The completion event also makes a
    // pre-open failure observable before the barrier timeout.
    private sealed class PlaybackStartup : IDisposable
    {
        private readonly AudioPlayer _player;
        private readonly ManualResetEventSlim _completed = new(false);
        private readonly Thread _worker;
        private bool _started;

        public PlaybackStartup(AudioPlayer player)
        {
            _player = player;
            _worker = new Thread(Run)
            {
                IsBackground = true,
                Name = "AudioViewTests playback startup",
            };
        }

        public Exception? Failure { get; private set; }

        public void Start()
        {
            _worker.Start();
            _started = true;
        }

        public void WaitForDeviceOpen(
            ManualResetEventSlim openEntered,
            string timeoutMessage)
        {
            int signaled = WaitHandle.WaitAny(
                [openEntered.WaitHandle, _completed.WaitHandle],
                TimeSpan.FromSeconds(5));
            if (signaled == 1)
            {
                if (Failure is { } failure)
                {
                    ExceptionDispatchInfo.Capture(failure).Throw();
                }

                Assert.Fail("Play returned without reaching the device open.");
            }

            Assert.True(signaled == 0, timeoutMessage);
        }

        public bool Join(TimeSpan timeout) => !_started || _worker.Join(timeout);

        public void Dispose()
        {
            // A thread that has not exited may still signal the event, so leave the
            // event alive in that failure path and let the process reclaim it.
            if (!_started || _worker.Join(TimeSpan.Zero))
            {
                _completed.Dispose();
            }
        }

        private void Run()
        {
            try
            {
                _player.Play(AudioTestData.ToneOgg);
            }
            catch (Exception ex)
            {
                Failure = ex;
            }
            finally
            {
                _completed.Set();
            }
        }
    }

    private static System.Windows.Forms.Timer FindTimer(AudioView view)
    {
        FieldInfo field = typeof(AudioView).GetField(
            "_timer",
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("No _timer field.");
        return Assert.IsType<System.Windows.Forms.Timer>(field.GetValue(view));
    }

    private static void InvokeTimerTick(AudioView view)
    {
        System.Windows.Forms.Timer timer = FindTimer(view);
        MethodInfo tick = timer.GetType().GetMethod(
            "OnTick",
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("OnTick not found.");
        tick.Invoke(timer, [EventArgs.Empty]);
    }

    private static Button FindButton(Control root, string text)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Button button && button.Text == text)
            {
                return button;
            }

            Button? found = FindButtonOrNull(child, text);
            if (found is not null)
            {
                return found;
            }
        }

        throw new InvalidOperationException($"No button '{text}'.");
    }

    private static Button FindButtonField(AudioView view, string fieldName)
    {
        FieldInfo field = typeof(AudioView).GetField(
            fieldName,
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"No field '{fieldName}'.");
        return Assert.IsType<Button>(field.GetValue(view));
    }

    private static Label FindLabel(Control root, string fieldName)
    {
        FieldInfo field = typeof(AudioView).GetField(
            fieldName,
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"No field '{fieldName}'.");
        object? value = field.GetValue(root);
        return Assert.IsType<Label>(value);
    }

    private static void WaitFor(Func<bool> condition, string description)
    {
        Assert.True(
            SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)),
            $"Timed out waiting for {description}.");
    }

    private static Button? FindButtonOrNull(Control root, string text)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Button button && button.Text == text)
            {
                return button;
            }

            Button? found = FindButtonOrNull(child, text);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
