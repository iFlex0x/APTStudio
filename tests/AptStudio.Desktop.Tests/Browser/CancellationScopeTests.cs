// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class CancellationScopeTests
{
    [Fact]
    public void ScopeDisposesSourceOnlyAfterLastRelease()
    {
        CancellationScope scope = new();
        scope.Retain();
        scope.Release();
        _ = scope.Token.WaitHandle;

        scope.Release();

        Assert.Throws<ObjectDisposedException>(() => _ = scope.Token.WaitHandle);
        Assert.Throws<ObjectDisposedException>(() => scope.Retain());
    }

    [Fact]
    public void ScopeCancelReachesARetainedChild()
    {
        CancellationScope scope = new();
        scope.Retain();
        using ManualResetEventSlim canceled = new();
        using CancellationTokenRegistration registration =
            scope.Token.Register(canceled.Set);
        Exception? observed = null;
        Thread thread = new(() =>
        {
            try
            {
                scope.Cancel();
            }
            catch (Exception ex)
            {
                observed = ex;
            }
        });
        thread.Start();

        Assert.True(canceled.Wait(TimeSpan.FromSeconds(10)), "cancel did not reach the child token");
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "cancel thread did not finish");
        Assert.Null(observed);

        scope.Release();
        scope.Release();
        Assert.Throws<ObjectDisposedException>(() => _ = scope.Token.WaitHandle);

        CancellationScope reverse = new();
        reverse.Retain();
        reverse.Cancel();
        reverse.Release();
        reverse.Release();
        Assert.Throws<ObjectDisposedException>(() => _ = reverse.Token.WaitHandle);
    }

    [Fact]
    public void ScopeReleaseMisuseThrows()
    {
        CancellationScope scope = new();
        scope.Release();

        Assert.Throws<InvalidOperationException>(scope.Release);
        Assert.Throws<ObjectDisposedException>(scope.Retain);

        scope.Cancel();
        Assert.False(scope.Token.IsCancellationRequested);
    }
}
