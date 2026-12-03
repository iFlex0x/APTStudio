// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Core.Meshes;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class BrowserFormCancellationTests
{
    [Fact]
    public void DisposingBrowserFormCancelsScheduledAllRowsWorkAndSuppressesPublication()
    {
        using OwnerSynchronizationContext owner = new();
        Assert.Same(owner.Context, SynchronizationContext.Current);

        Func<IReadOnlyList<AssetRow>>? work = null;
        CancellationToken schedulerToken = default;
        TaskCompletionSource<IReadOnlyList<AssetRow>> gate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        BrowserListQueries queries = new(
            allRowsScheduler: (callback, token) =>
            {
                work = callback;
                schedulerToken = token;
                return gate.Task;
            });
        BrowserForm form = new(
            autoLoad: false, saveSettings: false, listQueries: queries);
        try
        {
            int applied = 0;
            Task allRows = queries.StartAllRows(
                new AllRowsRequest(1, BrowserView.Animations, ""),
                new AllRowsSource([], new Dictionary<ulong, int>(), []),
                () => true,
                _ => applied++);

            Assert.NotNull(work);
            Assert.True(queries.IsAllRowsBuilding);

            form.Dispose();

            Exception? workFault = null;
            try
            {
                gate.TrySetResult(work!());
            }
            catch (OperationCanceledException)
            {
                gate.TrySetCanceled();
            }
            catch (Exception ex)
            {
                workFault = ex;
                gate.TrySetCanceled();
            }

            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => allRows.IsCompleted,
                "all-rows task did not complete");

            Assert.Null(workFault);
            Assert.True(schedulerToken.IsCancellationRequested);
            Assert.True(allRows.IsCompletedSuccessfully);
            Assert.Equal(0, applied);
            Assert.False(queries.IsAllRowsBuilding);
        }
        finally
        {
            form.Dispose();
        }
    }

    [Fact]
    public void DisposingBrowserFormCancelsTheAudioExportScope()
    {
        BrowserForm form = new(autoLoad: false, saveSettings: false);
        CancellationScope scope = new();
        try
        {
            SetField(form, "_audioExportCancel", scope);

            form.Dispose();

            Assert.True(scope.Token.IsCancellationRequested);
        }
        finally
        {
            SetField<CancellationScope?>(form, "_audioExportCancel", null);
            scope.Release();
            form.Dispose();
        }
    }

    [Fact]
    public void DisposingBrowserFormCancelsAndDisposesInjectedPreviewPipeline()
    {
        using OwnerSynchronizationContext owner = new();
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
        BrowserForm form = new(
            autoLoad: false, saveSettings: false, previews: pipeline);
        try
        {
            AssetEntry entry = GameSessionTestData.Entry(
                @"C:\game\DATAS\MESH.DPC", 0x1234, 32, AssetClass.Mesh);
            Task<PreviewLoad<MeshPreviewData>> load = pipeline.LoadMeshAsync(
                entry, "direct");
            Assert.True(SpinWait.SpinUntil(
                () => token.CanBeCanceled, TimeSpan.FromSeconds(10)));

            form.Dispose();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => load.IsCompleted,
                "the preview load did not cancel on form dispose");
            PreviewLoad<MeshPreviewData> result = Result(load);

            Assert.Equal(PreviewLoadStatus.Canceled, result.Status);
            Assert.True(token.IsCancellationRequested);
            Assert.Throws<ObjectDisposedException>(() =>
            {
                _ = pipeline.LoadMeshAsync(entry, "direct");
            });
        }
        finally
        {
            form.Dispose();
        }
    }

    [Fact]
    public async Task MeshTextureFactoryThrowReleasesTheOwnerScope()
    {
        using TemporaryGame game = new();
        (_, AssetEntry mesh, _) = PoseViewTests.CreatePoseFiles(game);
        using PreviewPipeline pipeline = new(
            ensureModelTextures: () => Task.FromException<ModelTextures?>(
                new NullReferenceException("setup")));
        PreviewLoad<MeshPreviewData> load = await pipeline.LoadMeshAsync(mesh, "direct");
        MeshPreviewData preview = load.Value
            ?? throw new InvalidOperationException("The mesh did not load.");
        object scope = ScopeOf(pipeline, "_meshScope");
        int references = Field<int>(scope, "_references");

        await Assert.ThrowsAsync<NullReferenceException>(() =>
            pipeline.ResolveMeshTexturesAsync(
                preview,
                "setup",
                _ => Task.FromResult<ModelSurfaceContext?>(
                    ModelPreviewSources.Direct(preview.Entry, preview.Surface))));

        Assert.Equal(references, Field<int>(scope, "_references"));
    }

    [Fact]
    public async Task SkinTextureResolverThrowReleasesTheOwnerScope()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, _) = PoseViewTests.CreatePoseFiles(game);
        using PreviewPipeline pipeline = new(
            ensureModelTextures: () => Task.FromException<ModelTextures?>(
                new NullReferenceException("setup")));
        Dictionary<ulong, AssetEntry> meshRows = new() { [mesh.NameHash] = mesh };
        PreviewLoad<SkinPreviewData> load = await pipeline.LoadSkinAsync(skin, meshRows);
        SkinPreviewData preview = load.Value
            ?? throw new InvalidOperationException("The skin did not load.");
        object scope = ScopeOf(pipeline, "_skinScope");
        int references = Field<int>(scope, "_references");
        ModelSurfaceContext context = ModelPreviewSources.Direct(
            mesh, MeshBodyLoader.ReadSurface(mesh));

        await Assert.ThrowsAsync<NullReferenceException>(() =>
            pipeline.ResolveSkinTexturesAsync(preview, "setup", [context]));

        Assert.Equal(references, Field<int>(scope, "_references"));
    }

    private static object ScopeOf(PreviewPipeline pipeline, string field)
    {
        FieldInfo info = typeof(PreviewPipeline).GetField(
            field, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{field} not found.");
        return info.GetValue(pipeline)
            ?? throw new InvalidOperationException($"{field} is null.");
    }

    private static T Result<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        return (T)info.GetValue(target)!;
    }

    private static void SetField<T>(object target, string name, T value)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        info.SetValue(target, value);
    }
}
