// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

[Collection("BrowserTiming")]
public sealed class AsyncFaultsTests : IDisposable
{
    private readonly List<TraceListener> _listeners = [];

    public void Dispose()
    {
        BrowserTiming.Configure(null, null, null);
        foreach (TraceListener listener in _listeners)
        {
            Trace.Listeners.Remove(listener);
            listener.Dispose();
        }

        _listeners.Clear();
    }

    [Fact]
    public void DisabledTimingStillTracesObservedFault()
    {
        BrowserTiming.Configure(null, null, null);
        string marker = "asyncfaults-" + Guid.NewGuid().ToString("N");
        CapturingTraceListener listener = new(marker);
        Trace.Listeners.Add(listener);
        _listeners.Add(listener);
        TaskCompletionSource source =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidOperationException failure = new(marker);
        source.TrySetException(failure);

        AsyncFaults.Observe(source.Task, "asyncfaults-probe");

        Assert.True(
            listener.Wait(TimeSpan.FromSeconds(10)),
            "the trace listener did not observe the fault");
        string traced = listener.MessageContaining(marker);
        Assert.Contains("asyncfaults-probe", traced, StringComparison.Ordinal);
        Assert.Contains(marker, traced, StringComparison.Ordinal);
        Assert.True(source.Task.IsFaulted);
        Assert.Same(failure, source.Task.Exception?.GetBaseException());
    }

    [Fact]
    public async Task ThrowingTraceListenerDoesNotFaultTheObservation()
    {
        BrowserTiming.Configure(null, null, null);
        string marker = "asyncfaults-throwing-" + Guid.NewGuid().ToString("N");
        ThrowingTraceListener listener = new(marker);
        Trace.Listeners.Add(listener);
        _listeners.Add(listener);
        TaskCompletionSource source =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        source.TrySetException(new InvalidOperationException(marker));

        Task observed = AsyncFaults.Observe(
            source.Task, "asyncfaults-throwing-probe");

        await observed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(observed.IsCompletedSuccessfully);
        Assert.True(source.Task.IsFaulted);
        Assert.True(listener.Invocations > 0, "the throwing listener was not invoked");
    }

    private sealed class CapturingTraceListener : TraceListener
    {
        private readonly object _gate = new();
        private readonly List<string> _messages = new();
        private readonly ManualResetEventSlim _observed = new(false);
        private readonly string _marker;

        public CapturingTraceListener(string marker) => _marker = marker;

        public bool Wait(TimeSpan timeout) => _observed.Wait(timeout);

        public string MessageContaining(string marker)
        {
            lock (_gate)
            {
                return _messages.FirstOrDefault(message =>
                    message.Contains(marker, StringComparison.Ordinal)) ?? "";
            }
        }

        public override void Write(string? message)
        {
            if (message is null)
            {
                return;
            }

            lock (_gate)
            {
                _messages.Add(message);
            }

            if (message.Contains(_marker, StringComparison.Ordinal))
            {
                _observed.Set();
            }
        }

        public override void WriteLine(string? message) => Write(message);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _observed.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class ThrowingTraceListener : TraceListener
    {
        private readonly string _marker;
        private int _invocations;

        public ThrowingTraceListener(string marker) => _marker = marker;

        public int Invocations => Volatile.Read(ref _invocations);

        public override void Write(string? message)
        {
            if (message is not null && message.Contains(_marker, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _invocations);
                throw new InvalidOperationException("trace listener exploded");
            }
        }

        public override void WriteLine(string? message) => Write(message);
    }
}
