// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class GameSessionLoaderTests
{
    [Fact]
    public void StartLoadRequiresCallerContextAndDoesNotSupersede()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));

        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            Assert.Throws<InvalidOperationException>(
                () => loader.StartLoad(game.Profile, null));
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            Assert.Throws<InvalidOperationException>(
                () => loader.StartLoad(game.Profile, null));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(owner.Context);
        }

        Assert.True(loader.IsCurrent(load.Generation));
        Assert.False(call.Token.IsCancellationRequested);
        call.Release();
        PumpUntilComplete(owner, load);
        GameSessionLoadResult result = Result(load);
        Assert.Equal(GameSessionLoadStatus.Loaded, result.Status);
        Assert.True(loader.Publish(load.Generation, RequireSession(call)));
        loader.EndApply(load.Generation);
    }

    [Fact]
    public void StartLoadDuringApplyIsRejectedAndKeepsTheApply()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        PumpUntilComplete(owner, load);
        GameSession session = RequireSession(call);
        Assert.True(loader.Publish(load.Generation, session));
        Assert.True(loader.IsApplying);

        Assert.Throws<InvalidOperationException>(() => loader.StartLoad(game.Profile, null));

        Assert.True(loader.IsApplying);
        Assert.Same(session, loader.Current);
        Assert.False(session.IsDisposed);
        Assert.Null(Field<object?>(loader, "_active"));
        Assert.Null(Field<object?>(loader, "_pendingOperation"));
        loader.EndApply(load.Generation);
        Assert.False(loader.IsApplying);
        Assert.Same(session, loader.Current);
        Assert.False(session.IsDisposed);
        Assert.False(loader.IsLoading);
    }

    [Fact]
    public void PublishTransfersCandidateOnceAndRetiresPreviousUntilEndApply()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.Null(loader.Current);
        Assert.True(loader.IsLoading);
        Assert.Equal(1, first.Revision);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        Assert.Same(first, loader.Current);
        Assert.Throws<ObjectDisposedException>(() => _ = firstCall.Token.WaitHandle);
        loader.EndApply(firstLoad.Generation);

        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.Equal(2, second.Revision);
        Assert.Same(first, loader.Current);
        Assert.True(loader.Publish(secondLoad.Generation, second));
        Assert.Same(second, loader.Current);
        Assert.Throws<ObjectDisposedException>(() => _ = secondCall.Token.WaitHandle);
        Assert.False(first.IsDisposed);
        Assert.False(second.IsDisposed);

        loader.EndApply(secondLoad.Generation);

        Assert.True(first.IsDisposed);
        Assert.False(second.IsDisposed);
        Assert.Same(second, loader.Current);
    }

    [Fact]
    public void RevisionNotGreaterPublishCleansPendingWithoutReplacingCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);

        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, call => controlled.CreateSession(call, revision: 1));
        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.Equal(1, second.Revision);

        Assert.False(loader.Publish(secondLoad.Generation, second));

        Assert.Same(first, loader.Current);
        Assert.False(loader.IsLoading);
        Assert.True(second.IsDisposed);
        Assert.False(first.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => _ = secondCall.Token.WaitHandle);
    }

    [Fact]
    public void PublishRequiresPendingIdentity()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        ControlledLoad controlled = new(catalog);
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        PumpUntilComplete(owner, load);
        GameSession pending = RequireSession(call);
        GameSession impostor = GameSessionTestData.CreateSession(
            game.Profile, catalog, revision: 2);

        Assert.False(loader.Publish(load.Generation, impostor));
        Assert.True(loader.IsLoading);
        Assert.Null(loader.Current);
        Assert.False(impostor.IsDisposed);

        Assert.True(loader.Publish(load.Generation, pending));
        Assert.Same(pending, loader.Current);
        impostor.Dispose();
        loader.EndApply(load.Generation);
    }

    [Fact]
    public void DoublePublishReturnsFalseAndKeepsCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        PumpUntilComplete(owner, load);
        GameSession session = RequireSession(call);
        Assert.True(loader.Publish(load.Generation, session));

        Assert.False(loader.Publish(load.Generation, session));

        Assert.Same(session, loader.Current);
        Assert.False(session.IsDisposed);
        loader.EndApply(load.Generation);
        Assert.False(session.IsDisposed);
    }

    [Fact]
    public void StalePublishDoesNotTouchNewerPendingCandidate()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));
        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        Assert.True(firstCall.Token.IsCancellationRequested);

        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSessionLoadResult firstResult = Result(firstLoad);
        Assert.Equal(GameSessionLoadStatus.Superseded, firstResult.Status);
        GameSession first = RequireSession(firstCall);
        Assert.True(first.IsDisposed);
        Assert.False(loader.IsCurrent(firstLoad.Generation));

        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.Equal(GameSessionLoadStatus.Loaded, Result(secondLoad).Status);
        Assert.True(loader.IsLoading);
        Assert.True(loader.IsCurrent(secondLoad.Generation));

        Assert.False(loader.Publish(firstLoad.Generation, first));
        Assert.True(loader.IsLoading);
        Assert.Null(loader.Current);

        Assert.True(loader.Publish(secondLoad.Generation, second));
        Assert.Same(second, loader.Current);
        loader.EndApply(secondLoad.Generation);
    }

    [Fact]
    public void StartLoadDuringSupersedeCleanupIsRejected()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        int rejected = 0;
        GameSessionLoad? nested = null;
        (GameSessionLoad pendingLoad, ControlledLoad.Call pendingCall) = Start(
            loader,
            controlled,
            game,
            0,
            current => controlled.CreateSession(
                current,
                onCancel: () =>
                {
                    try
                    {
                        nested = loader.StartLoad(game.Profile, null);
                    }
                    catch (InvalidOperationException)
                    {
                        rejected++;
                    }
                }));
        pendingCall.Release();
        PumpUntilComplete(owner, pendingLoad);
        Assert.Equal(GameSessionLoadStatus.Loaded, Result(pendingLoad).Status);

        GameSessionLoad nextLoad = loader.StartLoad(game.Profile, null);

        Assert.Equal(1, rejected);
        Assert.Null(nested);
        object? active = Field<object?>(loader, "_active");
        Assert.NotNull(active);
        Assert.Equal(nextLoad.Generation, OperationGeneration(active));
        Assert.Equal(pendingLoad.Generation + 1, nextLoad.Generation);
        Assert.Null(Field<object?>(loader, "_pendingOperation"));
        Assert.Null(Field<object?>(loader, "_pending"));
        Assert.False(Field<bool>(loader, "_transitioning"));
        Assert.True(loader.IsLoading);
        Assert.True(loader.IsCurrent(nextLoad.Generation));

        Assert.True(controlled.WaitForCall(1), "the new load worker did not start");
        ControlledLoad.Call nextCall = controlled.CallAt(1);
        nextCall.Completion = Cooperative(controlled);
        nextCall.Release();
        PumpUntilComplete(owner, nextLoad);
        GameSession next = RequireSession(nextCall);
        Assert.True(loader.Publish(nextLoad.Generation, next));
        loader.EndApply(nextLoad.Generation);
        Assert.False(loader.IsLoading);
    }

    [Fact]
    public void StartLoadDuringAbandonCleanupLeavesNestedOperationActive()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        GameSessionLoad? nested = null;
        (GameSessionLoad pendingLoad, ControlledLoad.Call pendingCall) = Start(
            loader,
            controlled,
            game,
            0,
            current => controlled.CreateSession(
                current,
                onCancel: () => nested = loader.StartLoad(game.Profile, null)));
        pendingCall.Release();
        PumpUntilComplete(owner, pendingLoad);
        Assert.Equal(GameSessionLoadStatus.Loaded, Result(pendingLoad).Status);

        loader.Abandon(pendingLoad.Generation);

        GameSessionLoad started = nested
            ?? throw new InvalidOperationException("The nested load was not started.");
        object? active = Field<object?>(loader, "_active");
        Assert.NotNull(active);
        Assert.Equal(started.Generation, OperationGeneration(active));
        Assert.False(Field<bool>(loader, "_transitioning"));
        Assert.True(loader.IsLoading);
        Assert.True(loader.IsCurrent(started.Generation));

        Assert.True(controlled.WaitForCall(1), "the nested load worker did not start");
        ControlledLoad.Call nestedCall = controlled.CallAt(1);
        nestedCall.Completion = Cooperative(controlled);
        nestedCall.Release();
        PumpUntilComplete(owner, started);
        GameSession session = RequireSession(nestedCall);
        Assert.True(loader.Publish(started.Generation, session));
        loader.EndApply(started.Generation);
    }

    [Fact]
    public void StaleAbandonDoesNotCancelNewerOperation()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));
        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));

        loader.Abandon(firstLoad.Generation);

        Assert.False(secondCall.Token.IsCancellationRequested);
        Assert.True(loader.IsCurrent(secondLoad.Generation));
        Assert.True(loader.IsLoading);

        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        Assert.Equal(GameSessionLoadStatus.Superseded, Result(firstLoad).Status);
        Assert.True(RequireSession(firstCall).IsDisposed);

        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.True(loader.Publish(secondLoad.Generation, second));
        loader.EndApply(secondLoad.Generation);
    }

    [Fact]
    public void CloseDisposesPublishedCurrentSession()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        PumpUntilComplete(owner, load);
        GameSession session = RequireSession(call);
        Assert.True(loader.Publish(load.Generation, session));
        loader.EndApply(load.Generation);

        loader.Close();

        Assert.True(session.IsDisposed);
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
    }

    [Fact]
    public void DisposeDisposesPublishedCurrentSession()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        PumpUntilComplete(owner, load);
        GameSession session = RequireSession(call);
        Assert.True(loader.Publish(load.Generation, session));
        loader.EndApply(load.Generation);

        loader.Dispose();

        Assert.True(session.IsDisposed);
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
    }

    [Fact]
    public void AbandonActiveReleasesScopeAndRecoversIsLoading()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));

        loader.Abandon(load.Generation);

        Assert.False(loader.IsLoading);
        Assert.True(call.Token.IsCancellationRequested);

        // The worker is deliberately non-cooperative and can still observe this token.
        // Disposal here is the defect; the scope must stay alive until the worker exits.
        Assert.True(call.Token.WaitHandle.WaitOne(0));
        int lateCallbacks = 0;
        using (CancellationTokenRegistration registration =
            call.Token.Register(() => lateCallbacks++))
        {
            Assert.Equal(1, lateCallbacks);
        }

        Assert.False(load.Completion.IsCompleted);
        call.Release();
        PumpUntilComplete(owner, load);
        Assert.Equal(GameSessionLoadStatus.Superseded, Result(load).Status);
        Assert.True(RequireSession(call).IsDisposed);
        AssertTokenDisposed(call.Token);
    }

    [Fact]
    public void AbandonPendingDisposesCandidateAndKeepsCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);

        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);

        loader.Abandon(secondLoad.Generation);
        loader.Abandon(secondLoad.Generation + 1000);

        Assert.Same(first, loader.Current);
        Assert.False(loader.IsLoading);
        Assert.True(second.IsDisposed);
        Assert.False(first.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => _ = secondCall.Token.WaitHandle);
    }

    [Fact]
    public void AbandonDuringApplyDoesNotDisposeCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        PumpUntilComplete(owner, load);
        GameSession session = RequireSession(call);
        Assert.True(loader.Publish(load.Generation, session));

        loader.Abandon(load.Generation);

        Assert.True(loader.IsApplying);
        Assert.Same(session, loader.Current);
        Assert.False(session.IsDisposed);
        loader.EndApply(load.Generation);
    }

    [Fact]
    public void AbandonAfterDisposeIsNoOp()
    {
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        GameSessionLoader loader = new(controlled.Load);
        loader.Dispose();

        loader.Abandon(1);
    }

    [Fact]
    public void CloseDuringApplyDefersDisposalToEndApply()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);
        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.True(loader.Publish(secondLoad.Generation, second));

        loader.Close();

        Assert.Same(second, loader.Current);
        Assert.True(loader.IsLoading);
        Assert.False(first.IsDisposed);
        Assert.False(second.IsDisposed);

        loader.EndApply(firstLoad.Generation);
        Assert.True(loader.IsApplying);
        loader.EndApply(secondLoad.Generation);

        Assert.True(first.IsDisposed);
        Assert.True(second.IsDisposed);
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
        loader.Close();
    }

    [Fact]
    public void DisposeDuringApplyDefersDisposalToEndApply()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);
        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.True(loader.Publish(secondLoad.Generation, second));

        loader.Dispose();
        loader.Dispose();

        Assert.Same(second, loader.Current);
        Assert.True(loader.IsLoading);
        Assert.False(first.IsDisposed);
        Assert.False(second.IsDisposed);
        Assert.False(loader.IsCurrent(secondLoad.Generation));

        loader.EndApply(secondLoad.Generation);

        Assert.True(first.IsDisposed);
        Assert.True(second.IsDisposed);
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
    }

    [Fact]
    public void FailedLoadKeepsPreviousSessionAndReleasesScope()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);

        (GameSessionLoad failedLoad, ControlledLoad.Call failedCall) =
            Start(loader, controlled, game, 1, static _ =>
                throw new InvalidDataException("catalog failed"));
        failedCall.Release();
        PumpUntilComplete(owner, failedLoad);
        GameSessionLoadResult failed = Result(failedLoad);

        Assert.Equal(GameSessionLoadStatus.Failed, failed.Status);
        Assert.Equal("catalog failed", failed.Error);
        Assert.Same(first, loader.Current);
        Assert.False(first.IsDisposed);
        Assert.False(loader.IsLoading);
        Assert.Throws<ObjectDisposedException>(() => _ = failedCall.Token.WaitHandle);
    }

    [Fact]
    public void RevisionsIncrementOnlyOnPublication()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);
        Assert.Equal(1, first.Revision);

        (GameSessionLoad failedLoad, ControlledLoad.Call failedCall) =
            Start(loader, controlled, game, 1, static _ =>
                throw new InvalidDataException("catalog failed"));
        failedCall.Release();
        PumpUntilComplete(owner, failedLoad);
        Assert.Equal(GameSessionLoadStatus.Failed, Result(failedLoad).Status);
        Assert.Same(first, loader.Current);
        Assert.Equal(1, first.Revision);

        (GameSessionLoad thirdLoad, ControlledLoad.Call thirdCall) =
            Start(loader, controlled, game, 2, Cooperative(controlled));
        thirdCall.Release();
        PumpUntilComplete(owner, thirdLoad);
        GameSession third = RequireSession(thirdCall);
        Assert.Equal(2, third.Revision);
        Assert.True(loader.Publish(thirdLoad.Generation, third));
        loader.EndApply(thirdLoad.Generation);
    }

    [Fact]
    public void UnexpectedFaultPropagatesAndLaterLoadCanStart()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad failedLoad, ControlledLoad.Call failedCall) =
            Start(loader, controlled, game, 0, static _ =>
                throw new InvalidOperationException("boom"));
        failedCall.Release();
        PumpUntilComplete(owner, failedLoad);

        Assert.Throws<InvalidOperationException>(
            () => failedLoad.Completion.GetAwaiter().GetResult());
        Assert.False(loader.IsLoading);
        Assert.Throws<ObjectDisposedException>(() => _ = failedCall.Token.WaitHandle);

        (GameSessionLoad nextLoad, ControlledLoad.Call nextCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        nextCall.Release();
        PumpUntilComplete(owner, nextLoad);
        GameSession next = RequireSession(nextCall);
        Assert.True(loader.Publish(nextLoad.Generation, next));
        loader.EndApply(nextLoad.Generation);
    }

    [Fact]
    public void UncancelledOperationCanceledFaultsInsteadOfCancelled()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, static _ =>
                throw new OperationCanceledException("not requested"));
        call.Release();
        PumpUntilComplete(owner, load);

        Assert.Throws<OperationCanceledException>(
            () => load.Completion.GetAwaiter().GetResult());
        Assert.False(loader.IsLoading);
        Assert.Null(loader.Current);
        AssertTokenDisposed(call.Token);
    }

    [Fact]
    public void WrongThreadCompletionDisposesCandidateAndAbandonRecovers()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        Assert.True(owner.Context.WaitForPost(1, TimeSpan.FromSeconds(10)));

        Task pump = Task.Run(owner.Context.PumpAll);
        WaitForTask(pump, "wrong-thread pump did not finish");

        InvalidOperationException fault = Assert.Throws<InvalidOperationException>(
            () => load.Completion.GetAwaiter().GetResult());
        Assert.Null(fault.InnerException);
        GameSession candidate = RequireSession(call);
        Assert.True(candidate.IsDisposed);
        Assert.True(loader.IsLoading);
        AssertTokenDisposed(call.Token);

        loader.Abandon(load.Generation);
        Assert.False(loader.IsLoading);
        Assert.Null(loader.Current);
        AssertTokenDisposed(call.Token);
    }

    [Fact]
    public void ClosedDuringPendingDisposesCandidate()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        PumpUntilComplete(owner, load);
        GameSession session = RequireSession(call);
        Assert.Equal(GameSessionLoadStatus.Loaded, Result(load).Status);

        loader.Close();

        Assert.True(session.IsDisposed);
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
        Assert.False(loader.IsCurrent(load.Generation));
        Assert.False(loader.Publish(load.Generation, session));
        Assert.Null(loader.Current);
        Assert.Throws<ObjectDisposedException>(() => _ = call.Token.WaitHandle);
    }

    [Fact]
    public void NonCooperativeCompletionAfterCloseIsSuperseded()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));

        loader.Close();
        loader.Close();
        Assert.True(call.Token.IsCancellationRequested);
        Assert.False(loader.IsCurrent(load.Generation));
        Assert.True(call.Token.WaitHandle.WaitOne(0));
        int lateCallbacks = 0;
        using (CancellationTokenRegistration registration =
            call.Token.Register(() => lateCallbacks++))
        {
            Assert.Equal(1, lateCallbacks);
        }

        Assert.False(load.Completion.IsCompleted);
        call.Release();
        PumpUntilComplete(owner, load);

        Assert.Equal(GameSessionLoadStatus.Superseded, Result(load).Status);
        Assert.True(RequireSession(call).IsDisposed);
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
        Assert.False(load.Completion.IsFaulted);
        AssertTokenDisposed(call.Token);
    }

    [Fact]
    public void DisposeDuringActiveLoadPublishesNothing()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));

        loader.Dispose();
        loader.Dispose();

        Assert.True(call.Token.IsCancellationRequested);
        Assert.False(loader.IsCurrent(load.Generation));
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
        Assert.True(call.Token.WaitHandle.WaitOne(0));
        int lateCallbacks = 0;
        using (CancellationTokenRegistration registration =
            call.Token.Register(() => lateCallbacks++))
        {
            Assert.Equal(1, lateCallbacks);
        }

        Assert.False(load.Completion.IsCompleted);
        call.Release();
        PumpUntilComplete(owner, load);
        Assert.Equal(GameSessionLoadStatus.Superseded, Result(load).Status);
        Assert.True(RequireSession(call).IsDisposed);
        Assert.False(load.Completion.IsFaulted);
        AssertTokenDisposed(call.Token);
        Assert.Null(loader.Current);
    }

    [Fact]
    public void ThrowingCancellationCallbackDuringCloseClearsStateAndRethrows()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        int callbacks = 0;
        (GameSessionLoad load, ControlledLoad.Call call) = Start(
            loader,
            controlled,
            game,
            0,
            current => controlled.CreateSession(
                current,
                onCancel: () =>
                {
                    Interlocked.Increment(ref callbacks);
                    throw new InvalidOperationException("callback failed");
                }));
        call.Release();
        PumpUntilComplete(owner, load);
        GameSession session = RequireSession(call);

        Assert.Throws<AggregateException>(loader.Close);

        Assert.Equal(1, callbacks);
        Assert.True(session.IsDisposed);
        Assert.False(loader.IsLoading);
        Assert.Null(loader.Current);
        loader.Close();
    }

    [Fact]
    public void ThrowingCancellationCallbackDuringSupersedeClearsStateAndRethrows()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        int callbacks = 0;
        (GameSessionLoad load, ControlledLoad.Call call) = Start(
            loader,
            controlled,
            game,
            0,
            current => controlled.CreateSession(
                current,
                onCancel: () =>
                {
                    Interlocked.Increment(ref callbacks);
                    throw new InvalidOperationException("callback failed");
                }));
        call.Release();
        PumpUntilComplete(owner, load);
        GameSession session = RequireSession(call);

        Assert.Throws<AggregateException>(() => loader.StartLoad(game.Profile, null));

        Assert.Equal(1, callbacks);
        Assert.True(session.IsDisposed);
        Assert.False(loader.IsLoading);
        Assert.Null(loader.Current);

        (GameSessionLoad nextLoad, ControlledLoad.Call nextCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        nextCall.Release();
        PumpUntilComplete(owner, nextLoad);
        GameSession next = RequireSession(nextCall);
        Assert.True(loader.Publish(nextLoad.Generation, next));
        loader.EndApply(nextLoad.Generation);
    }

    [Fact]
    public void ThrowingCancellationCallbackDuringEndApplyClearsStateAndRethrows()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        int callbacks = 0;
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) = Start(
            loader,
            controlled,
            game,
            0,
            current => controlled.CreateSession(
                current,
                onCancel: () =>
                {
                    Interlocked.Increment(ref callbacks);
                    throw new InvalidOperationException("callback failed");
                }));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);

        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.True(loader.Publish(secondLoad.Generation, second));

        Assert.Throws<AggregateException>(() =>
            loader.EndApply(secondLoad.Generation));

        Assert.Equal(1, callbacks);
        Assert.True(first.IsDisposed);
        Assert.False(second.IsDisposed);
        Assert.False(loader.IsApplying);
        Assert.Same(second, loader.Current);
    }

    [Fact]
    public void OperationScopeIsReleasedExactlyOnceAcrossSupersedeAndClose()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));
        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));

        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        Assert.Equal(GameSessionLoadStatus.Superseded, Result(firstLoad).Status);
        Assert.True(RequireSession(firstCall).IsDisposed);
        Assert.False(firstLoad.Completion.IsFaulted);
        AssertTokenDisposed(firstCall.Token);

        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        Assert.Equal(GameSessionLoadStatus.Loaded, Result(secondLoad).Status);
        GameSession second = RequireSession(secondCall);
        Assert.True(loader.Publish(secondLoad.Generation, second));
        AssertTokenDisposed(secondCall.Token);
        loader.EndApply(secondLoad.Generation);
        Assert.Same(second, loader.Current);
        Assert.False(second.IsDisposed);

        loader.Close();
        loader.Close();
        Assert.True(second.IsDisposed);
        Assert.False(firstLoad.Completion.IsFaulted);
        Assert.False(secondLoad.Completion.IsFaulted);
        AssertNullLoaderState(loader);

        loader.Dispose();
        loader.Dispose();
        AssertNullLoaderState(loader);
    }

    [Fact]
    public void AbandonCancellationCallbackCanUseTokenUntilWorkerExit()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));
        int callbacks = 0;
        List<Exception> callbackFaults = new();
        using CancellationTokenRegistration registration = call.Token.Register(() =>
        {
            try
            {
                Interlocked.Increment(ref callbacks);
                Assert.True(call.Token.IsCancellationRequested);
                Assert.True(call.Token.WaitHandle.WaitOne(0));
                using CancellationTokenRegistration nested =
                    call.Token.Register(static () => { });
            }
            catch (Exception ex)
            {
                callbackFaults.Add(ex);
            }
        });

        loader.Abandon(load.Generation);

        Assert.Equal(1, callbacks);
        Assert.Empty(callbackFaults);
        Assert.True(call.Token.WaitHandle.WaitOne(0));
        Assert.False(load.Completion.IsCompleted);
        int lateCallbacks = 0;
        using (CancellationTokenRegistration late =
            call.Token.Register(() => lateCallbacks++))
        {
            Assert.Equal(1, lateCallbacks);
        }

        call.Release();
        PumpUntilComplete(owner, load);
        Assert.Equal(GameSessionLoadStatus.Superseded, Result(load).Status);
        Assert.True(RequireSession(call).IsDisposed);
        Assert.Equal(1, callbacks);
        AssertTokenDisposed(call.Token);
    }

    [Fact]
    public void SupersedeWhileWorkerBlockedKeepsOldTokenUsableUntilOldWorkerExit()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));
        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));

        AssertTokenCancelledAndUsable(firstCall.Token);
        Assert.False(secondCall.Token.IsCancellationRequested);
        Assert.False(secondCall.Token.WaitHandle.WaitOne(0));
        Assert.False(loader.IsCurrent(firstLoad.Generation));
        Assert.True(loader.IsCurrent(secondLoad.Generation));
        Assert.True(loader.IsLoading);
        Assert.False(firstLoad.Completion.IsCompleted);

        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        Assert.Equal(GameSessionLoadStatus.Superseded, Result(firstLoad).Status);
        Assert.True(RequireSession(firstCall).IsDisposed);
        Assert.False(firstLoad.Completion.IsFaulted);
        AssertTokenDisposed(firstCall.Token);
        Assert.False(secondCall.Token.IsCancellationRequested);

        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.True(loader.Publish(secondLoad.Generation, second));
        AssertTokenDisposed(secondCall.Token);
        loader.EndApply(secondLoad.Generation);
        Assert.False(second.IsDisposed);

        loader.Close();
        Assert.True(second.IsDisposed);
    }

    [Fact]
    public void NonCooperativeExitAfterCloseDisposesOperationScopeExactlyOnce()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        int sessionCancellations = 0;
        (GameSessionLoad load, ControlledLoad.Call call) = Start(
            loader,
            controlled,
            game,
            0,
            current => controlled.CreateSession(
                current,
                onCancel: () => Interlocked.Increment(ref sessionCancellations)));

        loader.Close();

        AssertTokenCancelledAndUsable(call.Token);
        Assert.False(load.Completion.IsCompleted);
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
        Assert.False(loader.IsCurrent(load.Generation));
        loader.Close();

        call.Release();
        PumpUntilComplete(owner, load);
        Assert.Equal(GameSessionLoadStatus.Superseded, Result(load).Status);
        Assert.True(RequireSession(call).IsDisposed);
        Assert.Equal(1, sessionCancellations);
        Assert.False(load.Completion.IsFaulted);
        AssertTokenDisposed(call.Token);
        Assert.Null(loader.Current);
    }

    [Fact]
    public void WorkerExitBeforePublishKeepsOwnerReferenceUntilPublication()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        PumpUntilComplete(owner, load);

        Assert.Equal(GameSessionLoadStatus.Loaded, Result(load).Status);
        Assert.Null(loader.Current);
        Assert.True(loader.IsLoading);
        GameSession session = RequireSession(call);
        Assert.False(session.IsDisposed);
        Assert.False(call.Token.IsCancellationRequested);
        Assert.False(call.Token.WaitHandle.WaitOne(0));
        using (CancellationTokenRegistration registration =
            call.Token.Register(static () => { }))
        {
        }

        Assert.True(loader.Publish(load.Generation, session));
        AssertTokenDisposed(call.Token);
        loader.EndApply(load.Generation);
        Assert.Same(session, loader.Current);
        Assert.False(session.IsDisposed);

        loader.Close();
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public void PendingAbandonAfterWorkerExitDisposesOperationScope()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        call.Release();
        PumpUntilComplete(owner, load);

        Assert.Equal(GameSessionLoadStatus.Loaded, Result(load).Status);
        Assert.Null(loader.Current);
        Assert.True(loader.IsLoading);
        GameSession session = RequireSession(call);
        Assert.False(call.Token.IsCancellationRequested);
        Assert.False(call.Token.WaitHandle.WaitOne(0));

        loader.Abandon(load.Generation);

        AssertTokenDisposed(call.Token);
        Assert.True(session.IsDisposed);
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
        Assert.False(loader.Publish(load.Generation, session));
    }

    [Fact]
    public void SchedulingFailureReleasesScopeAndLeavesLoaderRecoverable()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        bool failScheduling = true;
        CancellationToken scheduledToken = default;
        int scheduleCalls = 0;
        GameSessionLoader.SessionLoad load = (profile, revision, _, _) =>
            GameSessionTestData.CreateSession(profile, catalog, revision);
        using GameSessionLoader loader = new(
            load,
            (work, token) =>
            {
                Interlocked.Increment(ref scheduleCalls);
                if (failScheduling)
                {
                    scheduledToken = token;
                    _ = token.WaitHandle;
                    throw new InvalidOperationException("scheduler failed");
                }

                return Task.Run(work, token);
            });

        GameSessionLoad failedLoad = loader.StartLoad(game.Profile, null);
        PumpUntilComplete(owner, failedLoad);

        Assert.Equal(1, scheduleCalls);
        Assert.True(scheduledToken.CanBeCanceled);
        InvalidOperationException fault = Assert.Throws<InvalidOperationException>(
            () => failedLoad.Completion.GetAwaiter().GetResult());
        Assert.Equal("scheduler failed", fault.Message);
        AssertNullLoaderState(loader);
        AssertTokenDisposed(scheduledToken);

        failScheduling = false;
        GameSessionLoad recovered = loader.StartLoad(game.Profile, null);
        PumpUntilComplete(owner, recovered);
        GameSessionLoadResult result = Result(recovered);
        Assert.Equal(GameSessionLoadStatus.Loaded, result.Status);
        GameSession session = result.Session
            ?? throw new InvalidOperationException("The recovered load produced no session.");
        Assert.True(loader.Publish(recovered.Generation, session));
        loader.EndApply(recovered.Generation);
        Assert.Same(session, loader.Current);
        loader.Close();
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public void SchedulingFailureAfterReentrantAbandonDoesNotDoubleRelease()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        GameSessionLoader? assignedLoader = null;
        CancellationToken scheduledToken = default;
        GameSessionLoader.SessionLoad load = (profile, revision, _, _) =>
            GameSessionTestData.CreateSession(profile, catalog, revision);
        using GameSessionLoader loader = new(
            load,
            (work, token) =>
            {
                scheduledToken = token;
                GameSessionLoader current = assignedLoader
                    ?? throw new InvalidOperationException("The loader was not assigned.");
                object operation = Field<object>(current, "_active");
                current.Abandon(OperationGeneration(operation));
                _ = token.WaitHandle;
                throw new InvalidOperationException("scheduler failed");
            });
        assignedLoader = loader;

        GameSessionLoad failedLoad = loader.StartLoad(game.Profile, null);
        PumpUntilComplete(owner, failedLoad);

        // A missing worker retain would dispose the scope during Abandon; the worker release in
        // the scheduling-failure finally block would then fault the completion with a double
        // release instead of producing the superseded result below.
        Assert.False(failedLoad.Completion.IsFaulted);
        GameSessionLoadResult result = Result(failedLoad);
        Assert.Equal(GameSessionLoadStatus.Superseded, result.Status);
        Assert.Null(result.Session);
        AssertTokenDisposed(scheduledToken);
        AssertNullLoaderState(loader);
    }

    [Fact]
    public void FailApplyReturnsBothSessionCleanupFaults()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);

        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.True(loader.Publish(secondLoad.Generation, second));
        Assert.True(loader.IsApplying);

        InvalidOperationException retiredCallbackFault = new("retired callback failed");
        InvalidOperationException currentCallbackFault = new("current callback failed");
        _ = first.Token.Register(() => throw retiredCallbackFault);
        _ = second.Token.Register(() => throw currentCallbackFault);

        Assert.True(loader.FailApply(secondLoad.Generation, out Exception? cleanupFault));

        AggregateException aggregate = Assert.IsType<AggregateException>(cleanupFault);
        AggregateException flattened = aggregate.Flatten();
        Assert.Contains(
            flattened.InnerExceptions, fault => ReferenceEquals(fault, retiredCallbackFault));
        Assert.Contains(
            flattened.InnerExceptions, fault => ReferenceEquals(fault, currentCallbackFault));
        Assert.True(first.IsDisposed);
        Assert.True(second.IsDisposed);
        AssertNullLoaderState(loader);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeferredWorkerCancelledBeforeRunIsSupersededAndDisposed(bool cooperative)
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        TaskCompletionSource<GameSession> deferred =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<GameSession>? scheduled = null;
        CancellationToken scheduledToken = default;
        GameSessionLoader.SessionLoad load = (profile, revision, _, token) =>
        {
            if (cooperative)
            {
                token.ThrowIfCancellationRequested();
            }

            return GameSessionTestData.CreateSession(profile, catalog, revision);
        };
        using GameSessionLoader loader = new(
            load,
            (work, token) =>
            {
                scheduled = work;
                scheduledToken = token;
                return deferred.Task;
            });

        GameSessionLoad sessionLoad = loader.StartLoad(game.Profile, null);
        Func<GameSession> work = scheduled
            ?? throw new InvalidOperationException("The scheduler did not capture the work.");
        Assert.False(scheduledToken.IsCancellationRequested);

        loader.Abandon(sessionLoad.Generation);

        Assert.True(scheduledToken.IsCancellationRequested);
        Assert.True(scheduledToken.WaitHandle.WaitOne(0));
        Assert.False(sessionLoad.Completion.IsCompleted);

        GameSession? returned = null;
        try
        {
            GameSession scheduledSession = work();
            returned = scheduledSession;
            deferred.SetResult(scheduledSession);
        }
        catch (OperationCanceledException ex)
        {
            deferred.SetException(ex);
        }

        PumpUntilComplete(owner, sessionLoad);
        GameSessionLoadResult result = Result(sessionLoad);
        Assert.Equal(GameSessionLoadStatus.Superseded, result.Status);
        Assert.Null(result.Session);
        if (returned is not null)
        {
            Assert.True(returned.IsDisposed);
        }

        AssertTokenDisposed(scheduledToken);
        AssertNullLoaderState(loader);
    }

    [Fact]
    public void IsLoadActiveTracksOnlyTheOwningOperation()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));

        Assert.True(loader.IsLoadActive(load.Generation));
        Assert.True(loader.IsCurrent(load.Generation));
        Assert.False(loader.IsLoadActive(load.Generation + 1));

        call.Release();
        PumpUntilComplete(owner, load);

        // Handoff ends active ownership even though the generation is still current until a
        // later load, close, abandon or failed apply advances it.
        Assert.False(loader.IsLoadActive(load.Generation));
        Assert.True(loader.IsCurrent(load.Generation));
        GameSession session = RequireSession(call);
        Assert.True(loader.Publish(load.Generation, session));
        Assert.False(loader.IsLoadActive(load.Generation));
        loader.EndApply(load.Generation);
    }

    [Fact]
    public void AbandonInvalidatesGenerationBeforeCancellationCallbacks()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        int generation = 0;
        bool currentDuringCallback = true;
        bool activeDuringCallback = true;
        (GameSessionLoad load, ControlledLoad.Call call) = Start(
            loader,
            controlled,
            game,
            0,
            current => controlled.CreateSession(
                current,
                onCancel: () =>
                {
                    currentDuringCallback = loader.IsCurrent(generation);
                    activeDuringCallback = loader.IsLoadActive(generation);
                }));
        call.Release();
        PumpUntilComplete(owner, load);
        Assert.Equal(GameSessionLoadStatus.Loaded, Result(load).Status);
        generation = load.Generation;

        loader.Abandon(generation);

        Assert.False(currentDuringCallback);
        Assert.False(activeDuringCallback);
        Assert.False(loader.IsCurrent(generation));
        Assert.False(loader.IsLoadActive(generation));
        Assert.True(RequireSession(call).IsDisposed);
    }

    [Fact]
    public void StartLoadInvalidatesThePreviousGenerationBeforeCleanupCallbacks()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        int generation = 0;
        bool currentDuringCallback = true;
        bool activeDuringCallback = true;
        (GameSessionLoad pending, ControlledLoad.Call pendingCall) = Start(
            loader,
            controlled,
            game,
            0,
            current => controlled.CreateSession(
                current,
                onCancel: () =>
                {
                    currentDuringCallback = loader.IsCurrent(generation);
                    activeDuringCallback = loader.IsLoadActive(generation);
                }));
        pendingCall.Release();
        PumpUntilComplete(owner, pending);
        Assert.Equal(GameSessionLoadStatus.Loaded, Result(pending).Status);
        generation = pending.Generation;

        GameSessionLoad next = loader.StartLoad(game.Profile, null);

        Assert.False(currentDuringCallback);
        Assert.False(activeDuringCallback);
        Assert.False(loader.IsCurrent(generation));
        Assert.True(controlled.WaitForCall(1), "the superseding load worker did not start");
        ControlledLoad.Call nextCall = controlled.CallAt(1);
        nextCall.Completion = Cooperative(controlled);
        nextCall.Release();
        PumpUntilComplete(owner, next);
        GameSession nextSession = RequireSession(nextCall);
        Assert.True(loader.Publish(next.Generation, nextSession));
        loader.EndApply(next.Generation);
    }

    [Fact]
    public void FailedLoadRevisionCanRepeatForTheNextLoadAndReferenceRemainsAuthority()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        ControlledLoad controlled = new(catalog);
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);

        (GameSessionLoad failedLoad, ControlledLoad.Call failedCall) = Start(
            loader,
            controlled,
            game,
            1,
            static _ => throw new InvalidDataException("catalog failed"));
        failedCall.Release();
        PumpUntilComplete(owner, failedLoad);
        Assert.Equal(GameSessionLoadStatus.Failed, Result(failedLoad).Status);

        (GameSessionLoad thirdLoad, ControlledLoad.Call thirdCall) =
            Start(loader, controlled, game, 2, Cooperative(controlled));
        thirdCall.Release();
        PumpUntilComplete(owner, thirdLoad);
        GameSession third = RequireSession(thirdCall);

        // The failed candidate consumed revision 2; the next successful load repeats it because
        // the published session did not change. Revision is never publication identity.
        Assert.Equal(failedCall.Revision, third.Revision);
        GameSession impostor = GameSessionTestData.CreateSession(
            game.Profile, catalog, revision: third.Revision);
        try
        {
            Assert.False(loader.Publish(thirdLoad.Generation, impostor));
            Assert.True(loader.Publish(thirdLoad.Generation, third));
            Assert.Same(third, loader.Current);
        }
        finally
        {
            impostor.Dispose();
        }

        loader.EndApply(thirdLoad.Generation);
    }

    [Fact]
    public void FailedApplyReleasesRevisionForReuseButExactReferenceStillPublishes()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AssetCatalog catalog = GameSessionTestData.Catalog([]);
        ControlledLoad controlled = new(catalog);
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.Equal(1, first.Revision);
        Assert.True(loader.Publish(firstLoad.Generation, first));

        Assert.True(loader.FailApply(firstLoad.Generation, out Exception? cleanupFault));
        Assert.Null(cleanupFault);
        Assert.Null(loader.Current);
        Assert.True(first.IsDisposed);

        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.Equal(first.Revision, second.Revision);

        GameSession impostor = GameSessionTestData.CreateSession(
            game.Profile, catalog, revision: second.Revision);
        try
        {
            Assert.False(loader.Publish(secondLoad.Generation, impostor));
            Assert.True(loader.Publish(secondLoad.Generation, second));
            Assert.Same(second, loader.Current);
        }
        finally
        {
            impostor.Dispose();
        }

        loader.EndApply(secondLoad.Generation);
    }

    [Fact]
    public void EndApplyKeepsARetiredSessionTokenUsableUntilItsLeaseIsReleased()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad firstLoad, ControlledLoad.Call firstCall) =
            Start(loader, controlled, game, 0, Cooperative(controlled));
        firstCall.Release();
        PumpUntilComplete(owner, firstLoad);
        GameSession first = RequireSession(firstCall);
        Assert.True(loader.Publish(firstLoad.Generation, first));
        loader.EndApply(firstLoad.Generation);

        Assert.True(first.TryAcquireLease(out GameSessionLease? lease));
        GameSessionLease held = lease
            ?? throw new InvalidOperationException("The retired lease was not acquired.");

        (GameSessionLoad secondLoad, ControlledLoad.Call secondCall) =
            Start(loader, controlled, game, 1, Cooperative(controlled));
        secondCall.Release();
        PumpUntilComplete(owner, secondLoad);
        GameSession second = RequireSession(secondCall);
        Assert.True(loader.Publish(secondLoad.Generation, second));
        loader.EndApply(secondLoad.Generation);

        Assert.True(first.IsDisposed);
        Assert.Same(second, loader.Current);
        Assert.True(held.Token.IsCancellationRequested);
        Assert.True(
            first.Token.WaitHandle.WaitOne(0),
            "the retired lease must keep its token source alive after EndApply disposal");
        int callbacks = 0;
        using (CancellationTokenRegistration registration =
            held.Token.Register(() => callbacks++))
        {
            Assert.Equal(1, callbacks);
        }

        held.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = first.Token.WaitHandle);
    }

    [Fact]
    public void IsLoadActiveRequiresTheOwningGenerationToRemainCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        using GameSessionLoader loader = new(controlled.Load);
        (GameSessionLoad load, ControlledLoad.Call call) =
            Start(loader, controlled, game, 0, NonCooperative(controlled));

        object generationState = Field<object>(loader, "_generation");
        MethodInfo begin = generationState.GetType().GetMethod(
            "Begin", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException("LoadGeneration.Begin not found.");
        int advanced = (int)(begin.Invoke(generationState, null)
            ?? throw new InvalidOperationException("LoadGeneration.Begin returned null."));

        Assert.NotEqual(load.Generation, advanced);
        Assert.True(loader.IsLoading);
        Assert.False(
            loader.IsLoadActive(load.Generation),
            "an active reference alone must not keep a stale generation authoritative");

        call.Release();
        PumpUntilComplete(owner, load);
        Assert.Equal(GameSessionLoadStatus.Superseded, Result(load).Status);
        Assert.True(RequireSession(call).IsDisposed);
        Assert.False(loader.IsLoadActive(load.Generation));
    }

    [Fact]
    public void OwnerThreadChecksRejectEveryAffineMember()
    {
        using TemporaryGame game = new();
        ControlledLoad controlled = new(GameSessionTestData.Catalog([]));
        GameSessionLoader loader = new(controlled.Load);
        GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));

        Assert.IsType<InvalidOperationException>(CaptureOwnerFault(() => _ = loader.Current));
        Assert.IsType<InvalidOperationException>(CaptureOwnerFault(() => _ = loader.IsLoading));
        Assert.IsType<InvalidOperationException>(CaptureOwnerFault(() => _ = loader.IsApplying));
        Assert.IsType<InvalidOperationException>(
            CaptureOwnerFault(() => _ = loader.IsLoadActive(1)));
        Assert.IsType<InvalidOperationException>(
            CaptureOwnerFault(() => loader.StartLoad(game.Profile, null)));
        Assert.IsType<InvalidOperationException>(
            CaptureOwnerFault(() => loader.Publish(1, session)));
        Assert.IsType<InvalidOperationException>(
            CaptureOwnerFault(() => loader.Abandon(1)));
        Assert.IsType<InvalidOperationException>(
            CaptureOwnerFault(() => loader.EndApply(1)));
        Assert.IsType<InvalidOperationException>(
            CaptureOwnerFault(() => loader.FailApply(1, out _)));
        Assert.IsType<InvalidOperationException>(
            CaptureOwnerFault(loader.Close));
        Assert.IsType<InvalidOperationException>(
            CaptureOwnerFault(loader.Dispose));

        loader.Dispose();
        session.Dispose();
    }

    private static GameSessionLoadResult Result(GameSessionLoad load) =>
        load.Completion.GetAwaiter().GetResult();

    private static void AssertTokenCancelledAndUsable(CancellationToken token)
    {
        Assert.True(token.IsCancellationRequested);
        Assert.True(token.WaitHandle.WaitOne(0));
        int callbacks = 0;
        using CancellationTokenRegistration registration = token.Register(() => callbacks++);
        Assert.Equal(1, callbacks);
    }

    private static void AssertTokenDisposed(CancellationToken token)
    {
        // WaitHandle is the disposal oracle. Register on an already-cancelled token still runs
        // the callback inline after the source is disposed, so it cannot distinguish lifetime.
        Assert.Throws<ObjectDisposedException>(() => _ = token.WaitHandle);
    }

    private static void AssertNullLoaderState(GameSessionLoader loader)
    {
        Assert.Null(loader.Current);
        Assert.False(loader.IsLoading);
        Assert.False(loader.IsApplying);
        Assert.Null(Field<object?>(loader, "_active"));
        Assert.Null(Field<object?>(loader, "_pendingOperation"));
        Assert.Null(Field<object?>(loader, "_pending"));
        Assert.Null(Field<object?>(loader, "_current"));
        Assert.Null(Field<object?>(loader, "_retired"));
        Assert.False(Field<bool>(loader, "_applying"));
    }

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        object? value = info.GetValue(target);
        return value is null ? default! : (T)value;
    }

    private static int OperationGeneration(object operation)
    {
        PropertyInfo info = operation.GetType().GetProperty(
            "Generation", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException("LoadOperation.Generation not found.");
        return (int)(info.GetValue(operation)
            ?? throw new InvalidOperationException("LoadOperation.Generation was null."));
    }

    private static GameSession RequireSession(ControlledLoad.Call call) =>
        call.Session ?? throw new InvalidOperationException("The load produced no session.");

    private static (GameSessionLoad Load, ControlledLoad.Call Call) Start(
        GameSessionLoader loader,
        ControlledLoad controlled,
        TemporaryGame game,
        int index,
        Func<ControlledLoad.Call, GameSession> completion)
    {
        GameSessionLoad load = loader.StartLoad(game.Profile, null);
        Assert.True(controlled.WaitForCall(index), "the load worker did not start");
        ControlledLoad.Call call = controlled.CallAt(index);
        call.Completion = completion;
        return (load, call);
    }

    private static Func<ControlledLoad.Call, GameSession> Cooperative(
        ControlledLoad controlled) =>
        call =>
        {
            call.Token.ThrowIfCancellationRequested();
            return controlled.CreateSession(call);
        };

    private static Func<ControlledLoad.Call, GameSession> NonCooperative(
        ControlledLoad controlled) =>
        call => controlled.CreateSession(call);

    private static void WaitForTask(Task task, string because)
    {
        if (!task.Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException(because);
        }
    }

    private static void PumpUntilComplete(
        OwnerSynchronizationContext owner,
        GameSessionLoad load)
    {
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.Completion.IsCompleted,
            "the session load did not complete");
    }

    private static Exception? CaptureOwnerFault(Action action)
    {
        Exception? observed = null;
        Task task = Task.Run(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                observed = ex;
            }
        });
        Assert.True(task.Wait(TimeSpan.FromSeconds(10)), "owner check worker did not finish");
        return observed;
    }

    private sealed class ControlledLoad
    {
        private readonly object _gate = new();
        private readonly List<Call> _calls = new();
        private readonly AssetCatalog _catalog;

        public ControlledLoad(AssetCatalog catalog) => _catalog = catalog;

        public GameSession Load(
            GameProfile profile,
            int revision,
            IProgress<CatalogProgress>? progress,
            CancellationToken token)
        {
            Call call;
            lock (_gate)
            {
                call = new Call(_calls.Count, profile, revision, progress, token);
                _calls.Add(call);
            }

            call.MarkStarted();
            call.WaitForRelease();
            return call.Completion(call);
        }

        public bool WaitForCall(int index) =>
            SpinWait.SpinUntil(
                () =>
                {
                    lock (_gate)
                    {
                        return _calls.Count > index && _calls[index].Started.IsCompleted;
                    }
                },
                TimeSpan.FromSeconds(10));

        public Call CallAt(int index)
        {
            lock (_gate)
            {
                return _calls[index];
            }
        }

        public GameSession CreateSession(
            Call call,
            int? revision = null,
            Action? onCancel = null)
        {
            GameSession session = GameSession.Create(
                call.Profile,
                _catalog,
                revision ?? call.Revision,
                CancellationToken.None);
            call.Session = session;
            if (onCancel is not null)
            {
                _ = session.Token.Register(onCancel);
            }

            return session;
        }

        internal sealed class Call
        {
            private readonly TaskCompletionSource _started =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _release =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Call(
                int index,
                GameProfile profile,
                int revision,
                IProgress<CatalogProgress>? progress,
                CancellationToken token)
            {
                Index = index;
                Profile = profile;
                Revision = revision;
                Progress = progress;
                Token = token;
            }

            public int Index { get; }

            public GameProfile Profile { get; }

            public int Revision { get; }

            public IProgress<CatalogProgress>? Progress { get; }

            public CancellationToken Token { get; }

            public Task Started => _started.Task;

            public Func<Call, GameSession> Completion { get; set; } = static _ =>
                throw new InvalidOperationException("No completion behavior was configured.");

            public GameSession? Session { get; set; }

            public void MarkStarted() => _started.TrySetResult();

            public void Release() => _release.TrySetResult();

            public void WaitForRelease()
            {
                if (!_release.Task.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("The controlled load was not released.");
                }
            }
        }
    }
}
