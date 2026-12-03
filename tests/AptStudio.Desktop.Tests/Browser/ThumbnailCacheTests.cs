// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Drawing.Imaging;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ThumbnailCacheTests
{
    [Fact]
    public void ThumbnailMipUsesASmallMip()
    {
        Assert.Equal(6, ThumbnailCache.ThumbnailMip(Head(2048, 12)));
        Assert.Equal(1, ThumbnailCache.ThumbnailMip(Head(64, 2)));
        Assert.Equal(0, ThumbnailCache.ThumbnailMip(Head(16, 1)));
    }

    [Fact]
    public void MissingThumbnailReturnsPlaceholderWithoutDecoding()
    {
        using OwnerSynchronizationContext owner = new();
        using ThumbnailCache cache = new();
        TextureEntry texture = new(
            "missing.DPC",
            new DpcEntry(0, BitmapHead.ClassHash, 0, 0, BitmapHead.HeaderSize, 0, 0, 0, 0),
            Head(512, 10));

        Bitmap image = cache.GetCached(texture);

        Assert.Equal(32, image.Width);
        Assert.Equal(32, image.Height);
    }

    [Fact]
    public void ThumbnailCacheDisposesPlaceholderWhenGraphicsConstructionFails()
    {
        using OwnerSynchronizationContext owner = new();
        int requestedWidth = 0;
        int requestedHeight = 0;
        using Bitmap indexed = new(32, 32, PixelFormat.Format8bppIndexed);

        // Graphics.FromImage rejects an indexed bitmap, so placeholder construction fails after
        // the factory allocated the bitmap. The cache must dispose it and keep the exception.
        Assert.Throws<ArgumentException>(() => new ThumbnailCache(
            _ => new Bitmap(32, 32),
            (width, height) =>
            {
                requestedWidth = width;
                requestedHeight = height;
                return indexed;
            }));

        Assert.Equal(32, requestedWidth);
        Assert.Equal(32, requestedHeight);
        ThumbnailTestSupport.AssertDisposed(indexed);
    }

    [Fact]
    public void ThumbnailCachePublishesOnlyThroughTheOwnerPump()
    {
        using OwnerSynchronizationContext owner = new();
        BlockingDecode decode = new();
        using ThumbnailCache cache = new(decode.Decode);
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        TextureEntry texture = Texture("pump.DPC", 1);

        cache.SetVisible([texture]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(decode.Started, TimeSpan.FromSeconds(10)),
            "decode did not start");
        Assert.Same(cache.Placeholder, cache.GetCached(texture));
        Assert.Equal(0, owner.Context.PostCount);

        decode.Release();
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        Assert.Same(cache.Placeholder, cache.GetCached(texture));

        owner.Context.PumpAll();

        Assert.Same(decode.Bitmap, cache.GetCached(texture));
        Assert.Equal(1, ready);
        cache.Dispose();
        ThumbnailTestSupport.AssertDisposed(cache.Placeholder);
        Assert.Throws<ObjectDisposedException>(() => cache.GetCached(texture));
        Assert.Throws<ObjectDisposedException>(() => cache.SetVisible([texture]));
        Assert.Throws<ObjectDisposedException>(() => cache.Reset());
    }

    [Fact]
    public void ThumbnailCacheRetriesDrainAfterPostFailure()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? first = null;
        Bitmap? second = null;
        int calls = 0;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap image = new(32, 32);
            if (Interlocked.Increment(ref calls) == 1)
            {
                Volatile.Write(ref first, image);
            }
            else
            {
                Volatile.Write(ref second, image);
            }

            return image;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        TextureEntry firstTexture = Texture("retry-first.DPC", 1);
        TextureEntry secondTexture = Texture("retry-second.DPC", 2);
        owner.Context.FailNextPost();

        cache.SetVisible([firstTexture]);
        Assert.True(
            owner.Context.WaitForFailedPost(1, TimeSpan.FromSeconds(10)),
            "first drain post did not fail");
        cache.SetVisible([secondTexture]);
        Assert.True(
            owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)),
            "second completion did not retry the drain");
        Assert.True(
            SpinWait.SpinUntil(
                () => cache.CompletedCountForTest == 2,
                TimeSpan.FromSeconds(10)),
            "both completions did not queue before the pump");

        owner.Context.PumpAll();

        Assert.Same(first, cache.GetCached(firstTexture));
        Assert.Same(second, cache.GetCached(secondTexture));
        Assert.Equal(1, ready);
    }

    [Fact]
    public void ThumbnailCacheCoalescesCompletionsIntoOneDrain()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? first = null;
        Bitmap? second = null;
        int decodes = 0;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap image = new(32, 32);
            if (Interlocked.Increment(ref decodes) == 1)
            {
                Volatile.Write(ref first, image);
            }
            else
            {
                Volatile.Write(ref second, image);
            }

            return image;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        TextureEntry firstTexture = Texture("first.DPC", 1);
        TextureEntry secondTexture = Texture("second.DPC", 2);

        cache.SetVisible([firstTexture, secondTexture]);
        Assert.True(
            SpinWait.SpinUntil(
                () => cache.CompletedCountForTest == 2,
                TimeSpan.FromSeconds(10)),
            "worker did not finish both decodes");
        Assert.Equal(2, Volatile.Read(ref decodes));
        Assert.Equal(1, owner.Context.PostCount);

        owner.Context.PumpAll();

        Assert.Same(first, cache.GetCached(firstTexture));
        Assert.Same(second, cache.GetCached(secondTexture));
        Assert.Equal(1, ready);
    }

    [Fact]
    public void ThumbnailCacheDisposeReleasesCompletedAndPublishedImages()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? published = null;
        Bitmap? completed = null;
        int calls = 0;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap image = new(32, 32);
            if (Interlocked.Increment(ref calls) == 1)
            {
                Volatile.Write(ref published, image);
            }
            else
            {
                Volatile.Write(ref completed, image);
            }

            return image;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        TextureEntry publishedTexture = Texture("published.DPC", 1);
        TextureEntry completedTexture = Texture("completed.DPC", 2);

        cache.SetVisible([publishedTexture]);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "first drain was not posted");
        owner.Context.PumpAll();
        Assert.Same(published, cache.GetCached(publishedTexture));

        cache.SetVisible([completedTexture]);
        Assert.True(owner.Context.WaitForPost(2, TimeSpan.FromSeconds(10)), "second drain was not posted");

        cache.Dispose();

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(published, "published image was not created"));
        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(completed, "completed image was not created"));
        owner.Context.PumpAll();
        Assert.Equal(1, ready);
        Assert.Throws<ObjectDisposedException>(() => cache.GetCached(publishedTexture));
        cache.Dispose();
    }

    [Fact]
    public void ThumbnailCacheOffOwnerAccessThrows()
    {
        using OwnerSynchronizationContext owner = new();
        using ThumbnailCache cache = new(_ => new Bitmap(32, 32));
        TextureEntry publishedTexture = Texture("owned.DPC", 1);
        TextureEntry offOwnerTexture = Texture("off-owner.DPC", 2);
        cache.SetVisible([publishedTexture]);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        owner.Context.PumpAll();
        Bitmap cached = cache.GetCached(publishedTexture);
        Assert.NotSame(cache.Placeholder, cached);
        Exception?[] observed = new Exception?[4];
        Thread thread = new(() =>
        {
            try
            {
                cache.GetCached(offOwnerTexture);
            }
            catch (Exception ex)
            {
                observed[0] = ex;
            }

            try
            {
                cache.SetVisible([offOwnerTexture]);
            }
            catch (Exception ex)
            {
                observed[1] = ex;
            }

            try
            {
                cache.ClearVisible();
            }
            catch (Exception ex)
            {
                observed[2] = ex;
            }

            try
            {
                cache.Reset();
            }
            catch (Exception ex)
            {
                observed[3] = ex;
            }
        });
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "off-owner probe did not finish");
        for (int index = 0; index < observed.Length; index++)
        {
            Assert.IsType<InvalidOperationException>(observed[index]);
        }

        Assert.Same(cached, cache.GetCached(publishedTexture));
        Assert.Same(cache.Placeholder, cache.GetCached(offOwnerTexture));
        ThumbnailTestSupport.AssertUsable(cached);
        ThumbnailTestSupport.AssertUsable(cache.Placeholder);
    }

    [Fact]
    public void ThumbnailCacheOffOwnerDisposeThrowsWithoutMutation()
    {
        using OwnerSynchronizationContext owner = new();
        using ThumbnailCache cache = new(_ => new Bitmap(32, 32));
        TextureEntry texture = Texture("dispose-owner.DPC", 1);
        cache.SetVisible([texture]);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        owner.Context.PumpAll();
        Bitmap cached = cache.GetCached(texture);
        Exception? observed = null;
        Thread thread = new(() =>
        {
            try
            {
                cache.Dispose();
            }
            catch (Exception ex)
            {
                observed = ex;
            }
        });
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "off-owner dispose did not finish");
        Assert.IsType<InvalidOperationException>(observed);
        Assert.Same(cached, cache.GetCached(texture));
        ThumbnailTestSupport.AssertUsable(cached);
        ThumbnailTestSupport.AssertUsable(cache.Placeholder);
    }

    [Fact]
    public void ThumbnailCacheDisposeWhileDecodingReturnsAndTransfersCleanup()
    {
        using OwnerSynchronizationContext owner = new();
        BlockingDecode decode = new();
        ThumbnailCache cache = new(decode.Decode);
        TextureEntry texture = Texture("dispose.DPC", 1);
        cache.SetVisible([texture]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(decode.Started, TimeSpan.FromSeconds(10)),
            "decode did not start");

        Exception? offOwner = null;
        Thread thread = new(() =>
        {
            try
            {
                cache.Dispose();
            }
            catch (Exception ex)
            {
                offOwner = ex;
            }
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "off-owner dispose did not finish");
        Assert.IsType<InvalidOperationException>(offOwner);

        cache.Dispose();
        Assert.False(cache.WorkerCompletion.IsCompleted);
        Assert.Throws<ObjectDisposedException>(() => cache.GetCached(texture));
        cache.Dispose();

        decode.Release();
        Assert.True(
            SpinWait.SpinUntil(() => cache.WorkerCompletion.IsCompleted, TimeSpan.FromSeconds(10)),
            "worker did not exit after the decode was released");
        Assert.Null(cache.WorkerFault);
        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(decode.Bitmap, "decode bitmap was not created"));
    }

    [Fact]
    public void ThumbnailCacheLateResultAfterDisposeIsDiscarded()
    {
        using OwnerSynchronizationContext owner = new();
        BlockingDecode decode = new();
        using ThumbnailCache cache = new(decode.Decode);
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        TextureEntry texture = Texture("late.DPC", 1);

        cache.SetVisible([texture]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(decode.Started, TimeSpan.FromSeconds(10)),
            "decode did not start");
        decode.Release();
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        Bitmap image = ThumbnailTestSupport.RequireBitmap(
            decode.Bitmap, "decode bitmap was not created");
        ThumbnailTestSupport.AssertUsable(image);

        cache.Dispose();

        ThumbnailTestSupport.AssertDisposed(image);
        owner.Context.PumpAll();
        Assert.Equal(0, ready);
        Assert.True(
            SpinWait.SpinUntil(() => cache.WorkerCompletion.IsCompleted, TimeSpan.FromSeconds(10)),
            "worker did not exit after dispose");
        Assert.Null(cache.WorkerFault);
    }

    [Fact]
    public void ThumbnailCacheWorkerFaultIsObservedAndTerminal()
    {
        using OwnerSynchronizationContext owner = new();
        int calls = 0;
        using ThumbnailCache cache = new(_ =>
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("thumbnail decode exploded");
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        TextureEntry first = Texture("fault-first.DPC", 1);
        TextureEntry second = Texture("fault-second.DPC", 2);

        cache.SetVisible([first]);

        Assert.True(
            SpinWait.SpinUntil(() => cache.WorkerFault is not null, TimeSpan.FromSeconds(10)),
            "worker fault was not observed");
        Assert.Contains("thumbnail decode exploded", cache.WorkerFault!.Message);
        Assert.True(cache.IsIdle);
        Assert.Equal(0, ready);

        cache.SetVisible([second]);
        Assert.Equal(1, Volatile.Read(ref calls));

        cache.Dispose();
        cache.Dispose();
    }

    [Fact]
    public void TextureVisibleSetReplacesStaleQueuedRequests()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        Dictionary<string, Bitmap> images = new(StringComparer.Ordinal);
        Dictionary<string, int> decodes = new(StringComparer.Ordinal);
        using ThumbnailCache cache = new(texture =>
        {
            Bitmap image = new(32, 32);
            int count;
            lock (images)
            {
                images[texture.ArchivePath] = image;
                count = decodes[texture.ArchivePath] =
                    decodes.GetValueOrDefault(texture.ArchivePath) + 1;
            }

            if (texture.ArchivePath == "stale-a.DPC" && count == 1)
            {
                started.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            }

            return image;
        });
        TextureEntry first = Texture("stale-a.DPC", 1);
        TextureEntry stale = Texture("stale-b.DPC", 2);
        TextureEntry current = Texture("stale-c.DPC", 3);

        cache.SetVisible([first, stale]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(started.Task, TimeSpan.FromSeconds(10)),
            "first decode did not start");
        cache.SetVisible([current]);
        release.TrySetResult();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !ReferenceEquals(cache.GetCached(current), cache.Placeholder),
            "current thumbnail was not published");

        Assert.Equal(1, Decodes(decodes, "stale-a.DPC"));
        Assert.Equal(0, Decodes(decodes, "stale-b.DPC"));
        Assert.Equal(1, Decodes(decodes, "stale-c.DPC"));
        Assert.Same(Image(images, "stale-a.DPC"), cache.GetCached(first));
        Assert.Same(cache.Placeholder, cache.GetCached(stale));
        Assert.Same(Image(images, "stale-c.DPC"), cache.GetCached(current));
    }

    [Fact]
    public void TextureDuplicateVisibleRowsDecodeOnce()
    {
        TextureEntry texture = Texture("duplicate.DPC", 1);
        using (OwnerSynchronizationContext owner = new())
        {
            BlockingDecode decode = new();
            using ThumbnailCache cache = new(decode.Decode);
            cache.SetVisible([texture, texture]);
            Assert.True(
                ThumbnailTestSupport.WaitForStart(decode.Started, TimeSpan.FromSeconds(10)),
                "duplicate decode did not start");
            decode.Release();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => cache.IsIdle,
                "worker did not drain the duplicate visible set");

            Assert.Equal(1, decode.Calls);
            Assert.Same(decode.Bitmap, cache.GetCached(texture));
        }

        using (OwnerSynchronizationContext owner = new())
        {
            BlockingDecode decode = new();
            using ThumbnailCache cache = new(decode.Decode);
            cache.SetVisible([texture]);
            Assert.True(
                ThumbnailTestSupport.WaitForStart(decode.Started, TimeSpan.FromSeconds(10)),
                "pending decode did not start");
            cache.SetVisible([texture]);
            decode.Release();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => cache.IsIdle,
                "worker did not settle after the pending decode");

            Assert.Equal(1, decode.Calls);
            Assert.Same(decode.Bitmap, cache.GetCached(texture));
        }
    }

    [Fact]
    public void FailedTextureRetriesOnceThenSuppressesUntilReset()
    {
        using OwnerSynchronizationContext owner = new();
        int calls = 0;
        Bitmap? recovered = null;
        using ThumbnailCache cache = new(_ =>
        {
            if (Interlocked.Increment(ref calls) <= 2)
            {
                throw new InvalidDataException("broken texture");
            }

            Bitmap image = new(32, 32);
            Volatile.Write(ref recovered, image);
            return image;
        });
        TextureEntry texture = Texture("failed.DPC", 1);

        // The first failure is transient: the next visible pass retries the key.
        cache.SetVisible([texture]);
        Assert.True(
            SpinWait.SpinUntil(() => cache.IsIdle, TimeSpan.FromSeconds(10)),
            "worker did not settle after the first failure");
        Assert.Equal(1, Volatile.Read(ref calls));

        // The second consecutive failure suppresses the key for later visible passes.
        cache.SetVisible([texture]);
        Assert.True(
            SpinWait.SpinUntil(() => cache.IsIdle, TimeSpan.FromSeconds(10)),
            "worker did not settle after the second failure");
        cache.SetVisible([texture]);
        Assert.True(cache.IsIdle);
        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.Same(cache.Placeholder, cache.GetCached(texture));

        cache.Reset();
        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => ReferenceEquals(cache.GetCached(texture), Volatile.Read(ref recovered)),
            "recovered thumbnail was not published");

        Assert.Equal(3, Volatile.Read(ref calls));
        Assert.Same(recovered, cache.GetCached(texture));
    }

    [Fact]
    public void TextureResetDisposesPublishedAndDiscardsInFlight()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource inFlightDisposed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        Bitmap? first = null;
        Bitmap? second = null;
        Bitmap? replacement = null;
        int firstDecodes = 0;
        using ThumbnailCache cache = new(texture =>
        {
            if (texture.ArchivePath == "reset-b.DPC")
            {
                started.TrySetResult();
                release.Task.GetAwaiter().GetResult();
                Bitmap image = new(32, 32);
                Volatile.Write(ref second, image);
                return image;
            }

            Bitmap decoded = new(32, 32);
            if (Interlocked.Increment(ref firstDecodes) == 1)
            {
                Volatile.Write(ref first, decoded);
            }
            else
            {
                Volatile.Write(ref replacement, decoded);
            }

            return decoded;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        cache.ProducerImageDisposedForTest = image =>
        {
            if (ReferenceEquals(image, Volatile.Read(ref second)))
            {
                inFlightDisposed.TrySetResult();
            }
        };
        TextureEntry published = Texture("reset-a.DPC", 1);
        TextureEntry inFlight = Texture("reset-b.DPC", 2);

        cache.SetVisible([published]);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "first drain was not posted");
        owner.Context.PumpAll();
        Bitmap publishedImage = ThumbnailTestSupport.RequireBitmap(
            first, "first image was not decoded");
        Assert.Same(publishedImage, cache.GetCached(published));

        cache.SetVisible([inFlight]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(started.Task, TimeSpan.FromSeconds(10)),
            "in-flight decode did not start");

        cache.Reset();

        Assert.False(cache.IsIdle);
        ThumbnailTestSupport.AssertDisposed(publishedImage);
        Assert.Same(cache.Placeholder, cache.GetCached(published));

        release.TrySetResult();
        Assert.True(
            SpinWait.SpinUntil(
                () => inFlightDisposed.Task.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "late image was not disposed by the producer");
        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(
                Volatile.Read(ref second), "in-flight image was not decoded"));
        Assert.True(cache.IsIdle);
        owner.Context.PumpAll();
        Assert.Equal(1, ready);
        Assert.Same(cache.Placeholder, cache.GetCached(inFlight));

        cache.SetVisible([published]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => ReferenceEquals(cache.GetCached(published), Volatile.Read(ref replacement)),
            "replacement image was not published");
        Assert.NotSame(publishedImage, cache.GetCached(published));
        Assert.Equal(2, Volatile.Read(ref firstDecodes));
    }

    [Fact]
    public void WorkerFaultWithQueuedVisibleSetLeavesNoStrandedWork()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using ThumbnailCache cache = new(_ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                started.TrySetResult();
                release.Task.GetAwaiter().GetResult();
                throw new InvalidOperationException("fault after the visible set was accepted");
            }

            return new Bitmap(32, 32);
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        TextureEntry blocked = Texture("fault-blocked.DPC", 1);
        TextureEntry queued = Texture("fault-queued.DPC", 2);
        TextureEntry afterFault = Texture("fault-after.DPC", 3);

        cache.SetVisible([blocked, queued]);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(started.Task, TimeSpan.FromSeconds(10)),
            "blocked decode did not start");

        // The fault lands while `queued` is already part of the visible set accepted by the worker.
        // The worker fault boundary must clear it in the same state transition that records the
        // fault, so no entry can outlive the check that accepted it.
        release.TrySetResult();
        Assert.True(
            SpinWait.SpinUntil(() => cache.WorkerFault is not null, TimeSpan.FromSeconds(10)),
            "worker fault was not observed");
        Assert.True(
            SpinWait.SpinUntil(() => cache.IsIdle, TimeSpan.FromSeconds(10)),
            "worker fault left a stranded visible entry");
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Same(cache.Placeholder, cache.GetCached(queued));

        // A fault observed before the next SetVisible is atomic with the enqueue: nothing is
        // accepted and IsIdle stays true.
        cache.SetVisible([afterFault]);
        Assert.True(cache.IsIdle);
        Assert.Equal(1, Volatile.Read(ref calls));

        owner.Context.PumpAll();
        Assert.Equal(0, ready);
        Assert.Same(cache.Placeholder, cache.GetCached(afterFault));
    }

    [Fact]
    public void TextureCompletedDecodeIsNotRequeuedBeforePump()
    {
        using OwnerSynchronizationContext owner = new();
        int calls = 0;
        Bitmap? first = null;
        using ThumbnailCache cache = new(_ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                Bitmap image = new(32, 32);
                Volatile.Write(ref first, image);
                return image;
            }

            throw new InvalidDataException("completed key was requeued");
        });
        TextureEntry texture = Texture("completed.DPC", 1);

        cache.SetVisible([texture]);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => cache.IsIdle,
            "completed key was requeued before the drain");

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Same(first, cache.GetCached(texture));
        Assert.Equal(0, cache.FailureCountForTest);
    }

    [Fact]
    public void CompletedTextureRetriesAFailedDrainOnTheNextVisiblePass()
    {
        using OwnerSynchronizationContext owner = new();
        int calls = 0;
        Bitmap? image = null;
        using ThumbnailCache cache = new(_ =>
        {
            Interlocked.Increment(ref calls);
            Bitmap decoded = new(32, 32);
            Volatile.Write(ref image, decoded);
            return decoded;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        TextureEntry texture = Texture("drain-retry.DPC", 1);

        owner.Context.FailNextPost();
        cache.SetVisible([texture]);
        Assert.True(
            owner.Context.WaitForFailedPost(1, TimeSpan.FromSeconds(10)),
            "first drain post did not fail");
        Assert.Equal(0, owner.Context.PostCount);
        Assert.Same(cache.Placeholder, cache.GetCached(texture));
        Assert.False(cache.IsIdle);
        Assert.True(
            SpinWait.SpinUntil(
                () => !cache.DrainPostedForTest,
                TimeSpan.FromSeconds(10)),
            "failed drain did not clear the posted flag");

        cache.SetVisible([texture]);
        Assert.True(
            owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)),
            "visible pass did not retry the drain");
        owner.Context.PumpAll();

        Assert.Same(image, cache.GetCached(texture));
        Assert.Equal(1, ready);
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.True(cache.IsIdle);
    }

    [Fact]
    public void TextureResetBeforePumpDisposesCompletedImage()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? completed = null;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap image = new(32, 32);
            Volatile.Write(ref completed, image);
            return image;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        TextureEntry texture = Texture("reset-completed.DPC", 1);

        cache.SetVisible([texture]);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        Bitmap image = ThumbnailTestSupport.RequireBitmap(
            Volatile.Read(ref completed), "completed image was not created.");

        cache.Reset();

        ThumbnailTestSupport.AssertDisposed(image);
        Assert.Same(cache.Placeholder, cache.GetCached(texture));
        Assert.True(cache.IsIdle);
        owner.Context.PumpAll();
        Assert.Equal(0, ready);
    }

    [Fact]
    public void TextureVisibleSetIsBoundedTo256()
    {
        using OwnerSynchronizationContext owner = new();
        int decodes = 0;
        List<string> decodedPaths = new();
        using ThumbnailCache cache = new(texture =>
        {
            Interlocked.Increment(ref decodes);
            lock (decodedPaths)
            {
                decodedPaths.Add(texture.ArchivePath);
            }

            return null;
        });
        List<TextureEntry> textures = new();
        for (int index = 0; index < 1000; index++)
        {
            textures.Add(Texture($"cap-{index}.DPC", index + 1));
        }

        cache.SetVisible(textures);
        Assert.True(
            SpinWait.SpinUntil(() => cache.IsIdle, TimeSpan.FromSeconds(20)),
            "worker did not drain the bounded visible set");

        Assert.Equal(256, Volatile.Read(ref decodes));
        lock (decodedPaths)
        {
            Assert.Equal(
                textures.Take(256).Select(texture => texture.ArchivePath),
                decodedPaths);
        }
    }

    [Fact]
    public void TextureKeysIncludeArchiveAndBodyOffset()
    {
        using OwnerSynchronizationContext owner = new();
        Dictionary<string, int> decodes = new(StringComparer.Ordinal);
        using ThumbnailCache cache = new(texture =>
        {
            string key = $"{texture.ArchivePath}|{texture.Row.BodyOffset}";
            lock (decodes)
            {
                decodes[key] = decodes.GetValueOrDefault(key) + 1;
            }

            return new Bitmap(32, 32);
        });
        TextureEntry first = Texture("keys.DPC", 1);
        TextureEntry second = Texture("keys.DPC", 2);
        TextureEntry third = Texture("other.DPC", 1);

        cache.SetVisible([first, second, third]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => cache.IsIdle,
            "worker did not drain the distinct key set");
        lock (decodes)
        {
            Assert.Equal(3, decodes.Count);
            Assert.All(decodes.Values, count => Assert.Equal(1, count));
        }
    }

    [Fact]
    public void PublishedThumbnailKeyIncludesRevision()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryBodyFile file = new(8);
        SourceRevision firstRevision = file.CaptureRevision();
        int decodes = 0;
        Bitmap? firstImage = null;
        Bitmap? secondImage = null;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap image = new(32, 32);
            if (Interlocked.Increment(ref decodes) == 1)
            {
                Volatile.Write(ref firstImage, image);
            }
            else
            {
                Volatile.Write(ref secondImage, image);
            }

            return image;
        });
        TextureEntry first = Texture(file.Path, 1, revision: firstRevision);

        cache.SetVisible([first]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the first revision was not decoded");
        Assert.Equal(1, Volatile.Read(ref decodes));
        Assert.Same(firstImage, cache.GetCached(first));

        // The source has to stay current for the pass that decodes it; capture the second revision
        // only after the first pass completes.
        file.Resize(9);
        SourceRevision secondRevision = file.CaptureRevision();
        TextureEntry second = Texture(file.Path, 1, revision: secondRevision);

        cache.SetVisible([second]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the second revision was not decoded");
        Assert.Equal(2, Volatile.Read(ref decodes));
        Assert.Same(secondImage, cache.GetCached(second));
        Assert.NotSame(firstImage, secondImage);

        // The same revision is a cache hit: no third decode and the published bitmap is reused.
        cache.SetVisible([second]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the same-revision pass did not settle");
        Assert.Equal(2, Volatile.Read(ref decodes));
        Assert.Same(secondImage, cache.GetCached(second));
    }

    [Fact]
    public void ChangedHeadMetadataWithSameRevisionDoesNotReusePublishedThumbnail()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryBodyFile file = new(8);
        SourceRevision revision = file.CaptureRevision();
        int decodes = 0;
        Bitmap? first = null;
        Bitmap? second = null;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap image = new(32, 32);
            if (Interlocked.Increment(ref decodes) == 1)
            {
                Volatile.Write(ref first, image);
            }
            else
            {
                Volatile.Write(ref second, image);
            }

            return image;
        });
        TextureEntry narrow = Texture(file.Path, 1, Head(64, 2), revision);
        TextureEntry wide = Texture(file.Path, 1, Head(128, 2), revision);

        cache.SetVisible([narrow]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the narrow head was not decoded");
        cache.SetVisible([wide]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the wide head was not decoded");

        Assert.Equal(2, Volatile.Read(ref decodes));
        Assert.Same(first, cache.GetCached(narrow));
        Assert.Same(second, cache.GetCached(wide));
        Assert.NotSame(first, second);
    }

    [Fact]
    public void NullRevisionSameKeyReuseIsBestEffortDisplayOnly()
    {
        using OwnerSynchronizationContext owner = new();
        int decodes = 0;
        using ThumbnailCache cache = new(_ =>
        {
            Interlocked.Increment(ref decodes);
            return new Bitmap(32, 32);
        });
        TextureEntry texture = Texture("null-best-effort.DPC", 1, revision: null);

        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the null revision was not decoded");
        Bitmap first = cache.GetCached(texture);
        Assert.Equal(1, Volatile.Read(ref decodes));

        // Null-to-null reuse is display caching inside one catalog generation, not verified reuse.
        Assert.False(TextureSource.IsVerifiedCurrent(texture));
        Assert.Equal(TextureSourceState.Unverified, TextureSource.Classify(texture));
        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the null-revision pass did not settle");
        Assert.Equal(1, Volatile.Read(ref decodes));
        Assert.Same(first, cache.GetCached(texture));

        cache.Reset();
        ThumbnailTestSupport.AssertDisposed(first);
        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !ReferenceEquals(cache.GetCached(texture), cache.Placeholder),
            "the null revision was not decoded after reset");
        Assert.Equal(2, Volatile.Read(ref decodes));
        Assert.NotSame(first, cache.GetCached(texture));
    }

    [Fact]
    public void ChangedSourceBeforeDecodeIsAPerItemFailure()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryBodyFile file = new(8);
        SourceRevision revision = file.CaptureRevision();
        file.Resize(9);
        int decodes = 0;
        using ThumbnailCache cache = new(_ =>
        {
            Interlocked.Increment(ref decodes);
            return new Bitmap(32, 32);
        });
        TextureEntry texture = Texture(file.Path, 1, revision: revision);

        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the changed source was not settled");

        Assert.Equal(0, Volatile.Read(ref decodes));
        Assert.Equal(1, cache.FailureCountForTest);
        Assert.Null(cache.Fault);
        Assert.Same(cache.Placeholder, cache.GetCached(texture));
    }

    [Fact]
    public void ChangedSourceDuringDecodeIsNotPublishedAndBitmapIsDisposed()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryBodyFile file = new(8);
        SourceRevision revision = file.CaptureRevision();
        Bitmap? decoded = null;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap image = new(32, 32);
            Volatile.Write(ref decoded, image);
            // Change the source after the pre-decode check but before the post-decode check.
            file.Resize(9);
            return image;
        });
        TextureEntry texture = Texture(file.Path, 1, revision: revision);

        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the changed-during-decode item did not settle");

        Bitmap image = ThumbnailTestSupport.RequireBitmap(
            decoded, "the decoder did not return a bitmap");
        ThumbnailTestSupport.AssertDisposed(image);
        Assert.Equal(1, cache.FailureCountForTest);
        Assert.Null(cache.Fault);
        Assert.Same(cache.Placeholder, cache.GetCached(texture));
    }

    [Fact]
    public void DeletedSourceIsNotDecoded()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryBodyFile file = new(8);
        SourceRevision revision = file.CaptureRevision();
        file.Delete();
        int decodes = 0;
        using ThumbnailCache cache = new(_ =>
        {
            Interlocked.Increment(ref decodes);
            return new Bitmap(32, 32);
        });
        TextureEntry texture = Texture(file.Path, 1, revision: revision);

        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the deleted source was not settled");

        Assert.Equal(0, Volatile.Read(ref decodes));
        Assert.Equal(1, cache.FailureCountForTest);
        Assert.Null(cache.Fault);
        Assert.Same(cache.Placeholder, cache.GetCached(texture));
    }

    [Fact]
    public void SameRevisionIsReusedAcrossVisiblePasses()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryBodyFile file = new(8);
        SourceRevision revision = file.CaptureRevision();
        int decodes = 0;
        Bitmap? image = null;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap decoded = new(32, 32);
            Volatile.Write(ref image, decoded);
            Interlocked.Increment(ref decodes);
            return decoded;
        });
        TextureEntry texture = Texture(file.Path, 1, revision: revision);
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;

        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the first visible pass did not settle");
        Assert.Equal(1, Volatile.Read(ref decodes));

        cache.SetVisible([texture, texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the second visible pass did not settle");

        Assert.Equal(1, Volatile.Read(ref decodes));
        Assert.Same(image, cache.GetCached(texture));
        Assert.Equal(1, ready);
    }

    [Fact]
    public void NullRevisionIsBestEffortButDoesNotAuthorizeCapturedRevisionReuse()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryBodyFile file = new(8);
        SourceRevision revision = file.CaptureRevision();
        int decodes = 0;
        Bitmap? nullImage = null;
        Bitmap? capturedImage = null;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap image = new(32, 32);
            if (Interlocked.Increment(ref decodes) == 1)
            {
                Volatile.Write(ref nullImage, image);
            }
            else
            {
                Volatile.Write(ref capturedImage, image);
            }

            return image;
        });
        TextureEntry unverified = Texture(file.Path, 1, revision: null);
        TextureEntry captured = Texture(file.Path, 1, revision: revision);

        cache.SetVisible([unverified]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the null revision was not decoded");
        Assert.Equal(1, Volatile.Read(ref decodes));
        Assert.Same(nullImage, cache.GetCached(unverified));

        cache.SetVisible([captured]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the captured revision was not decoded");

        Assert.Equal(2, Volatile.Read(ref decodes));
        Assert.Same(capturedImage, cache.GetCached(captured));
        Assert.Same(nullImage, cache.GetCached(unverified));
    }

    [Fact]
    public void FailureSuppressionIsPerRevision()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryBodyFile file = new(8);
        SourceRevision staleRevision = file.CaptureRevision();
        file.Resize(9);
        SourceRevision currentRevision = file.CaptureRevision();
        int decodes = 0;
        Bitmap? current = null;
        using ThumbnailCache cache = new(_ =>
        {
            Bitmap image = new(32, 32);
            Volatile.Write(ref current, image);
            Interlocked.Increment(ref decodes);
            return image;
        });
        TextureEntry stale = Texture(file.Path, 1, revision: staleRevision);
        TextureEntry fresh = Texture(file.Path, 1, revision: currentRevision);

        // Two rejected attempts suppress the stale revision key.
        cache.SetVisible([stale]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the first stale attempt did not settle");
        Assert.Equal(1, cache.FailureCountForTest);
        cache.SetVisible([stale]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the second stale attempt did not settle");
        Assert.Equal(1, cache.FailureCountForTest);

        // A third pass is suppressed: no new attempt and no producer call.
        cache.SetVisible([stale]);
        Assert.True(cache.IsIdle);
        Assert.Equal(0, Volatile.Read(ref decodes));

        // The same path and offset with the current revision is a different key and still decodes.
        cache.SetVisible([fresh]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => ReferenceEquals(cache.GetCached(fresh), Volatile.Read(ref current)),
            "the current revision was suppressed with the stale key");

        Assert.Equal(1, Volatile.Read(ref decodes));
        Assert.Same(current, cache.GetCached(fresh));
    }

    [Fact]
    public void PublishedThumbnailSurvivesAChangedFileUntilReset()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryBodyFile file = new(8);
        SourceRevision revision = file.CaptureRevision();
        int decodes = 0;
        using ThumbnailCache cache = new(_ =>
        {
            Interlocked.Increment(ref decodes);
            return new Bitmap(32, 32);
        });
        TextureEntry texture = Texture(file.Path, 1, revision: revision);

        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the initial thumbnail was not published");
        Bitmap published = cache.GetCached(texture);
        Assert.NotSame(cache.Placeholder, published);

        // A file change with the entry revision unchanged never enters the producer: the published
        // key is a cache hit, so the post-decode check cannot see this path. Pin that limitation.
        file.Resize(9);
        cache.SetVisible([texture]);
        Assert.True(cache.IsIdle);
        Assert.Same(published, cache.GetCached(texture));
        Assert.Equal(1, Volatile.Read(ref decodes));

        cache.Reset();
        ThumbnailTestSupport.AssertDisposed(published);
        cache.SetVisible([texture]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => cache.IsIdle, "the post-reset pass did not settle");

        // The pre-decode revision gate rejects the changed source before the injected decoder, so
        // the released bitmap is replaced by the placeholder and no new decode occurs.
        Assert.Same(cache.Placeholder, cache.GetCached(texture));
        Assert.Equal(1, cache.FailureCountForTest);
        Assert.Equal(1, Volatile.Read(ref decodes));
    }

    private static int Decodes(Dictionary<string, int> decodes, string path)
    {
        lock (decodes)
        {
            return decodes.GetValueOrDefault(path);
        }
    }

    private static Bitmap Image(Dictionary<string, Bitmap> images, string path)
    {
        lock (images)
        {
            return images[path];
        }
    }

    private static TextureEntry Texture(
        string path,
        int bodyIndex,
        BitmapHead? head = null,
        SourceRevision? revision = null)
    {
        DpcEntry row = new(0, BitmapHead.ClassHash, 0, (uint)bodyIndex, 0, 0, 0, 0, 0);
        return new TextureEntry(path, row, head ?? Head(64, 2)) { Revision = revision };
    }

    private static BitmapHead Head(int width, int mips)
    {
        ushort key = 0x1B;
        TextureFormat format = TextureFormats.FromKey(key);
        return new BitmapHead(
            0,
            0,
            BitmapKind.Flat,
            width,
            width,
            1,
            mips,
            BitmapStorage.Raw,
            0,
            4,
            0,
            BitmapHead.LinkHeaderSize,
            key,
            format,
            BitmapHead.HeaderSize);
    }

    private sealed class TemporaryBodyFile : IDisposable
    {
        private readonly string _directory;

        public TemporaryBodyFile(int length)
        {
            _directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "aptstudio-thumbnail",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Path = System.IO.Path.Combine(_directory, "body.dpc");
            File.WriteAllBytes(Path, new byte[length]);
        }

        public string Path { get; }

        public SourceRevision CaptureRevision()
        {
            using FileStream stream = new(
                Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Assert.True(SourceRevision.TryCapture(stream, Path, out SourceRevision revision));
            return revision;
        }

        public void Resize(int length) => File.WriteAllBytes(Path, new byte[length]);

        public void Delete() => File.Delete(Path);

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
