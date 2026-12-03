// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Core.Materials;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ModelTexturesBuildTests
{
    [Fact]
    public void SupersededBuildCannotClearTheNewerTaskOrResult()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Install(form, game);
        using ManualResetEventSlim firstStarted = new(false);
        using ManualResetEventSlim firstRelease = new(false);
        using ManualResetEventSlim secondStarted = new(false);
        using ManualResetEventSlim secondRelease = new(false);
        int calls = 0;
        form.ModelTexturesBuildForTest = (catalog, materials, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstStarted.Set();
                firstRelease.Wait(TimeSpan.FromSeconds(10));
                return null;
            }

            secondStarted.Set();
            secondRelease.Wait(TimeSpan.FromSeconds(10));
            return new ModelTextures(catalog, materials);
        };

        Task<ModelTextures?> first = Ensure(form);
        Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(10)), "the first build did not start");

        // ResetSessionState drops the task reference while its worker can still be running.
        SetField(form, "_modelTexturesTask", null);
        SetField(form, "_modelTextures", null);
        Task<ModelTextures?> second = Ensure(form);
        Assert.True(secondStarted.Wait(TimeSpan.FromSeconds(10)), "the second build did not start");

        // The superseded build finishes while the replacement is still pending and no result is
        // published. Pre-fix code nulled the newer task here; the owner-scope guard must not.
        firstRelease.Set();
        Assert.Null(Complete(first, owner));
        Assert.Same(second, Field<Task<ModelTextures?>?>(form, "_modelTexturesTask"));
        Assert.Null(Field<ModelTextures?>(form, "_modelTextures"));

        secondRelease.Set();
        ModelTextures secondResult = Complete(second, owner)
            ?? throw new InvalidOperationException("the newer build produced no resolver");
        Assert.Same(second, Field<Task<ModelTextures?>?>(form, "_modelTexturesTask"));
        Assert.Same(secondResult, Field<ModelTextures?>(form, "_modelTextures"));

        Task<ModelTextures?> third = Ensure(form);
        Assert.Same(secondResult, Complete(third, owner));
        Assert.Equal(2, Volatile.Read(ref calls));
    }

    [Fact]
    public void CancelledBuildClearsItsOwnTask()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Install(form, game);
        form.ModelTexturesBuildForTest = (_, _, token) =>
            throw new OperationCanceledException(token);

        Task<ModelTextures?> build = Ensure(form);

        Assert.Null(Complete(build, owner));
        Assert.Null(Field<Task<ModelTextures?>?>(form, "_modelTexturesTask"));
        Assert.Null(Field<ModelTextures?>(form, "_modelTextures"));
    }

    private static void Install(BrowserForm form, TemporaryGame game)
    {
        GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        SetField(loader, "_current", session);
        SetField(
            form,
            "_materials",
            new MaterialCatalog(
                Array.Empty<MaterialEntry>(),
                Array.Empty<MaterialArchive>(),
                Array.Empty<CatalogFailure>(),
                0,
                0));
    }

    private static Task<ModelTextures?> Ensure(BrowserForm form)
    {
        MethodInfo method = typeof(BrowserForm).GetMethod(
            "EnsureModelTexturesAsync", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("EnsureModelTexturesAsync not found.");
        return (Task<ModelTextures?>)(method.Invoke(form, null)
            ?? throw new InvalidOperationException("EnsureModelTexturesAsync returned null."));
    }

    private static T Complete<T>(Task<T> task, OwnerSynchronizationContext owner)
    {
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    owner.Context.PumpAll();
                    return task.IsCompleted;
                },
                TimeSpan.FromSeconds(10)),
            "the model-texture build did not complete");
        return task.GetAwaiter().GetResult();
    }

    private static void SetField(object target, string name, object? value)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        info.SetValue(target, value);
    }

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        return (T)info.GetValue(target)!;
    }
}
