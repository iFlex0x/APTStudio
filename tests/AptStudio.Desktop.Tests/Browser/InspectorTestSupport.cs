// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Tests.Browser;

internal sealed class PreviewDecodeCall
{
    private readonly TaskCompletionSource _started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Bitmap? _bitmap;

    public PreviewDecodeCall(CancellationToken token) => Token = token;

    public CancellationToken Token { get; }

    public Task Started => _started.Task;

    public Bitmap? Bitmap => Volatile.Read(ref _bitmap);

    public void Release() => _release.TrySetResult();

    internal void MarkStarted() => _started.TrySetResult();

    internal void WaitForRelease()
    {
        // A failure bound only; the test synchronization is the release call itself.
        if (!_release.Task.Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException("blocking preview decode was not released");
        }
    }

    internal Bitmap CreateBitmap(int width, int height)
    {
        Bitmap bitmap = new(width, height);
        Volatile.Write(ref _bitmap, bitmap);
        return bitmap;
    }
}

internal sealed class PreviewDecodeQueue
{
    private readonly object _gate = new();
    private readonly List<PreviewDecodeCall> _calls = new();
    private Exception? _error;

    public bool AutoRelease { get; set; } = true;

    public Exception? Error
    {
        get
        {
            lock (_gate)
            {
                return _error;
            }
        }

        set
        {
            lock (_gate)
            {
                _error = value;
            }
        }
    }

    public int Calls
    {
        get
        {
            lock (_gate)
            {
                return _calls.Count;
            }
        }
    }

    public PreviewDecodeCall Call(int index)
    {
        lock (_gate)
        {
            return _calls[index];
        }
    }

    public bool WaitForCalls(int count) =>
        SpinWait.SpinUntil(() => Calls >= count, TimeSpan.FromSeconds(10));

    public (Bitmap Bitmap, int Width, int Height) Decode(
        TextureEntry texture,
        int mip,
        CancellationToken token)
    {
        PreviewDecodeCall call = new(token);
        lock (_gate)
        {
            _calls.Add(call);
        }

        call.MarkStarted();
        if (!AutoRelease)
        {
            call.WaitForRelease();
        }

        if (Error is { } error)
        {
            throw error;
        }

        Bitmap bitmap = call.CreateBitmap(4, 4);
        return (bitmap, 4, 4);
    }
}
