// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class PreviewPipelineTests
{
    [Fact]
    public async Task ReentrantMeshReplacementRemainsTheNewestRequest()
    {
        TaskCompletionSource<MeshSurface> firstGate = new();
        Task<PreviewLoad<MeshPreviewData>>? newest = null;
        PreviewPipeline? pipeline = null;
        using (pipeline = new PreviewPipeline(meshLoader: (entry, token) =>
        {
            if (entry.ArchivePath == "first.dpc")
            {
                token.Register(() =>
                {
                    newest = (pipeline ?? throw new InvalidOperationException())
                        .LoadMeshAsync(Entry("newest.dpc", 3), "direct");
                    firstGate.TrySetCanceled(token);
                });
                return firstGate.Task;
            }

            return Task.FromResult(Surface());
        }))
        {
            Task<PreviewLoad<MeshPreviewData>> first =
                pipeline.LoadMeshAsync(Entry("first.dpc", 1), "direct");
            Task<PreviewLoad<MeshPreviewData>> outer =
                pipeline.LoadMeshAsync(Entry("outer.dpc", 2), "direct");

            Assert.NotNull(newest);
            Assert.Equal(PreviewLoadStatus.Canceled, (await first).Status);
            Assert.Equal(PreviewLoadStatus.Canceled, (await outer).Status);
            PreviewLoad<MeshPreviewData> latest = await newest;
            Assert.Equal(PreviewLoadStatus.Loaded, latest.Status);
            Assert.Same(latest.Value, pipeline.CurrentMesh);
        }
    }

    [Fact]
    public async Task ResetAllowsMeshCancellationToCompleteTheSkinTextureRequest()
    {
        using TemporaryGame game = new();
        (AssetEntry skinEntry, AssetEntry meshEntry, _) = PoseViewTests.CreatePoseFiles(game);
        TaskCompletionSource<ModelTextures?> resolver = new();
        using PreviewPipeline pipeline = new(() => resolver.Task,
            meshLoader: (_, _) => Task.FromResult(Surface()));
        var skin = Assert.IsType<SkinPreviewData>((await pipeline.LoadSkinAsync(
            skinEntry, new Dictionary<ulong, AssetEntry> { [meshEntry.NameHash] = meshEntry })).Value);
        var mesh = Assert.IsType<MeshPreviewData>(
            (await pipeline.LoadMeshAsync(meshEntry, "direct")).Value);
        TaskCompletionSource<ModelSurfaceContext?> context = new();
        Task<PreviewTextureOutcome> skinTextures = pipeline.ResolveSkinTexturesAsync(
            skin, "skin", [ModelPreviewSources.Direct(meshEntry, mesh.Surface)]);
        Task<PreviewTextureOutcome> meshTextures = pipeline.ResolveMeshTexturesAsync(
            mesh, "mesh", token =>
            {
                token.Register(() =>
                {
                    resolver.SetResult(null);
                    context.SetCanceled(token);
                });
                return context.Task;
            });

        pipeline.Reset();

        Assert.False((await skinTextures).IsCurrent);
        Assert.False((await meshTextures).IsCurrent);
    }

    [Fact]
    public async Task CancelAllDoesNotCancelSkinInstalledByMeshCancellation()
    {
        using TemporaryGame game = new();
        (AssetEntry skinEntry, AssetEntry meshEntry, _) = PoseViewTests.CreatePoseFiles(game);
        var rows = new Dictionary<ulong, AssetEntry> { [meshEntry.NameHash] = meshEntry };
        SkinPreviewData skin = await SkinPreviewReader.ReadAsync(skinEntry, "skin", rows, default);
        TaskCompletionSource<SkinPreviewData> skinGate = new();
        using PreviewPipeline pipeline = new(meshLoader: (_, _) => Task.FromResult(Surface()),
            skinLoader: (_, _, _, _) => skinGate.Task);
        Task<PreviewLoad<SkinPreviewData>>? replacement = null;
        var preview = Assert.IsType<MeshPreviewData>(
            (await pipeline.LoadMeshAsync(meshEntry, "direct")).Value);
        TaskCompletionSource<ModelSurfaceContext?> context = new();
        var textures = pipeline.ResolveMeshTexturesAsync(preview, "mesh", token =>
        {
            token.Register(() =>
            {
                replacement = pipeline.LoadSkinAsync(skinEntry, rows);
                context.SetCanceled(token);
            });
            return context.Task;
        });

        pipeline.CancelAll();
        skinGate.SetResult(skin);

        Assert.NotNull(replacement);
        Assert.Equal(PreviewLoadStatus.Loaded, (await replacement).Status);
        Assert.False((await textures).IsCurrent);
    }

    [Fact]
    public async Task CancelAllDoesNotReportLateIoFailureAsCurrent()
    {
        TaskCompletionSource<MeshSurface> body = new();
        using PreviewPipeline pipeline = new(meshLoader: (_, _) => body.Task);
        var load = pipeline.LoadMeshAsync(Entry("mesh.dpc", 1), "direct");

        pipeline.CancelAll();
        body.SetException(new IOException("mesh read failed after cancellation"));

        var result = await load;
        Assert.Equal(PreviewLoadStatus.Canceled, result.Status);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task ReentrantTextureReplacementKeepsTheNewestCancellationHandle()
    {
        using PreviewPipeline pipeline = new(meshLoader: (_, _) => Task.FromResult(Surface()));
        var mesh = Assert.IsType<MeshPreviewData>(
            (await pipeline.LoadMeshAsync(Entry("mesh.dpc", 1), "direct")).Value);
        TaskCompletionSource<ModelSurfaceContext?> oldContext = new();
        TaskCompletionSource<ModelSurfaceContext?> newContext = new();
        CancellationToken newestToken = default;
        Task<PreviewTextureOutcome>? newest = null;
        var old = pipeline.ResolveMeshTexturesAsync(mesh, "old", token =>
        {
            token.Register(() =>
            {
                newest = pipeline.ResolveMeshTexturesAsync(mesh, "newest", value =>
                {
                    newestToken = value;
                    return newContext.Task;
                });
                oldContext.SetCanceled(token);
            });
            return oldContext.Task;
        });
        bool startedOuter = false;
        var outer = pipeline.ResolveMeshTexturesAsync(mesh, "outer", _ =>
        {
            startedOuter = true;
            return Task.FromResult<ModelSurfaceContext?>(null);
        });

        pipeline.PauseMesh();
        newContext.SetResult(null);

        Assert.False(startedOuter);
        Assert.True(newestToken.IsCancellationRequested);
        Assert.NotNull(newest);
        Assert.False((await newest).IsCurrent);
        Assert.False((await outer).IsCurrent);
        Assert.False((await old).IsCurrent);
    }

    [Fact]
    public async Task DisposalInTextureCancellationDoesNotStartReplacement()
    {
        using PreviewPipeline pipeline = new(meshLoader: (_, _) => Task.FromResult(Surface()));
        var mesh = Assert.IsType<MeshPreviewData>(
            (await pipeline.LoadMeshAsync(Entry("mesh.dpc", 1), "direct")).Value);
        TaskCompletionSource<ModelSurfaceContext?> context = new();
        var first = pipeline.ResolveMeshTexturesAsync(mesh, "first", token =>
        {
            token.Register(() =>
            {
                pipeline.Dispose();
                context.SetCanceled(token);
            });
            return context.Task;
        });
        bool startedReplacement = false;

        var second = await pipeline.ResolveMeshTexturesAsync(mesh, "second", _ =>
        {
            startedReplacement = true;
            return Task.FromResult<ModelSurfaceContext?>(null);
        });

        Assert.False(startedReplacement);
        Assert.False(second.IsCurrent);
        Assert.False((await first).IsCurrent);
    }

    [Fact]
    public async Task ResetCleansUpOtherScopesWhenATextureCancellationCallbackThrows()
    {
        using TemporaryGame game = new();
        (AssetEntry skinEntry, AssetEntry meshEntry, _) = PoseViewTests.CreatePoseFiles(game);
        TaskCompletionSource<SkinPreviewData> skinGate = new();
        CancellationToken skinToken = default;
        using PreviewPipeline pipeline = new(meshLoader: (_, _) => Task.FromResult(Surface()),
            skinLoader: (_, _, _, token) =>
            {
                skinToken = token;
                token.Register(() => skinGate.SetCanceled(token));
                return skinGate.Task;
            });
        var skin = pipeline.LoadSkinAsync(skinEntry, new Dictionary<ulong, AssetEntry>());
        var mesh = Assert.IsType<MeshPreviewData>(
            (await pipeline.LoadMeshAsync(meshEntry, "direct")).Value);
        TaskCompletionSource<ModelSurfaceContext?> context = new();
        InvalidOperationException fault = new("texture cancellation callback");
        CancellationToken textureToken = default;
        var textures = pipeline.ResolveMeshTexturesAsync(mesh, "mesh", token =>
        {
            textureToken = token;
            token.Register(() =>
            {
                context.SetCanceled(token);
                _ = token.WaitHandle;
                throw fault;
            });
            return context.Task;
        });

        var thrown = Assert.Throws<AggregateException>(pipeline.Reset);

        Assert.Same(fault, Assert.Single(thrown.Flatten().InnerExceptions));
        Assert.True(skinToken.IsCancellationRequested);
        Assert.Equal(PreviewLoadStatus.Canceled, (await skin).Status);
        Assert.False((await textures).IsCurrent);
        Assert.Throws<ObjectDisposedException>(() => _ = textureToken.WaitHandle);
        Assert.Null(pipeline.CurrentMesh);
        Assert.Null(pipeline.CurrentSkin);
    }

    [Fact]
    public async Task RapidMeshSelectionCancelsPreviousAndPublishesOnlyCurrent()
    {
        Dictionary<string, TaskCompletionSource<MeshSurface>> gates =
            new(StringComparer.Ordinal);
        List<CancellationToken> tokens = [];
        using PreviewPipeline pipeline = new(
            meshLoader: (entry, token) =>
            {
                TaskCompletionSource<MeshSurface> gate = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                lock (gates)
                {
                    tokens.Add(token);
                    gates.Add(entry.ArchivePath, gate);
                }

                token.Register(() => gate.TrySetCanceled(token));
                return gate.Task;
            });
        AssetEntry first = Entry("first.dpc", 0x1111);
        AssetEntry second = Entry("second.dpc", 0x2222);

        Task<PreviewLoad<MeshPreviewData>> firstTask = pipeline.LoadMeshAsync(first, "direct");
        SpinWait.SpinUntil(() => Count(gates) == 1, TimeSpan.FromSeconds(10));
        CancellationToken firstToken = tokens[0];
        Task<PreviewLoad<MeshPreviewData>> secondTask = pipeline.LoadMeshAsync(second, "direct");
        SpinWait.SpinUntil(() => Count(gates) == 2, TimeSpan.FromSeconds(10));

        Assert.True(firstToken.IsCancellationRequested);
        Assert.True(gates["second.dpc"].TrySetResult(Surface()));
        PreviewLoad<MeshPreviewData> secondLoad = await secondTask;
        PreviewLoad<MeshPreviewData> firstLoad = await firstTask;

        Assert.Equal(PreviewLoadStatus.Canceled, firstLoad.Status);
        Assert.Equal(PreviewLoadStatus.Loaded, secondLoad.Status);
        Assert.NotNull(secondLoad.Value);
        Assert.Same(secondLoad.Value, pipeline.CurrentMesh);
        Assert.False(pipeline.TryGetMesh(BrowserKeys.Mesh(first), "direct", out _));
    }

    [Fact]
    public async Task ResetCancelsInFlightMeshAndClearsCurrent()
    {
        TaskCompletionSource<MeshSurface> gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        using PreviewPipeline pipeline = new(
            meshLoader: (_, value) =>
            {
                token = value;
                value.Register(() => gate.TrySetCanceled(value));
                return gate.Task;
            });

        Task<PreviewLoad<MeshPreviewData>> load = pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0x3333), "direct");
        Assert.True(SpinWait.SpinUntil(
            () => token.CanBeCanceled, TimeSpan.FromSeconds(10)));

        pipeline.Reset();
        PreviewLoad<MeshPreviewData> result = await load;

        Assert.Equal(PreviewLoadStatus.Canceled, result.Status);
        Assert.Null(pipeline.CurrentMesh);
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public async Task PauseWhileLoadingCancelsAndClearsWithoutDisposingThePipeline()
    {
        TaskCompletionSource<MeshSurface> gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        int calls = 0;
        using PreviewPipeline pipeline = new(
            meshLoader: (_, value) =>
            {
                if (Interlocked.Increment(ref calls) > 1)
                {
                    return Task.FromResult(Surface());
                }

                token = value;
                value.Register(() => gate.TrySetCanceled(value));
                return gate.Task;
            });

        Task<PreviewLoad<MeshPreviewData>> load = pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0x4444), "direct");
        Assert.True(SpinWait.SpinUntil(
            () => token.CanBeCanceled, TimeSpan.FromSeconds(10)));

        pipeline.PauseMesh();
        PreviewLoad<MeshPreviewData> result = await load;

        Assert.Equal(PreviewLoadStatus.Canceled, result.Status);
        Assert.True(token.IsCancellationRequested);
        Assert.Null(pipeline.CurrentMesh);

        Task<PreviewLoad<MeshPreviewData>> replacement = pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0x4444), "direct");
        Assert.Equal(PreviewLoadStatus.Loaded, (await replacement).Status);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task NonCooperativeStaleMeshCompletionCannotPublish()
    {
        TaskCompletionSource<MeshSurface> gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using PreviewPipeline pipeline = new(
            meshLoader: (entry, _) => entry.ArchivePath == "first.dpc"
                ? gate.Task
                : Task.FromResult(Surface()));
        AssetEntry first = Entry("first.dpc", 0xEEEE);
        AssetEntry second = Entry("second.dpc", 0xFFFF);

        Task<PreviewLoad<MeshPreviewData>> stale = pipeline.LoadMeshAsync(first, "direct");
        Task<PreviewLoad<MeshPreviewData>> current = pipeline.LoadMeshAsync(second, "direct");
        PreviewLoad<MeshPreviewData> currentLoad = await current;
        gate.TrySetResult(Surface());
        PreviewLoad<MeshPreviewData> staleLoad = await stale;

        Assert.Equal(PreviewLoadStatus.Loaded, currentLoad.Status);
        Assert.Equal(PreviewLoadStatus.Canceled, staleLoad.Status);
        Assert.Same(currentLoad.Value, pipeline.CurrentMesh);
    }

    [Fact]
    public async Task SameMeshKeyIsReusedWithoutASecondRead()
    {
        int calls = 0;
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) =>
            {
                calls++;
                return Task.FromResult(Surface());
            });
        AssetEntry entry = Entry("mesh.dpc", 0x5555);

        PreviewLoad<MeshPreviewData> first = await pipeline.LoadMeshAsync(entry, "direct");
        PreviewLoad<MeshPreviewData> second = await pipeline.LoadMeshAsync(entry, "direct");

        Assert.Equal(PreviewLoadStatus.Loaded, first.Status);
        Assert.Equal(PreviewLoadStatus.Reused, second.Status);
        Assert.Same(first.Value, second.Value);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SkinLoadsFromSyntheticBodyAndReuses()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, _) = PoseViewTests.CreatePoseFiles(game);
        Dictionary<ulong, AssetEntry> meshRows = new() { [mesh.NameHash] = mesh };
        using PreviewPipeline pipeline = new();

        PreviewLoad<SkinPreviewData> first = await pipeline.LoadSkinAsync(skin, meshRows);
        PreviewLoad<SkinPreviewData> second = await pipeline.LoadSkinAsync(skin, meshRows);

        Assert.Equal(PreviewLoadStatus.Loaded, first.Status);
        Assert.Equal(PreviewLoadStatus.Reused, second.Status);
        Assert.Same(first.Value, second.Value);
        Assert.NotEmpty(first.Value?.Parts ?? []);
        Assert.Same(first.Value, pipeline.CurrentSkin);
    }

    [Fact]
    public async Task SkeletonLoadsFromSyntheticBodyAndReuses()
    {
        using TemporaryGame game = new();
        PoseViewTests.CreatePoseFiles(game);
        string path = Path.Combine(game.Root, "DATAS", "pose-skeleton.DPC");
        byte[] header = new byte[SkeletonHead.HeaderSize];
        using (FileStream stream = File.OpenRead(path))
        {
            stream.ReadExactly(header);
        }

        SkeletonHead head = SkeletonHead.Parse(header, path);
        SkeletonEntry entry = new(
            path,
            new SkeletonHit(
                0,
                head.NameHash,
                0,
                head.BodySize,
                head.StoredSize,
                head.LinkSize,
                head.Version,
                (uint)head.TotalSize));
        using PreviewPipeline pipeline = new();

        PreviewLoad<SkeletonPreviewData> first = await pipeline.LoadSkeletonAsync(entry);
        PreviewLoad<SkeletonPreviewData> second = await pipeline.LoadSkeletonAsync(entry);

        Assert.Equal(PreviewLoadStatus.Loaded, first.Status);
        Assert.Equal(PreviewLoadStatus.Reused, second.Status);
        Assert.Same(first.Value, second.Value);
        Assert.NotEmpty(first.Value?.Data.Bones ?? []);
    }

    [Fact]
    public async Task PauseSkinWhileLoadingCancelsWithoutPublishing()
    {
        TaskCompletionSource<SkinPreviewData> gate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        using PreviewPipeline pipeline = new(
            skinLoader: (_, _, _, value) =>
            {
                token = value;
                value.Register(() => gate.TrySetCanceled(value));
                return gate.Task;
            });

        Task<PreviewLoad<SkinPreviewData>> load = pipeline.LoadSkinAsync(
            Entry("skin.dpc", 0xAAAA), new Dictionary<ulong, AssetEntry>());
        Assert.True(SpinWait.SpinUntil(
            () => token.CanBeCanceled, TimeSpan.FromSeconds(10)));

        pipeline.PauseSkin();
        PreviewLoad<SkinPreviewData> result = await load;

        Assert.Equal(PreviewLoadStatus.Canceled, result.Status);
        Assert.True(token.IsCancellationRequested);
        Assert.Null(pipeline.CurrentSkin);
    }

    [Fact]
    public async Task DoubleResetIsIdempotent()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        await pipeline.LoadMeshAsync(Entry("mesh.dpc", 0xBBBB), "direct");

        pipeline.Reset();
        pipeline.Reset();

        Assert.Null(pipeline.CurrentMesh);
        Assert.Null(pipeline.CurrentSkin);
    }

    [Fact]
    public async Task StaleTextureCompletionDoesNotClearNewerPendingRequest()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        MeshPreviewData mesh = (await pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0xCCCC), "direct")).Value
            ?? throw new InvalidOperationException("The mesh did not load.");
        TaskCompletionSource startedA = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ModelSurfaceContext?> contextA = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<PreviewTextureOutcome> a = pipeline.ResolveMeshTexturesAsync(
            mesh,
            "mesh-texture",
            _ =>
            {
                startedA.TrySetResult();
                return contextA.Task;
            });
        await startedA.Task;
        pipeline.PauseMesh();

        TaskCompletionSource startedB = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ModelSurfaceContext?> contextB = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<PreviewTextureOutcome> b = pipeline.ResolveMeshTexturesAsync(
            mesh,
            "mesh-texture",
            _ =>
            {
                startedB.TrySetResult();
                return contextB.Task;
            });
        await startedB.Task;

        contextA.TrySetResult(null);
        Assert.False((await a).IsCurrent);
        Assert.False(pipeline.NeedsMeshTextures("mesh-texture"));

        contextB.TrySetResult(null);
        PreviewTextureOutcome outcome = await b;
        Assert.True(outcome.IsCurrent);
        Assert.True(outcome.Resolved);
        Assert.False(pipeline.NeedsMeshTextures("mesh-texture"));
    }

    [Fact]
    public async Task CancelAllInvalidatesAnInFlightTextureResolution()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        MeshPreviewData mesh = (await pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0xDDDD), "direct")).Value
            ?? throw new InvalidOperationException("The mesh did not load.");
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ModelSurfaceContext?> context = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<PreviewTextureOutcome> resolve = pipeline.ResolveMeshTexturesAsync(
            mesh,
            "mesh-texture",
            _ =>
            {
                started.TrySetResult();
                return context.Task;
            });
        await started.Task;

        pipeline.CancelAll();
        context.TrySetResult(null);
        PreviewTextureOutcome outcome = await resolve;

        Assert.False(outcome.IsCurrent);
    }

    [Fact]
    public async Task CachedTextureResultIsInvalidAfterCancelAll()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        MeshPreviewData mesh = (await pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0xABAB), "direct")).Value
            ?? throw new InvalidOperationException("The mesh did not load.");
        PreviewTextureOutcome resolved = await pipeline.ResolveMeshTexturesAsync(
            mesh,
            "mesh-texture",
            _ => Task.FromResult<ModelSurfaceContext?>(null));
        Assert.True(resolved.IsCurrent);

        pipeline.CancelAll();
        PreviewTextureOutcome cached = await pipeline.ResolveMeshTexturesAsync(
            mesh,
            "mesh-texture",
            _ => Task.FromResult<ModelSurfaceContext?>(null));

        Assert.False(cached.IsCurrent);
    }

    [Fact]
    public async Task CancelledSkinDoesNotResolveAnEmptyTextureRequest()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, _) = PoseViewTests.CreatePoseFiles(game);
        using PreviewPipeline pipeline = new();
        SkinPreviewData preview = (await pipeline.LoadSkinAsync(skin,
            new Dictionary<ulong, AssetEntry> { [mesh.NameHash] = mesh })).Value
            ?? throw new InvalidOperationException("The skin did not load.");

        pipeline.CancelAll();
        PreviewTextureOutcome outcome = await pipeline.ResolveSkinTexturesAsync(
            preview, "skin-texture", []);

        Assert.False(outcome.IsCurrent);
        Assert.False(outcome.Resolved);
    }

    [Fact]
    public async Task CancelledMeshDoesNotStartAnotherTextureRequest()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        MeshPreviewData mesh = (await pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0xABAB), "direct")).Value
            ?? throw new InvalidOperationException("The mesh did not load.");
        pipeline.CancelAll();
        bool called = false;
        PreviewTextureOutcome outcome = await pipeline.ResolveMeshTexturesAsync(
            mesh, "new-texture", _ =>
            {
                called = true;
                return Task.FromResult<ModelSurfaceContext?>(null);
            });

        Assert.False(called);
        Assert.False(outcome.IsCurrent);
    }

    [Fact]
    public async Task NoContextMarksTheMeshTextureRequestResolved()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        PreviewLoad<MeshPreviewData> load = await pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0x6666), "direct");
        MeshPreviewData mesh = load.Value
            ?? throw new InvalidOperationException("The mesh did not load.");

        PreviewTextureOutcome outcome = await pipeline.ResolveMeshTexturesAsync(
            mesh,
            "mesh-texture",
            _ => Task.FromResult<ModelSurfaceContext?>(null));

        Assert.True(outcome.IsCurrent);
        Assert.True(outcome.Resolved);
        Assert.Null(outcome.Textures);
        Assert.False(pipeline.NeedsMeshTextures("mesh-texture"));
    }

    [Fact]
    public async Task SupersededMeshTextureResolutionCannotPublish()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        MeshPreviewData first = (await pipeline.LoadMeshAsync(
            Entry("first.dpc", 0x8888), "direct")).Value
            ?? throw new InvalidOperationException("The first mesh did not load.");
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ModelSurfaceContext?> context = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<PreviewTextureOutcome> resolve = pipeline.ResolveMeshTexturesAsync(
            first,
            "mesh-texture",
            _ =>
            {
                started.TrySetResult();
                return context.Task;
            });
        await started.Task;

        PreviewLoad<MeshPreviewData> second = await pipeline.LoadMeshAsync(
            Entry("second.dpc", 0x9999), "direct");
        Assert.Equal(PreviewLoadStatus.Loaded, second.Status);
        context.TrySetResult(ModelPreviewSources.Direct(first.Entry, first.Surface));
        PreviewTextureOutcome outcome = await resolve;

        Assert.False(outcome.IsCurrent);
        Assert.Null(outcome.Textures);
    }

    [Fact]
    public async Task ResetHandlesTextureCompletionInsideCancellationCallback()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        MeshPreviewData mesh = (await pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0x7777), "direct")).Value
            ?? throw new InvalidOperationException("The mesh did not load.");
        TaskCompletionSource<ModelSurfaceContext?> context = new();
        Task<PreviewTextureOutcome> resolve = pipeline.ResolveMeshTexturesAsync(
            mesh,
            "mesh-texture",
            token =>
            {
                token.Register(() => context.TrySetCanceled(token));
                return context.Task;
            });

        pipeline.Reset();

        Assert.False((await resolve).IsCurrent);
        Assert.True(context.Task.IsCanceled);
        Assert.Null(pipeline.CurrentMesh);
    }

    [Fact]
    public async Task ResetKeepsPreviewStartedByTextureCancellationCallback()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        MeshPreviewData mesh = (await pipeline.LoadMeshAsync(
            Entry("first.dpc", 0x7777), "direct")).Value
            ?? throw new InvalidOperationException("The mesh did not load.");
        TaskCompletionSource<ModelSurfaceContext?> context = new();
        Task<PreviewLoad<MeshPreviewData>>? replacement = null;
        Task<PreviewTextureOutcome> resolve = pipeline.ResolveMeshTexturesAsync(
            mesh,
            "mesh-texture",
            token =>
            {
                token.Register(() =>
                {
                    replacement = pipeline.LoadMeshAsync(Entry("next.dpc", 0x8888), "direct");
                    context.TrySetCanceled(token);
                });
                return context.Task;
            });

        pipeline.Reset();

        Assert.False((await resolve).IsCurrent);
        Assert.NotNull(replacement);
        PreviewLoad<MeshPreviewData> loaded = await replacement;
        Assert.Equal(PreviewLoadStatus.Loaded, loaded.Status);
        Assert.Same(loaded.Value, pipeline.CurrentMesh);
    }

    [Fact]
    public async Task ResetCancelsAMeshTextureResolution()
    {
        using PreviewPipeline pipeline = new(
            meshLoader: (_, _) => Task.FromResult(Surface()));
        PreviewLoad<MeshPreviewData> load = await pipeline.LoadMeshAsync(
            Entry("mesh.dpc", 0x7777), "direct");
        MeshPreviewData mesh = load.Value
            ?? throw new InvalidOperationException("The mesh did not load.");
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ModelSurfaceContext?> context = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        Task<PreviewTextureOutcome> resolve = pipeline.ResolveMeshTexturesAsync(
            mesh,
            "mesh-texture",
            token =>
            {
                started.TrySetResult();
                token.Register(() => context.TrySetCanceled(token));
                return context.Task;
            });
        await started.Task;

        pipeline.Reset();
        PreviewTextureOutcome outcome = await resolve;

        Assert.False(outcome.IsCurrent);
        Assert.True(context.Task.IsCanceled);
        Assert.Null(pipeline.CurrentMesh);
    }

    private static MeshSurface Surface()
    {
        MeshGeometry geometry = new([], [], Vector3.Zero, Vector3.Zero);
        return new MeshSurface(geometry, [], [], []);
    }

    private static AssetEntry Entry(string path, ulong hash)
    {
        DpcEntry row = new(hash, AssetClass.Mesh, 0, 0, 0, 0, 0, 0, 0);
        return new AssetEntry(path, path, false, row, null, null);
    }

    private static int Count<TKey, TValue>(Dictionary<TKey, TValue> values)
        where TKey : notnull
    {
        lock (values)
        {
            return values.Count;
        }
    }
}
