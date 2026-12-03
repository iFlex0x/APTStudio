// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class PosePreviewTests
{
    [Fact]
    public async Task FailedLoadClearsPreviousAvailabilityAndReportsFalse()
    {
        using TemporaryGame game = new();
        using PosePreview preview = new();
        FieldInfo frame = typeof(PosePreview).GetField(
            "_frame", BindingFlags.Instance | BindingFlags.NonPublic)!;
        FieldInfo applied = typeof(PosePreview).GetField(
            "_applied", BindingFlags.Instance | BindingFlags.NonPublic)!;
        frame.SetValue(preview, 7);
        applied.SetValue(preview, true);

        bool loaded = await preview.LoadAsync(
            game.Profile,
            Array.Empty<AssetEntry>(),
            Entry(),
            0x1234,
            Entry(),
            CancellationToken.None);

        Assert.False(loaded);
        Assert.False(preview.HasPose);
        Assert.False(preview.IsApplied);
        Assert.False(preview.SetFrame(0));
        Assert.Equal(0, preview.Frame);
        Assert.Equal(0, preview.FrameCount);
    }

    [Fact]
    public void UnavailableSkinBodyFailsWithBodyErrorBeforeOpeningTheBody()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        AssetEntry unavailable = skin with
        {
            BodyArchivePath = Path.Combine(
                Path.GetDirectoryName(skin.ArchivePath)!, "never-open-skin.dpc"),
            BodyError = "COMMON.DPC is missing.",
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            PoseScene.Load(
                game.Profile,
                [unavailable, mesh],
                unavailable,
                skeletonRoot,
                CancellationToken.None));

        Assert.Contains(unavailable.NameHash.ToString("X16"), error.Message);
        Assert.Contains("COMMON.DPC is missing.", error.Message);
    }

    [Fact]
    public void UnavailableMeshAliasDoesNotSuppressAvailableBody()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        AssetEntry unavailable = mesh with
        {
            BodyArchivePath = Path.Combine(
                Path.GetDirectoryName(mesh.ArchivePath)!, "never-open-mesh.dpc"),
            BodyError = "COMMON.DPC is missing.",
        };

        PoseScene scene = PoseScene.Load(
            game.Profile,
            [skin, unavailable, mesh],
            skin,
            skeletonRoot,
            CancellationToken.None);

        Assert.NotEmpty(scene.BindPose.Positions);
        Assert.Contains(
            "unavailable occurrence",
            Assert.Single(scene.Diagnostics),
            StringComparison.Ordinal);
    }

    [Fact]
    public void UnavailableMeshWithoutAnAvailableAliasFailsWithBodyError()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        AssetEntry unavailable = mesh with
        {
            BodyArchivePath = Path.Combine(
                Path.GetDirectoryName(mesh.ArchivePath)!, "never-open-mesh.dpc"),
            BodyError = "COMMON.DPC is missing.",
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            PoseScene.Load(
                game.Profile,
                [skin, unavailable],
                skin,
                skeletonRoot,
                CancellationToken.None));

        Assert.Contains(mesh.NameHash.ToString("X16"), error.Message);
        Assert.Contains("COMMON.DPC is missing.", error.Message);
    }

    [Fact]
    public void AmbiguousMeshHashFailsInsteadOfPickingTheFirstBody()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        string secondPath = Path.Combine(
            Path.GetDirectoryName(mesh.ArchivePath)!, "pose-mesh-copy.DPC");
        File.Copy(mesh.ArchivePath, secondPath, overwrite: true);
        AssetEntry second = mesh with
        {
            ArchivePath = secondPath,
            BodyArchivePath = secondPath,
        };

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            PoseScene.Load(
                game.Profile,
                [skin, mesh, second],
                skin,
                skeletonRoot,
                CancellationToken.None));

        Assert.Contains("ambiguous", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Path.GetFileName(mesh.ArchivePath), error.Message);
        Assert.Contains(Path.GetFileName(secondPath), error.Message);
    }

    [Fact]
    public void AmbiguousSkeletonHashFailsInsteadOfPickingTheFirstBody()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        string skeletonPath = Path.Combine(game.Root, "DATAS", "pose-skeleton.DPC");
        string secondPath = Path.Combine(game.Root, "DATAS", "pose-skeleton-copy.DPC");
        File.Copy(skeletonPath, secondPath, overwrite: true);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            PoseScene.Load(
                game.Profile,
                [skin, mesh],
                skin,
                skeletonRoot,
                CancellationToken.None));

        Assert.Contains("ambiguous", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Path.GetFileName(skeletonPath), error.Message);
        Assert.Contains(Path.GetFileName(secondPath), error.Message);
    }

    [Fact]
    public async Task UnavailableAnimationBodyIsRejectedBeforeOpeningTheBody()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        using PosePreview preview = new();
        AssetEntry animation = Entry() with
        {
            BodyArchivePath = Path.Combine(
                Path.GetDirectoryName(skin.ArchivePath)!, "never-open-animation.dpc"),
            BodyError = "COMMON.DPC is missing.",
        };

        bool loaded = await preview.LoadAsync(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            animation,
            CancellationToken.None);

        Assert.False(loaded);
        Assert.Contains("COMMON.DPC is missing.", PreviewMessage(preview));
        Assert.DoesNotContain("Could not find file", PreviewMessage(preview));
    }

    [Fact]
    public async Task DisposedBlockedLoadIsCanceledAndDoesNotPublish()
    {
        using TemporaryGame game = new();
        using ManualResetEventSlim started = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken observed = default;
        PosePreview preview = new(token =>
        {
            observed = token;
            started.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("blocked pose load was not released");
            }

            token.ThrowIfCancellationRequested();
        });

        try
        {
            Task<bool> load = preview.LoadAsync(
                game.Profile,
                Array.Empty<AssetEntry>(),
                Entry(),
                0x1234,
                Entry(),
                CancellationToken.None);
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)), "pose load did not block.");
            preview.Dispose();

            Assert.True(
                SpinWait.SpinUntil(
                    () => observed.IsCancellationRequested,
                    TimeSpan.FromSeconds(10)),
                "dispose did not cancel the blocked pose load.");
            release.Set();
            Assert.False(await load);
            Assert.False(preview.HasPose);
            Assert.False(preview.IsApplied);
        }
        finally
        {
            release.Set();
            preview.Dispose();
        }
    }

    [Fact]
    public async Task ClearCancelsBlockedLoadAndDoesNotPublish()
    {
        using TemporaryGame game = new();
        using ManualResetEventSlim started = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken observed = default;
        using PosePreview preview = new(token =>
        {
            observed = token;
            started.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("blocked pose load was not released");
            }
        });

        Task<bool> load = preview.LoadAsync(
            game.Profile,
            Array.Empty<AssetEntry>(),
            Entry(),
            0x1234,
            Entry(),
            CancellationToken.None);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)), "pose load did not block.");
        preview.Clear();
        Assert.True(
            SpinWait.SpinUntil(
                () => observed.IsCancellationRequested,
                TimeSpan.FromSeconds(10)),
            "clear did not cancel the blocked pose load.");
        release.Set();

        Assert.False(await load);
        Assert.False(preview.HasPose);
        Assert.False(preview.IsApplied);
    }

    [Fact]
    public async Task LoadAfterDisposeReturnsFalse()
    {
        using TemporaryGame game = new();
        PosePreview preview = new();
        preview.Dispose();

        Assert.False(await preview.LoadAsync(
            game.Profile,
            Array.Empty<AssetEntry>(),
            Entry(),
            0x1234,
            Entry(),
            CancellationToken.None));
        Assert.False(preview.HasPose);
    }

    [Fact]
    public async Task CompletedLoadAfterDisposeIsDiscarded()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        using ManualResetEventSlim loaded = new(false);
        using ManualResetEventSlim release = new(false);
        PosePreview preview = new(
            null,
            () =>
            {
                loaded.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("completed pose load was not released");
                }
            });
        AnimationClip clip = new(1f, 30, 1, 30, [], 0);

        try
        {
            Task<bool> load = preview.LoadAsync(
                game.Profile,
                [skin, mesh],
                skin,
                skeletonRoot,
                clip,
                CancellationToken.None);
            Assert.True(
                loaded.Wait(TimeSpan.FromSeconds(10)),
                "pose load did not reach the completion gate.");
            preview.Dispose();
            release.Set();

            Assert.False(await load);
            Assert.False(preview.HasPose);
            Assert.False(preview.IsApplied);
        }
        finally
        {
            release.Set();
            preview.Dispose();
        }
    }

    [Fact]
    public async Task CompletedLoadAfterClearIsDiscarded()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        using ManualResetEventSlim loaded = new(false);
        using ManualResetEventSlim release = new(false);
        using PosePreview preview = new(
            null,
            () =>
            {
                loaded.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("completed pose load was not released");
                }
            });
        AnimationClip clip = new(1f, 30, 1, 30, [], 0);

        Task<bool> load = preview.LoadAsync(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            clip,
            CancellationToken.None);
        Assert.True(
            loaded.Wait(TimeSpan.FromSeconds(10)),
            "pose load did not reach the completion gate.");
        preview.Clear();
        release.Set();

        Assert.False(await load);
        Assert.Null(Field<object?>(preview, "_scene"));
        Assert.False(preview.HasPose);
    }

    [Fact]
    public async Task CompletedSupersededLoadDoesNotReplaceTheWinner()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        using ManualResetEventSlim firstAfter = new(false);
        using ManualResetEventSlim releaseFirst = new(false);
        using ManualResetEventSlim secondBefore = new(false);
        using ManualResetEventSlim releaseSecond = new(false);
        int beforeCalls = 0;
        int afterCalls = 0;
        using PosePreview preview = new(
            token =>
            {
                if (Interlocked.Increment(ref beforeCalls) == 2)
                {
                    secondBefore.Set();
                    if (!releaseSecond.Wait(TimeSpan.FromSeconds(10)))
                    {
                        throw new TimeoutException("second pose load was not released");
                    }
                }

                token.ThrowIfCancellationRequested();
            },
            () =>
            {
                if (Interlocked.Increment(ref afterCalls) == 1)
                {
                    firstAfter.Set();
                    if (!releaseFirst.Wait(TimeSpan.FromSeconds(10)))
                    {
                        throw new TimeoutException("first pose load was not released");
                    }
                }
            });
        AnimationClip clip = new(1f, 30, 1, 30, [], 0);

        Task<bool> first = preview.LoadAsync(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            clip,
            CancellationToken.None);
        Assert.True(firstAfter.Wait(TimeSpan.FromSeconds(10)), "first load did not block.");
        Task<bool> second = preview.LoadAsync(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            clip,
            CancellationToken.None);
        releaseFirst.Set();
        Assert.True(
            secondBefore.Wait(TimeSpan.FromSeconds(10)),
            "second load did not acquire the worker gate.");

        Assert.False(await first);
        Assert.Null(Field<object?>(preview, "_scene"));
        Assert.False(preview.HasPose);
        releaseSecond.Set();
        Assert.True(await second);
        Assert.True(preview.HasPose);
    }

    [Fact]
    public async Task TwentySelectionBurstKeepsOneWorkerAndPublishesTheNewest()
    {
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        using ManualResetEventSlim started = new(false);
        using ManualResetEventSlim release = new(false);
        int calls = 0;
        int active = 0;
        int peak = 0;
        using PosePreview preview = new(token =>
        {
            int current = Interlocked.Increment(ref active);
            int observed;
            while (current > (observed = Volatile.Read(ref peak))
                && Interlocked.CompareExchange(ref peak, current, observed) != observed)
            {
            }

            try
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    started.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(10)))
                    {
                        throw new TimeoutException("first pose load was not released");
                    }
                }

                token.ThrowIfCancellationRequested();
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });
        AnimationClip clip = new(1f, 30, 1, 30, [], 0);

        try
        {
            List<Task<bool>> loads = new();
            loads.Add(preview.LoadAsync(
                game.Profile, [skin, mesh], skin, skeletonRoot, clip,
                CancellationToken.None));
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)), "first pose load did not start.");
            for (int index = 1; index < 20; index++)
            {
                loads.Add(preview.LoadAsync(
                    game.Profile,
                    [skin, mesh],
                    skin,
                    skeletonRoot,
                    clip,
                    CancellationToken.None,
                    frame: index == 19 ? 7 : 0,
                    applied: index == 19));
            }

            release.Set();
            bool[] results = await Task.WhenAll(loads);
            Assert.Equal(1, Volatile.Read(ref peak));
            Assert.True(preview.HasPose);
            Assert.True(preview.IsApplied);
            Assert.Equal(7, preview.Frame);
            Assert.Contains(true, results);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task SupersededBlockedLoadIsCanceledAndCannotPublish()
    {
        using TemporaryGame game = new();
        using ManualResetEventSlim started = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken firstToken = default;
        int calls = 0;
        int active = 0;
        int maxActive = 0;
        using PosePreview preview = new(token =>
        {
            int current = Interlocked.Increment(ref active);
            int observed;
            while (current > (observed = Volatile.Read(ref maxActive))
                && Interlocked.CompareExchange(ref maxActive, current, observed) != observed)
            {
            }

            try
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstToken = token;
                    started.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(10)))
                    {
                        throw new TimeoutException("blocked pose load was not released");
                    }
                }

                token.ThrowIfCancellationRequested();
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        Task<bool> first = preview.LoadAsync(
            game.Profile,
            Array.Empty<AssetEntry>(),
            Entry(),
            0x1234,
            Entry(),
            CancellationToken.None);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)), "first pose load did not block.");

        Task<bool> second = preview.LoadAsync(
            game.Profile,
            Array.Empty<AssetEntry>(),
            Entry(),
            0x1234,
            Entry(),
            CancellationToken.None);
        Assert.True(
            SpinWait.SpinUntil(
                () => firstToken.IsCancellationRequested,
                TimeSpan.FromSeconds(10)),
            "a superseded pose load was not canceled.");
        (int Active, int Waiting, int GateCount) workerState = default;
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    workerState = preview.WorkerStateForTest;
                    return workerState.Active + workerState.Waiting >= 2;
                },
                TimeSpan.FromSeconds(10)),
            "the second pose worker did not start.");
        Assert.Equal(1, workerState.Active);
        Assert.Equal(1, workerState.Waiting);
        Assert.Equal(0, workerState.GateCount);
        Assert.Equal(1, Volatile.Read(ref active));
        Assert.Equal(1, Volatile.Read(ref maxActive));
        release.Set();

        Assert.False(await first);
        Assert.False(await second);
        Assert.Equal(1, Volatile.Read(ref maxActive));
        Assert.False(preview.HasPose);
        Assert.False(preview.IsApplied);
    }

    [Fact]
    public async Task ClipOverloadHasNoAnimationEntryAndReportsSkeletonFailure()
    {
        MethodInfo[] loads = typeof(PosePreview)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(method => method.Name == nameof(PosePreview.LoadAsync))
            .ToArray();
        MethodInfo clipLoad = Assert.Single(loads, method =>
        {
            ParameterInfo[] parameters = method.GetParameters();
            return parameters.Length == 8
                && parameters[4].ParameterType == typeof(AnimationClip);
        });
        Type[] expected =
        [
            typeof(GameProfile),
            typeof(IReadOnlyList<AssetEntry>),
            typeof(AssetEntry),
            typeof(ulong),
            typeof(AnimationClip),
            typeof(CancellationToken),
            typeof(int),
            typeof(bool),
        ];
        Assert.Equal(
            expected,
            clipLoad.GetParameters().Select(parameter => parameter.ParameterType));
        Assert.Single(
            clipLoad.GetParameters(),
            parameter => parameter.ParameterType == typeof(AssetEntry));
        Assert.Contains(loads, method =>
        {
            ParameterInfo[] parameters = method.GetParameters();
            return parameters.Length == 8
                && parameters[4].ParameterType == typeof(AssetEntry);
        });

        using TemporaryGame game = new();
        using PosePreview preview = new();
        AnimationClip clip = new(1f, 1, 1, 1, [], 0);

        bool loaded = await preview.LoadAsync(
            game.Profile,
            Array.Empty<AssetEntry>(),
            Entry(),
            0x1234,
            clip,
            CancellationToken.None);

        Assert.False(loaded);
        Assert.False(preview.HasPose);
        Assert.Equal(
            "skeleton 0x0000000000001234 was not found.",
            PreviewMessage(preview));
        Assert.DoesNotContain("no packed", PreviewMessage(preview));
    }

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        return (T)info.GetValue(target)!;
    }

    private static string? PreviewMessage(PosePreview preview)
    {
        FieldInfo viewField = typeof(PosePreview).GetField(
            "_view", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("_view not found.");
        object view = viewField.GetValue(preview)
            ?? throw new InvalidOperationException("_view has no value.");
        FieldInfo messageField = typeof(MeshView).GetField(
            "_message", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("_message not found.");
        return (string?)messageField.GetValue(view);
    }

    private static AssetEntry Entry() => new(
        @"C:\game\DATAS\A.DPC",
        @"C:\game\DATAS\A.DPC",
        false,
        new DpcEntry(1, AssetClass.Skin, 0, 0, 0, 0, 0, 0, 0),
        null,
        null);

}
