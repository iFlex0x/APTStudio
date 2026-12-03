// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Drawing.Imaging;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ModelThumbnailCacheTests
{
    [Fact]
    public void CatalogReplacementRejectsWorkStartedUnderTheOldCatalog()
    {
        using OwnerSynchronizationContext owner = new();
        BlockingRender render = new();
        using ModelThumbnailCache cache = new(render.Render);
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        AssetEntry skin = Entry(0x1234);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);

        Assert.True(
            ThumbnailTestSupport.WaitForStart(render.Started, TimeSpan.FromSeconds(10)),
            "render did not start");
        cache.SetCatalog(Catalog());
        render.Release();
        Assert.True(SpinWait.SpinUntil(() => cache.IsIdle, TimeSpan.FromSeconds(10)));
        owner.Context.PumpAll();

        Assert.Same(cache.Placeholder, cache.GetCached(skin, ThumbnailKind.Skin));
        Assert.Equal(0, ready);
    }

    [Fact]
    public void ClearingVisibleSkipsQueuedWork()
    {
        using OwnerSynchronizationContext owner = new();
        BlockingRender render = new();
        using ModelThumbnailCache cache = new(render.Render);
        AssetEntry first = Entry(0x1000);
        AssetEntry second = Entry(0x2000);
        cache.SetCatalog(Catalog());
        cache.SetVisible([first, second], ThumbnailKind.Skin);

        Assert.True(
            ThumbnailTestSupport.WaitForStart(render.Started, TimeSpan.FromSeconds(10)),
            "render did not start");
        cache.ClearVisible();
        render.Release();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => cache.IsIdle,
            "worker did not settle after clearing the visible set");
        owner.Context.PumpAll();

        Assert.Equal(1, render.Calls);
        Assert.Same(cache.Placeholder, cache.GetCached(second, ThumbnailKind.Skin));
    }

    [Fact]
    public void ReadyThumbnailSurvivesVisibleChanges()
    {
        using OwnerSynchronizationContext owner = new();
        int renders = 0;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Interlocked.Increment(ref renders);
            return new Bitmap(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
        });
        AssetEntry skin = Entry(0x3000);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);

        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !ReferenceEquals(cache.GetCached(skin, ThumbnailKind.Skin), cache.Placeholder),
            "thumbnail was not published");
        Bitmap image = cache.GetCached(skin, ThumbnailKind.Skin);
        cache.ClearVisible();
        cache.SetVisible([skin], ThumbnailKind.Skin);

        Assert.Same(image, cache.GetCached(skin, ThumbnailKind.Skin));
        Assert.Equal(1, renders);
    }

    [Fact]
    public void CatalogReplacementClearsReadyThumbnails()
    {
        using OwnerSynchronizationContext owner = new();
        using ModelThumbnailCache cache = new((_, _, _) =>
            new Bitmap(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize));
        AssetEntry skin = Entry(0x5000);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);

        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !ReferenceEquals(cache.GetCached(skin, ThumbnailKind.Skin), cache.Placeholder),
            "thumbnail was not published");
        Assert.NotSame(cache.Placeholder, cache.GetCached(skin, ThumbnailKind.Skin));

        cache.SetCatalog(Catalog());

        Assert.Same(cache.Placeholder, cache.GetCached(skin, ThumbnailKind.Skin));
    }

    [Fact]
    public void UnavailableBodiesAreNotQueuedOrRendered()
    {
        using OwnerSynchronizationContext owner = new();
        int renders = 0;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Interlocked.Increment(ref renders);
            return new Bitmap(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
        });
        AssetEntry unavailableMesh = Entry(0x9000) with
        {
            BodyError = "COMMON.DPC is missing.",
        };
        AssetEntry unavailableSkin = Entry(0x9001) with
        {
            BodyError = "COMMON.DPC is missing.",
        };
        AssetEntry availableSkin = Entry(0x9002);
        cache.SetCatalog(Catalog());

        Assert.Equal(0, cache.SetVisible([unavailableMesh], ThumbnailKind.Mesh));
        Assert.Equal(0, cache.SetVisible([unavailableSkin], ThumbnailKind.Skin));
        Assert.Equal(1, cache.SetVisible([availableSkin], ThumbnailKind.Skin));

        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !ReferenceEquals(
                cache.GetCached(availableSkin, ThumbnailKind.Skin), cache.Placeholder),
            "the available thumbnail was not published");
        Assert.Equal(1, Volatile.Read(ref renders));
        Assert.Same(cache.Placeholder, cache.GetCached(unavailableMesh, ThumbnailKind.Mesh));
        Assert.Same(cache.Placeholder, cache.GetCached(unavailableSkin, ThumbnailKind.Skin));
    }

    [Fact]
    public void KindKeepsThumbnailsApart()
    {
        using OwnerSynchronizationContext owner = new();
        using ModelThumbnailCache cache = new((_, _, _) =>
            new Bitmap(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize));
        AssetEntry entry = Entry(0x4000);
        cache.SetCatalog(Catalog());
        cache.SetVisible([entry], ThumbnailKind.Skin);

        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !ReferenceEquals(cache.GetCached(entry, ThumbnailKind.Skin), cache.Placeholder),
            "thumbnail was not published");
        Assert.Same(cache.Placeholder, cache.GetCached(entry, ThumbnailKind.Mesh));
    }

    [Fact]
    public void ModelThumbnailCacheDisposesPlaceholderWhenGraphicsConstructionFails()
    {
        using OwnerSynchronizationContext owner = new();
        int requestedWidth = 0;
        int requestedHeight = 0;
        using Bitmap indexed = new(
            BrowserVisual.ThumbnailSize,
            BrowserVisual.ThumbnailSize,
            PixelFormat.Format8bppIndexed);

        // Graphics.FromImage rejects an indexed bitmap, so placeholder construction fails after
        // the factory allocated the bitmap. The cache must dispose it and keep the exception.
        Assert.Throws<ArgumentException>(() => new ModelThumbnailCache(
            (_, _, _) => new Bitmap(
                BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize),
            (width, height) =>
            {
                requestedWidth = width;
                requestedHeight = height;
                return indexed;
            }));

        Assert.Equal(BrowserVisual.ThumbnailSize, requestedWidth);
        Assert.Equal(BrowserVisual.ThumbnailSize, requestedHeight);
        ThumbnailTestSupport.AssertDisposed(indexed);
    }

    [Fact]
    public void ModelThumbnailCachePublishesOnlyThroughTheOwnerPump()
    {
        using OwnerSynchronizationContext owner = new();
        BlockingRender render = new();
        using ModelThumbnailCache cache = new(render.Render);
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        AssetEntry skin = Entry(0x6000);
        cache.SetCatalog(Catalog());

        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(render.Started, TimeSpan.FromSeconds(10)),
            "render did not start");
        Assert.Same(cache.Placeholder, cache.GetCached(skin, ThumbnailKind.Skin));
        Assert.Equal(0, owner.Context.PostCount);

        render.Release();
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        Assert.Same(cache.Placeholder, cache.GetCached(skin, ThumbnailKind.Skin));

        owner.Context.PumpAll();

        Assert.Same(render.Bitmap, cache.GetCached(skin, ThumbnailKind.Skin));
        Assert.Equal(1, ready);
        cache.Dispose();
        ThumbnailTestSupport.AssertDisposed(cache.Placeholder);
        Assert.Throws<ObjectDisposedException>(
            () => cache.GetCached(skin, ThumbnailKind.Skin));
    }

    [Fact]
    public void ModelThumbnailCacheStaleRenderIsDisposedByTheProducer()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource staleStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource staleRelease =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource sentinelRendered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        Bitmap? staleImage = null;
        Bitmap? sentinelImage = null;
        int calls = 0;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                Bitmap image = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
                Volatile.Write(ref staleImage, image);
                staleStarted.TrySetResult();
                staleRelease.Task.GetAwaiter().GetResult();
                return image;
            }

            Bitmap sentinel = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
            Volatile.Write(ref sentinelImage, sentinel);
            sentinelRendered.TrySetResult();
            return sentinel;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        AssetEntry skin = Entry(0x7000);
        AssetEntry sentinel = Entry(0x7001);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);

        Assert.True(
            ThumbnailTestSupport.WaitForStart(staleStarted.Task, TimeSpan.FromSeconds(10)),
            "render did not start");
        cache.SetCatalog(Catalog());
        cache.SetVisible([sentinel], ThumbnailKind.Skin);
        staleRelease.TrySetResult();

        // The worker disposes the stale image before it renders the sentinel job.
        Assert.True(
            ThumbnailTestSupport.WaitForStart(sentinelRendered.Task, TimeSpan.FromSeconds(10)),
            "sentinel render did not start");
        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(staleImage, "stale image was not created"));
        Assert.True(
            owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)),
            "sentinel drain was not posted");
        owner.Context.PumpAll();

        Assert.Same(
            ThumbnailTestSupport.RequireBitmap(sentinelImage, "sentinel image was not created"),
            cache.GetCached(sentinel, ThumbnailKind.Skin));
        Assert.Equal(1, ready);
        Assert.Same(cache.Placeholder, cache.GetCached(skin, ThumbnailKind.Skin));
    }

    [Fact]
    public void ModelThumbnailCacheRetriesDrainAfterPostFailure()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? first = null;
        Bitmap? second = null;
        int calls = 0;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Bitmap image = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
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
        AssetEntry firstEntry = Entry(0x8000);
        AssetEntry secondEntry = Entry(0x8001);
        cache.SetCatalog(Catalog());
        owner.Context.FailNextPost();

        cache.SetVisible([firstEntry], ThumbnailKind.Skin);
        Assert.True(
            owner.Context.WaitForFailedPost(1, TimeSpan.FromSeconds(10)),
            "first drain post did not fail");
        cache.SetVisible([secondEntry], ThumbnailKind.Skin);
        Assert.True(
            owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)),
            "second completion did not retry the drain");
        Assert.True(
            SpinWait.SpinUntil(
                () => cache.CompletedCountForTest == 2,
                TimeSpan.FromSeconds(10)),
            "both completions did not queue before the pump");

        owner.Context.PumpAll();

        Assert.Same(first, cache.GetCached(firstEntry, ThumbnailKind.Skin));
        Assert.Same(second, cache.GetCached(secondEntry, ThumbnailKind.Skin));
        Assert.Equal(1, ready);
    }

    [Fact]
    public void ModelThumbnailCacheCoalescesCompletionsIntoOneDrain()
    {
        using OwnerSynchronizationContext owner = new();
        TaskCompletionSource blockedStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource blockedRelease =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        Bitmap? first = null;
        Bitmap? second = null;
        int calls = 0;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Bitmap image = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
            int call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                Volatile.Write(ref first, image);
            }
            else if (call == 2)
            {
                Volatile.Write(ref second, image);
            }
            else
            {
                blockedStarted.TrySetResult();
                blockedRelease.Task.GetAwaiter().GetResult();
            }

            return image;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        AssetEntry firstEntry = Entry(0x8100);
        AssetEntry secondEntry = Entry(0x8101);
        AssetEntry blockedEntry = Entry(0x8102);
        cache.SetCatalog(Catalog());

        cache.SetVisible([firstEntry, secondEntry, blockedEntry], ThumbnailKind.Skin);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(blockedStarted.Task, TimeSpan.FromSeconds(10)),
            "third render did not start");
        Assert.Equal(1, owner.Context.PostCount);

        owner.Context.PumpAll();

        Assert.Same(first, cache.GetCached(firstEntry, ThumbnailKind.Skin));
        Assert.Same(second, cache.GetCached(secondEntry, ThumbnailKind.Skin));
        Assert.Equal(1, ready);

        blockedRelease.TrySetResult();
        Assert.True(
            owner.Context.WaitForPost(2, TimeSpan.FromSeconds(10)),
            "blocked completion did not post");
        owner.Context.PumpAll();
    }

    [Fact]
    public void ModelThumbnailCacheDisposeReleasesCompletedAndPublishedImages()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? published = null;
        Bitmap? completed = null;
        int calls = 0;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Bitmap image = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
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
        AssetEntry publishedEntry = Entry(0x8200);
        AssetEntry completedEntry = Entry(0x8201);
        cache.SetCatalog(Catalog());

        cache.SetVisible([publishedEntry], ThumbnailKind.Skin);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "first drain was not posted");
        owner.Context.PumpAll();
        Assert.Same(published, cache.GetCached(publishedEntry, ThumbnailKind.Skin));

        cache.SetVisible([completedEntry], ThumbnailKind.Skin);
        Assert.True(owner.Context.WaitForPost(2, TimeSpan.FromSeconds(10)), "second drain was not posted");

        cache.Dispose();

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(published, "published image was not created"));
        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(completed, "completed image was not created"));
        owner.Context.PumpAll();
        Assert.Equal(1, ready);
        Assert.Throws<ObjectDisposedException>(
            () => cache.GetCached(publishedEntry, ThumbnailKind.Skin));
        cache.Dispose();
    }

    [Fact]
    public void ModelThumbnailCacheOffOwnerAccessThrows()
    {
        using OwnerSynchronizationContext owner = new();
        using ModelThumbnailCache cache = new((_, _, _) =>
            new Bitmap(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize));
        AssetEntry publishedEntry = Entry(0x8300);
        AssetEntry offOwnerEntry = Entry(0x8301);
        cache.SetCatalog(Catalog());
        cache.SetVisible([publishedEntry], ThumbnailKind.Skin);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        owner.Context.PumpAll();
        Bitmap cached = cache.GetCached(publishedEntry, ThumbnailKind.Skin);
        Assert.NotSame(cache.Placeholder, cached);
        Exception?[] observed = new Exception?[4];
        Thread thread = new(() =>
        {
            try
            {
                cache.GetCached(offOwnerEntry, ThumbnailKind.Skin);
            }
            catch (Exception ex)
            {
                observed[0] = ex;
            }

            try
            {
                cache.SetCatalog(Catalog());
            }
            catch (Exception ex)
            {
                observed[1] = ex;
            }

            try
            {
                cache.SetVisible([offOwnerEntry], ThumbnailKind.Skin);
            }
            catch (Exception ex)
            {
                observed[2] = ex;
            }

            try
            {
                cache.ClearVisible();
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

        Assert.Same(cached, cache.GetCached(publishedEntry, ThumbnailKind.Skin));
        Assert.Same(cache.Placeholder, cache.GetCached(offOwnerEntry, ThumbnailKind.Skin));
        ThumbnailTestSupport.AssertUsable(cached);
        ThumbnailTestSupport.AssertUsable(cache.Placeholder);
    }

    [Fact]
    public void CatalogChangeBeforePumpDropsQueuedThumbnail()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? image = null;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Bitmap rendered = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
            Volatile.Write(ref image, rendered);
            return rendered;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        AssetEntry skin = Entry(0x8400);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        Assert.NotNull(image);

        cache.SetCatalog(Catalog());

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(image, "queued render was not created"));
        owner.Context.PumpAll();
        Assert.Equal(0, ready);
        Assert.Same(cache.Placeholder, cache.GetCached(skin, ThumbnailKind.Skin));
    }

    [Fact]
    public void ModelThumbnailCacheOffOwnerDisposeThrowsWithoutMutation()
    {
        using OwnerSynchronizationContext owner = new();
        using ModelThumbnailCache cache = new((_, _, _) =>
            new Bitmap(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize));
        AssetEntry skin = Entry(0x8500);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        owner.Context.PumpAll();
        Bitmap cached = cache.GetCached(skin, ThumbnailKind.Skin);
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
        Assert.Same(cached, cache.GetCached(skin, ThumbnailKind.Skin));
        ThumbnailTestSupport.AssertUsable(cached);
        ThumbnailTestSupport.AssertUsable(cache.Placeholder);
    }

    [Fact]
    public void ModelThumbnailCacheDisposeWhileRenderingTransfersCleanup()
    {
        using OwnerSynchronizationContext owner = new();
        BlockingRender render = new();
        ModelThumbnailCache cache = new(render.Render);
        AssetEntry skin = Entry(0x8600);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(
            ThumbnailTestSupport.WaitForStart(render.Started, TimeSpan.FromSeconds(10)),
            "render did not start");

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
        Assert.Throws<ObjectDisposedException>(
            () => cache.GetCached(skin, ThumbnailKind.Skin));
        cache.Dispose();

        render.Release();
        Assert.True(
            SpinWait.SpinUntil(() => cache.WorkerCompletion.IsCompleted, TimeSpan.FromSeconds(10)),
            "worker did not exit after the render was released");
        Assert.Null(cache.WorkerFault);
        Assert.True(cache.IsIdle);
        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(render.Bitmap, "render bitmap was not created"));
    }

    [Fact]
    public void ModelThumbnailCacheDisposeIsIdempotent()
    {
        using OwnerSynchronizationContext owner = new();
        Bitmap? published = null;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Bitmap image = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
            Volatile.Write(ref published, image);
            return image;
        });
        AssetEntry skin = Entry(0x8700);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        owner.Context.PumpAll();
        Bitmap image = ThumbnailTestSupport.RequireBitmap(
            published, "render bitmap was not created");
        Assert.Same(image, cache.GetCached(skin, ThumbnailKind.Skin));

        cache.Dispose();
        cache.Dispose();

        ThumbnailTestSupport.AssertDisposed(image);
        ThumbnailTestSupport.AssertDisposed(cache.Placeholder);
        Assert.True(
            SpinWait.SpinUntil(() => cache.WorkerCompletion.IsCompleted, TimeSpan.FromSeconds(10)),
            "worker did not exit after dispose");
        Assert.Throws<ObjectDisposedException>(
            () => cache.GetCached(skin, ThumbnailKind.Skin));
    }

    [Fact]
    public void ModelThumbnailCacheWorkerFaultIsObservedAndTerminal()
    {
        using OwnerSynchronizationContext owner = new();
        int renders = 0;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Interlocked.Increment(ref renders);
            throw new InvalidOperationException("model render exploded");
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        AssetEntry first = Entry(0x8800);
        AssetEntry second = Entry(0x8801);
        cache.SetCatalog(Catalog());
        cache.SetVisible([first], ThumbnailKind.Skin);

        Assert.True(
            SpinWait.SpinUntil(() => cache.WorkerFault is not null, TimeSpan.FromSeconds(10)),
            "worker fault was not observed");
        Assert.Contains("model render exploded", cache.WorkerFault!.Message);
        Assert.True(cache.IsIdle);
        Assert.Equal(0, ready);

        cache.SetVisible([second], ThumbnailKind.Skin);
        Assert.Equal(1, Volatile.Read(ref renders));

        cache.Dispose();
        cache.Dispose();
    }

    [Fact]
    public void ModelVisibleSetIsCoalescedAndBounded()
    {
        using OwnerSynchronizationContext owner = new();
        List<ulong> rendered = new();
        using ModelThumbnailCache cache = new((entry, _, _) =>
        {
            lock (rendered)
            {
                rendered.Add(entry.NameHash);
            }

            return new Bitmap(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
        });
        cache.SetCatalog(Catalog());
        List<AssetEntry> entries = new();
        for (int index = 0; index < 1000; index++)
        {
            entries.Add(Entry((ulong)index));
        }

        cache.SetVisible(entries, ThumbnailKind.Skin);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => cache.IsIdle,
            "worker did not drain the bounded visible set");

        ulong[] firstPass;
        lock (rendered)
        {
            firstPass = rendered.ToArray();
        }

        Assert.Equal(256, firstPass.Length);
        Assert.Equal(Enumerable.Range(0, 256).Select(index => (ulong)index), firstPass);

        lock (rendered)
        {
            rendered.Clear();
        }

        cache.SetVisible([entries[300], entries[300]], ThumbnailKind.Skin);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => cache.IsIdle,
            "worker did not drain the duplicate visible set");

        lock (rendered)
        {
            Assert.Equal(300UL, Assert.Single(rendered));
        }
    }

    [Fact]
    public void ModelFailureRetriesOnceThenCatalogChangeRetriesAgain()
    {
        using OwnerSynchronizationContext owner = new();
        int calls = 0;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Interlocked.Increment(ref calls);
            throw new InvalidDataException("broken mesh");
        });
        AssetEntry skin = Entry(0x9000);
        cache.SetCatalog(Catalog());

        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(
            SpinWait.SpinUntil(() => cache.IsIdle, TimeSpan.FromSeconds(10)),
            "worker did not settle after the first failed render");
        Assert.Equal(1, Volatile.Read(ref calls));

        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(
            SpinWait.SpinUntil(() => cache.IsIdle, TimeSpan.FromSeconds(10)),
            "worker did not settle after the second failed render");
        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(cache.IsIdle);
        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.Same(cache.Placeholder, cache.GetCached(skin, ThumbnailKind.Skin));

        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(
            SpinWait.SpinUntil(() => cache.IsIdle, TimeSpan.FromSeconds(10)),
            "worker did not settle after the catalogue change");

        Assert.Equal(3, Volatile.Read(ref calls));
    }

    [Fact]
    public void CompletedModelRetriesAFailedDrainOnTheNextVisiblePass()
    {
        using OwnerSynchronizationContext owner = new();
        int renders = 0;
        Bitmap? image = null;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            Interlocked.Increment(ref renders);
            Bitmap decoded = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
            Volatile.Write(ref image, decoded);
            return decoded;
        });
        int ready = 0;
        cache.ThumbnailReady += (_, _) => ready++;
        AssetEntry skin = Entry(0x9200);
        cache.SetCatalog(Catalog());

        owner.Context.FailNextPost();
        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(
            owner.Context.WaitForFailedPost(1, TimeSpan.FromSeconds(10)),
            "first drain post did not fail");
        Assert.Equal(0, owner.Context.PostCount);
        Assert.Same(cache.Placeholder, cache.GetCached(skin, ThumbnailKind.Skin));
        Assert.False(cache.IsIdle);
        Assert.True(
            SpinWait.SpinUntil(
                () => !cache.DrainPostedForTest,
                TimeSpan.FromSeconds(10)),
            "failed drain did not clear the posted flag");

        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(
            owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)),
            "visible pass did not retry the drain");
        owner.Context.PumpAll();

        Assert.Same(image, cache.GetCached(skin, ThumbnailKind.Skin));
        Assert.Equal(1, ready);
        Assert.Equal(1, Volatile.Read(ref renders));
        Assert.True(cache.IsIdle);
    }

    [Fact]
    public void ModelCompletedRenderIsNotRequeuedBeforePump()
    {
        using OwnerSynchronizationContext owner = new();
        int renders = 0;
        Bitmap? first = null;
        using ModelThumbnailCache cache = new((_, _, _) =>
        {
            if (Interlocked.Increment(ref renders) == 1)
            {
                Bitmap image = new(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize);
                Volatile.Write(ref first, image);
                return image;
            }

            throw new InvalidDataException("completed key was requeued");
        });
        AssetEntry skin = Entry(0x9100);
        cache.SetCatalog(Catalog());

        cache.SetVisible([skin], ThumbnailKind.Skin);
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)), "drain was not posted");
        cache.SetVisible([skin], ThumbnailKind.Skin);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => cache.IsIdle,
            "completed key was requeued before the drain");

        Assert.Equal(1, Volatile.Read(ref renders));
        Assert.Same(first, cache.GetCached(skin, ThumbnailKind.Skin));
        Assert.Equal(0, cache.FailureCountForTest);
    }

    [Fact]
    public void ReconcileStatusRaisesRejectedModelFaultOnce()
    {
        using OwnerSynchronizationContext owner = new();
        owner.Context.RejectPosts();
        using ModelThumbnailCache cache = new((_, _, _) =>
            throw new InvalidOperationException("model render fault"));
        List<ThumbnailFault> faults = new();
        cache.Faulted += (_, fault) => faults.Add(fault);
        AssetEntry skin = Entry(0xA000);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);

        Assert.True(
            SpinWait.SpinUntil(
                () => cache.Fault is not null && cache.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "model worker fault was not recorded");
        Assert.Empty(faults);
        ThumbnailFault recorded = cache.Fault!;

        owner.Context.AcceptPosts();
        cache.ReconcileStatus();

        Assert.Same(recorded, Assert.Single(faults));
        owner.Context.PumpAll();
        Assert.Single(faults);
    }

    [Fact]
    public void ReconcileStatusRaisesRejectedModelRecoveryOnce()
    {
        using OwnerSynchronizationContext owner = new();
        owner.Context.RejectPosts();
        using ModelThumbnailCache cache = new((_, _, _) =>
            throw new InvalidOperationException("model render fault"));
        List<ThumbnailFault> faults = new();
        int recoveries = 0;
        cache.Faulted += (_, fault) => faults.Add(fault);
        cache.Recovered += (_, _) => recoveries++;
        AssetEntry skin = Entry(0xA100);
        cache.SetCatalog(Catalog());
        cache.SetVisible([skin], ThumbnailKind.Skin);

        Assert.True(
            SpinWait.SpinUntil(
                () => cache.Fault is not null && cache.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "model worker fault was not recorded");
        Assert.True(cache.TryRecover());
        Assert.Single(faults);
        Assert.Null(cache.Fault);
        Assert.Equal(0, recoveries);

        owner.Context.AcceptPosts();
        cache.ReconcileStatus();

        Assert.Equal(1, recoveries);
        owner.Context.PumpAll();
        Assert.Equal(1, recoveries);
        Assert.Single(faults);
    }

    private static IReadOnlyDictionary<ulong, AssetEntry> Catalog() =>
        new Dictionary<ulong, AssetEntry>();

    private static AssetEntry Entry(ulong hash)
    {
        DpcEntry row = new(hash, AssetClass.Skin, 0, 0, 0, 0, 0, 0, 0);
        return new AssetEntry("test.dpc", "test.dpc", false, row, null, null);
    }
}
