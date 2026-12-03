// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ThumbnailBitmapStoreTests
{
    [Fact]
    public void StoreGetReturnsAndTouchesLeastRecentlyUsed()
    {
        using ThumbnailBitmapStore<string> store = new(3);
        Bitmap first = new(8, 8);
        Bitmap second = new(8, 8);
        Bitmap third = new(8, 8);
        Bitmap fourth = new(8, 8);
        store.Put("first", first);
        store.Put("second", second);
        store.Put("third", third);

        Assert.True(store.TryGet("first", out Bitmap? touched));
        Assert.Same(first, touched);

        store.Put("fourth", fourth);

        Assert.False(store.TryGet("second", out _));
        Assert.True(store.TryGet("first", out _));
        Assert.True(store.TryGet("third", out _));
        Assert.True(store.TryGet("fourth", out _));
        ThumbnailTestSupport.AssertDisposed(second);
    }

    [Fact]
    public void StoreEvictionDisposesOnlyTheEvictedBitmap()
    {
        using ThumbnailBitmapStore<string> store = new(2);
        Bitmap evicted = new(8, 8);
        Bitmap kept = new(8, 8);
        Bitmap added = new(8, 8);
        store.Put("evicted", evicted);
        store.Put("kept", kept);

        store.Put("added", added);

        ThumbnailTestSupport.AssertDisposed(evicted);
        ThumbnailTestSupport.AssertUsable(kept);
        ThumbnailTestSupport.AssertUsable(added);

        Bitmap duplicate = new(8, 8);
        store.Put("kept", duplicate);

        ThumbnailTestSupport.AssertDisposed(duplicate);
        ThumbnailTestSupport.AssertUsable(kept);

        store.Put("kept", kept);

        ThumbnailTestSupport.AssertUsable(kept);
    }

    [Fact]
    public void StoreClearAndDisposeReleaseEveryBitmap()
    {
        using ThumbnailBitmapStore<string> store = new(3);
        Bitmap first = new(8, 8);
        Bitmap second = new(8, 8);
        Bitmap third = new(8, 8);
        store.Put("first", first);
        store.Put("second", second);
        store.Put("third", third);

        store.Clear();

        ThumbnailTestSupport.AssertDisposed(first);
        ThumbnailTestSupport.AssertDisposed(second);
        ThumbnailTestSupport.AssertDisposed(third);
        Assert.False(store.TryGet("first", out _));

        Bitmap fourth = new(8, 8);
        Bitmap fifth = new(8, 8);
        store.Put("fourth", fourth);
        store.Put("fifth", fifth);

        store.Dispose();
        store.Dispose();

        ThumbnailTestSupport.AssertDisposed(fourth);
        ThumbnailTestSupport.AssertDisposed(fifth);
    }

    [Fact]
    public void StoreOffOwnerThreadAccessThrows()
    {
        using ThumbnailBitmapStore<string> store = new(2);
        Bitmap stored = new(8, 8);
        Bitmap incoming = new(8, 8);
        store.Put("stored", stored);
        Exception?[] observed = new Exception?[3];
        Thread thread = new(() =>
        {
            try
            {
                store.TryGet("stored", out _);
            }
            catch (Exception ex)
            {
                observed[0] = ex;
            }

            try
            {
                store.Put("incoming", incoming);
            }
            catch (Exception ex)
            {
                observed[1] = ex;
            }

            try
            {
                store.Clear();
            }
            catch (Exception ex)
            {
                observed[2] = ex;
            }
        });
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "off-owner probe did not finish");
        Assert.IsType<InvalidOperationException>(observed[0]);
        Assert.IsType<InvalidOperationException>(observed[1]);
        Assert.IsType<InvalidOperationException>(observed[2]);
        Assert.False(store.TryGet("incoming", out _));
        ThumbnailTestSupport.AssertUsable(stored);
        ThumbnailTestSupport.AssertUsable(incoming);
        incoming.Dispose();
    }

    [Fact]
    public void StoreOffOwnerDisposeThrowsWithoutReleasingBitmaps()
    {
        using ThumbnailBitmapStore<string> store = new(2);
        Bitmap stored = new(8, 8);
        store.Put("stored", stored);
        Exception? observed = null;
        Thread thread = new(() =>
        {
            try
            {
                store.Dispose();
            }
            catch (Exception ex)
            {
                observed = ex;
            }
        });
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "off-owner dispose did not finish");
        Assert.IsType<InvalidOperationException>(observed);
        Assert.True(store.TryGet("stored", out Bitmap? image));
        Assert.Same(stored, image);
        ThumbnailTestSupport.AssertUsable(stored);

        store.Dispose();

        ThumbnailTestSupport.AssertDisposed(stored);
    }
}
