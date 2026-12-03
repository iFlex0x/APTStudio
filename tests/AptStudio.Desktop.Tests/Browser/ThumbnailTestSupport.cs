// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using AptStudio.Core.Assets;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

internal sealed class TestSynchronizationContext : SynchronizationContext
{
    private readonly object _gate = new();
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private int _postCount;
    private int _failNextPost;
    private int _failedPostCount;
    private int _rejectPosts;

    public int PostCount => Volatile.Read(ref _postCount);

    public int FailedPostCount => Volatile.Read(ref _failedPostCount);

    public void FailNextPost() => Interlocked.Exchange(ref _failNextPost, 1);

    public void RejectPosts() => Interlocked.Exchange(ref _rejectPosts, 1);

    public void AcceptPosts() => Interlocked.Exchange(ref _rejectPosts, 0);

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (Volatile.Read(ref _rejectPosts) == 1)
        {
            Interlocked.Increment(ref _failedPostCount);
            throw new InvalidOperationException("post rejected by test context");
        }

        if (Interlocked.Exchange(ref _failNextPost, 0) == 1)
        {
            Interlocked.Increment(ref _failedPostCount);
            throw new InvalidOperationException("one-shot post failure");
        }

        lock (_gate)
        {
            _queue.Enqueue((d, state));
        }

        Interlocked.Increment(ref _postCount);
    }

    public bool WaitForPost(int count, TimeSpan timeout) =>
        SpinWait.SpinUntil(() => PostCount >= count, timeout);

    public bool WaitForFailedPost(int count, TimeSpan timeout) =>
        SpinWait.SpinUntil(() => FailedPostCount >= count, timeout);

    public void PumpAll()
    {
        while (true)
        {
            (SendOrPostCallback Callback, object? State) item;
            lock (_gate)
            {
                if (_queue.Count == 0)
                {
                    return;
                }

                item = _queue.Dequeue();
            }

            item.Callback(item.State);
        }
    }
}

internal sealed class OwnerSynchronizationContext : IDisposable
{
    private readonly SynchronizationContext? _previous;

    public OwnerSynchronizationContext()
    {
        Context = new TestSynchronizationContext();
        _previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(Context);
    }

    public TestSynchronizationContext Context { get; }

    public void Dispose() => SynchronizationContext.SetSynchronizationContext(_previous);
}

internal sealed class BlockingDecode
{
    private readonly TaskCompletionSource _started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _calls;
    private Bitmap? _bitmap;

    public int Calls => Volatile.Read(ref _calls);

    public Bitmap? Bitmap => Volatile.Read(ref _bitmap);

    public Task Started => _started.Task;

    public void Release() => _release.TrySetResult();

    public Bitmap Decode(TextureEntry texture)
    {
        Interlocked.Increment(ref _calls);
        _started.TrySetResult();
        if (!_release.Task.Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException("blocking decode was not released");
        }

        Bitmap image = new(32, 32);
        Volatile.Write(ref _bitmap, image);
        return image;
    }
}

internal sealed class BlockingRender
{
    private readonly TaskCompletionSource _started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _calls;
    private Bitmap? _bitmap;

    public int Calls => Volatile.Read(ref _calls);

    public Bitmap? Bitmap => Volatile.Read(ref _bitmap);

    public Task Started => _started.Task;

    public void Release() => _release.TrySetResult();

    public Bitmap Render(
        AssetEntry entry,
        ThumbnailKind kind,
        IReadOnlyDictionary<ulong, AssetEntry> catalog)
    {
        Interlocked.Increment(ref _calls);
        _started.TrySetResult();
        if (!_release.Task.Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException("blocking render was not released");
        }

        Bitmap image = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
        Volatile.Write(ref _bitmap, image);
        return image;
    }
}

internal static class ThumbnailTestSupport
{
    public static bool WaitForStart(Task started, TimeSpan timeout) =>
        SpinWait.SpinUntil(() => started.IsCompleted, timeout);

    public static void PumpUntil(
        TestSynchronizationContext context,
        Func<bool> condition,
        string because)
    {
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    context.PumpAll();
                    return condition();
                },
                TimeSpan.FromSeconds(10)),
            because);
    }

    // GetHbitmap throws once the managed bitmap is disposed, but GDI+ nulls its native
    // pointer during Dispose even if the GDI object deletion fails. This oracle proves
    // managed disposal only; process GDI handle counts remain a manual Windows gate.
    public static bool IsDisposed(Bitmap bitmap)
    {
        try
        {
            IntPtr handle = bitmap.GetHbitmap();
            DeleteObject(handle);
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    public static Bitmap RequireBitmap(Bitmap? bitmap, string because) =>
        bitmap ?? throw new InvalidOperationException(because);

    /// <summary>
    /// Runs a WinForms layout probe on a dedicated STA thread. The caller-visible assertion text
    /// covers a blocked join; a failure inside the probe is rethrown unchanged on the test thread.
    /// </summary>
    public static void RunSta(Action probe, string because)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
                probe();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), $"{because}: STA probe did not finish.");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public static void AssertDisposed(Bitmap bitmap) =>
        Assert.True(IsDisposed(bitmap), "bitmap should have been disposed by its owner");

    public static void AssertUsable(Bitmap bitmap) =>
        Assert.False(IsDisposed(bitmap), "bitmap should still be usable");

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}

/// <summary>
/// Test-only synchronization context that holds catalog-progress posts while executing every
/// other callback. A test can let the owning load finish and publish, capture the status, then
/// replay the held progress callbacks to prove they no longer have authority.
/// </summary>
internal sealed class SelectiveSynchronizationContext : SynchronizationContext
{
    private readonly object _gate = new();
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _normal = new();
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _held = new();

    public int HeldCount
    {
        get
        {
            lock (_gate)
            {
                return _held.Count;
            }
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        lock (_gate)
        {
            if (ContainsCatalogProgress(state))
            {
                _held.Enqueue((d, state));
            }
            else
            {
                _normal.Enqueue((d, state));
            }
        }
    }

    public void PumpAll()
    {
        while (true)
        {
            (SendOrPostCallback Callback, object? State) item;
            lock (_gate)
            {
                if (_normal.Count == 0)
                {
                    return;
                }

                item = _normal.Dequeue();
            }

            item.Callback(item.State);
        }
    }

    public void PumpHeld()
    {
        while (true)
        {
            (SendOrPostCallback Callback, object? State) item;
            lock (_gate)
            {
                if (_held.Count == 0)
                {
                    return;
                }

                item = _held.Dequeue();
            }

            item.Callback(item.State);
        }
    }

    private static bool ContainsCatalogProgress(object? state)
    {
        if (state is CatalogProgress)
        {
            return true;
        }

        if (state is ITuple tuple)
        {
            for (int index = 0; index < tuple.Length; index++)
            {
                if (ContainsCatalogProgress(tuple[index]))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
