// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class BrowserFormSessionTests
{
    [Fact]
    public void DefaultsWithNoSession()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);

        Assert.Null(Property<GameSession?>(form, "Session"));
        Assert.Null(Property<GameProfile?>(form, "Profile"));
        Assert.Null(Property<AssetCatalog?>(form, "Catalog"));
        Assert.Empty(Property<IReadOnlyList<AssetEntry>>(form, "Assets"));
        Assert.Empty(Property<IReadOnlyList<ArchiveChoice>>(form, "Archives"));
        Assert.Equal(0, Property<int>(form, "TotalTextureCount"));
        Assert.Empty(Property<IReadOnlyDictionary<string, int>>(form, "TextureCounts"));
        Assert.Empty(Property<IReadOnlyDictionary<string, int>>(form, "AnimationCounts"));
        Assert.Empty(Property<IReadOnlyDictionary<ulong, int>>(form, "AnimationOccurrences"));
        Assert.Empty(Property<IReadOnlyDictionary<ulong, AssetEntry>>(form, "MeshRows"));
        Assert.Empty(Property<IReadOnlyDictionary<string, int>>(form, "MeshCounts"));
        Assert.Empty(Property<IReadOnlyDictionary<string, int>>(form, "SkinCounts"));
        Assert.False(Property<bool>(form, "IsLoading"));
        Assert.False(Property<bool>(form, "IsApplying"));
    }

    [Fact]
    public void AfterCloseSessionIsNull()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSessionLoad load = loader.StartLoad(game.Profile, null);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.Completion.IsCompleted,
            "the default load did not complete");
        GameSessionLoadResult result = Result(load);
        Assert.Equal(GameSessionLoadStatus.Loaded, result.Status);
        GameSession session = result.Session
            ?? throw new InvalidOperationException("The default load produced no session.");
        Assert.True(loader.Publish(load.Generation, session));
        loader.EndApply(load.Generation);

        form.Close();
        form.Dispose();

        Assert.True(session.IsDisposed);
        Assert.Null(loader.Current);
        Assert.Null(Property<GameSession?>(form, "Session"));
        Assert.False(Property<bool>(form, "IsLoading"));
    }

    [Fact]
    public void GameSwitchCancelsPreviousTextureQueryAndDiscardsLateCompletion()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        List<CancellationToken> tokens = [];
        List<TaskCompletionSource<IReadOnlyList<AssetRow>>> gates = [];
        BrowserListQueries queries = new(
            textureScheduler: (_, token) =>
            {
                tokens.Add(token);
                TaskCompletionSource<IReadOnlyList<AssetRow>> gate = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                gates.Add(gate);
                return gate.Task;
            });
        using BrowserForm form = new(
            autoLoad: false, saveSettings: false, listQueries: queries);

        Task firstLoad = InvokeLoad(form, firstGame.Root);
        PumpUntilTask(owner, firstLoad);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => gates.Count == 1,
            "the first game did not start a texture query");
        GameSession first = Property<GameSession?>(form, "Session")
            ?? throw new InvalidOperationException("The first game produced no session.");
        Task staleCompletion = queries.LastTextureCompletion
            ?? throw new InvalidOperationException("The first texture query has no task.");

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        PumpUntilTask(owner, secondLoad);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => gates.Count == 2,
            "the second game did not start a texture query");

        Assert.True(tokens[0].IsCancellationRequested);
        Assert.False(tokens[1].IsCancellationRequested);
        Assert.True(first.IsDisposed);
        Assert.NotSame(first, Property<GameSession?>(form, "Session"));
        AssetList list = Field<AssetList>(form, "_textureList");

        gates[0].TrySetResult([new AssetRow("stale", ["stale"], null)]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => staleCompletion.IsCompleted,
            "the stale texture completion did not finish");
        Assert.True(staleCompletion.IsCompletedSuccessfully);
        Assert.DoesNotContain(list.Rows, row => row.Key == "stale");

        gates[1].TrySetResult([new AssetRow("current", ["current"], null)]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !queries.IsTextureBuilding,
            "the current texture query did not settle");
        Assert.Contains(list.Rows, row => row.Key == "current");
    }

    [Fact]
    public void FormClosingDuringApplyIsDeferred()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSessionLoad load = loader.StartLoad(game.Profile, null);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.Completion.IsCompleted,
            "the default load did not complete");
        GameSession session = Result(load).Session
            ?? throw new InvalidOperationException("The default load produced no session.");
        Assert.True(loader.Publish(load.Generation, session));
        Assert.True(loader.IsApplying);

        FormClosingEventArgs args = new(CloseReason.UserClosing, cancel: false);
        MethodInfo closing = typeof(BrowserForm).GetMethod(
            "OnFormClosing",
            BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            types: [typeof(object), typeof(FormClosingEventArgs)],
            modifiers: null)
            ?? throw new InvalidOperationException("OnFormClosing not found.");
        closing.Invoke(form, [null, args]);

        Assert.True(args.Cancel);
        Assert.True(Field<bool>(form, "_closeAfterApply"));
        Assert.True(loader.IsApplying);
        Assert.Same(session, loader.Current);
        Assert.False(session.IsDisposed);

        loader.EndApply(load.Generation);

        Assert.False(loader.IsApplying);
        Assert.Same(session, loader.Current);
        Assert.False(session.IsDisposed);
        form.Close();
        form.Dispose();
        Assert.Null(loader.Current);
    }

    [Fact]
    public void FormClosingObservesSessionCleanupFault()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSessionLoad load = loader.StartLoad(game.Profile, null);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.Completion.IsCompleted,
            "the default load did not complete");
        GameSession session = Result(load).Session
            ?? throw new InvalidOperationException("The default load produced no session.");
        using CancellationTokenRegistration registration = session.Token.Register(
            () => throw new InvalidOperationException("close cleanup failed"));
        Assert.True(loader.Publish(load.Generation, session));
        loader.EndApply(load.Generation);

        FormClosingEventArgs args = new(CloseReason.UserClosing, cancel: false);
        MethodInfo closing = ClosingMethod();
        Exception? escaped = Record.Exception(() => closing.Invoke(form, [null, args]));

        Assert.Null(escaped);
        Assert.True(session.IsDisposed);
        Assert.Null(loader.Current);
        Exception? disposeFault = Record.Exception(form.Dispose);
        Assert.Null(disposeFault);
    }

    [Fact]
    public void LoadGameAsyncPublishesSessionEndToEnd()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);

        Task load = InvokeLoad(form, game.Root);
        PumpUntilTask(owner, load);
        PumpUntilTexturesIdle(owner, form);

        GameSession session = Property<GameSession?>(form, "Session")
            ?? throw new InvalidOperationException("The form published no session.");
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        Assert.Same(session, loader.Current);
        Assert.False(Property<bool>(form, "IsLoading"));
        Assert.False(Property<bool>(form, "IsApplying"));
        Assert.False(form.IsDisposed);
        Assert.Equal("APTStudio - Resonance - build unknown", form.Text);
        Assert.NotNull(Field<object?>(form, "_navigation"));
        form.PerformLayout();
        Assert.False(form.IsDisposed);
    }

    [Fact]
    public void LoadGameAsyncConsumesCloseAfterApply()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        BrowserForm form = new(autoLoad: false, saveSettings: false);
        try
        {
            SetField(form, "_closeAfterApply", true);

            Task load = InvokeLoad(form, game.Root);
            PumpUntilTask(owner, load);

            GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
            Assert.False(Field<bool>(form, "_closeAfterApply"));
            Assert.Null(loader.Current);
            Assert.False(Property<bool>(form, "IsLoading"));
            Assert.True(form.IsDisposed, "the deferred close should dispose the unshown form");
        }
        finally
        {
            if (!form.IsDisposed)
            {
                form.Dispose();
            }
        }
    }

    [Fact]
    public void LoadGameAsyncPreservesNewerStatusAfterSupersede()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        Label status = Field<Label>(form, "_status");

        Task formLoad = InvokeLoad(form, game.Root);
        GameSessionLoad superseding = loader.StartLoad(game.Profile, null);
        status.Text = "Newer load owns status.";

        PumpUntilTask(owner, formLoad);

        Assert.True(loader.IsCurrent(superseding.Generation));
        Assert.Equal("Newer load owns status.", status.Text);
        Assert.DoesNotContain("superseded", status.Text, StringComparison.OrdinalIgnoreCase);

        loader.Abandon(superseding.Generation);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => superseding.Completion.IsCompleted,
            "the superseding load did not complete");
    }

    [Fact]
    public void ApplySessionRejectsImpostorWithoutUiMutation()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Task load = InvokeLoad(form, game.Root);
        PumpUntilTask(owner, load);
        PumpUntilTexturesIdle(owner, form);
        GameSession session = Property<GameSession?>(form, "Session")
            ?? throw new InvalidOperationException("The form published no session.");
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        Assert.Same(session, loader.Current);
        string text = form.Text;
        Label status = Field<Label>(form, "_status");
        string statusText = status.Text;
        object? navigation = Field<object?>(form, "_navigation");
        GameSession impostor = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]), revision: 2);
        try
        {
            MethodInfo apply = ApplySessionMethod();
            TargetInvocationException fault = Assert.Throws<TargetInvocationException>(
                () => apply.Invoke(form, [impostor]));

            Assert.IsType<InvalidOperationException>(fault.InnerException);
            Assert.Equal(text, form.Text);
            Assert.Equal(statusText, status.Text);
            Assert.Same(navigation, Field<object?>(form, "_navigation"));
            Assert.Same(session, Property<GameSession?>(form, "Session"));
            Assert.False(impostor.IsDisposed);
            Assert.False(form.IsDisposed);
        }
        finally
        {
            impostor.Dispose();
        }
    }

    [Fact]
    public void ApplyFaultAfterPublishBeforeApplyEntersFailClosedState()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        int firstCancellations = 0;
        using CancellationTokenRegistration firstRegistration = first.Token.Register(
            () => Interlocked.Increment(ref firstCancellations));
        int failedCancellations = 0;
        int applyGeneration = 0;
        GameSession? failed = null;
        InvalidOperationException primary = new("apply failed after publish");
        form.ApplyBeforeSessionFaultForTest = session =>
        {
            failed = session;
            applyGeneration = Field<int>(loader, "_applyingGeneration");
            _ = session.Token.Register(() => Interlocked.Increment(ref failedCancellations));
            throw primary;
        };

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        GameSession failedSession = failed
            ?? throw new InvalidOperationException("The fault hook saw no session.");
        Assert.True(first.IsDisposed);
        Assert.True(failedSession.IsDisposed);
        Assert.Equal(1, firstCancellations);
        Assert.Equal(1, failedCancellations);
        AssertFailClosed(form, loader);
        Assert.Null(Record.Exception(() => loader.EndApply(applyGeneration)));
        Assert.Null(Record.Exception(form.Close));
        Assert.Null(Record.Exception(form.Dispose));
        Assert.True(first.IsDisposed);
        Assert.True(failedSession.IsDisposed);
    }

    [Fact]
    public void ApplyFaultInsideSessionAfterNavigationReplacedEntersFailClosedState()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        object? partialNavigation = null;
        GameSession? failed = null;
        InvalidOperationException primary = new("apply failed inside session");
        form.ApplyInsideSessionFaultForTest = session =>
        {
            failed = session;
            partialNavigation = Field<object?>(form, "_navigation");
            throw primary;
        };

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        Assert.NotNull(partialNavigation);
        GameSession failedSession = failed
            ?? throw new InvalidOperationException("The fault hook saw no session.");
        Assert.True(first.IsDisposed);
        Assert.True(failedSession.IsDisposed);
        AssertFailClosed(form, loader);
        Assert.Null(Record.Exception(() => InvokeFormMethod(form, "Back")));
        Assert.Null(Record.Exception(() => InvokeFormMethod(form, "Forward")));
        Assert.Null(Field<object?>(form, "_navigation"));
    }

    [Fact]
    public void ApplyFaultAtApplyEntryEntersFailClosedState()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        InvalidDataException primary = new("timing metadata failed");
        form.ApplyBeforeSessionFaultForTest = _ => throw primary;

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        Assert.True(first.IsDisposed);
        AssertFailClosed(form, loader);
    }

    [Fact]
    public void FailedApplyClearsStaleChromeSelectionAndListMode()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        Field<Control>(form, "_titleLine").Visible = true;
        Field<Button>(form, "_openSkin").Visible = true;
        Field<Button>(form, "_openSkeleton").Visible = true;
        Field<Button>(form, "_openMaterial").Visible = true;
        Field<Button>(form, "_copyHash").Visible = true;
        Field<TableLayoutPanel>(form, "_textureToolbar").Visible = true;
        Field<Label>(form, "_selectionCount").Text = "99 selected";
        SetField(form, "_listView", BrowserView.Audio);
        InvalidOperationException primary = new("apply fault after stale chrome");
        form.ApplyBeforeSessionFaultForTest = _ => throw primary;

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        Assert.True(first.IsDisposed);
        AssertFailClosed(form, loader);
    }

    [Fact]
    public void ApplyFaultLateInApplyDoesNotCommit()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        bool navigationReplaced = false;
        GameSession? failed = null;
        InvalidOperationException primary = new("apply failed late");
        form.ApplyInsideSessionFaultForTest = session =>
        {
            failed = session;
            navigationReplaced = Field<object?>(form, "_navigation") is not null;
            Assert.Null(Field<TextureInspector>(form, "_textureInspector").Occurrence);
            throw primary;
        };

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        Assert.True(navigationReplaced);
        GameSession failedSession = failed
            ?? throw new InvalidOperationException("The fault hook saw no session.");
        Assert.True(first.IsDisposed);
        Assert.True(failedSession.IsDisposed);
        AssertFailClosed(form, loader);
        Assert.Equal("APTStudio", form.Text);
    }

    [Fact]
    public void ApplyFaultPreservesPrimaryExceptionOverCleanupFault()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        GameSession? failed = null;
        InvalidOperationException primary = new("primary apply fault");
        form.ApplyBeforeSessionFaultForTest = session =>
        {
            failed = session;
            _ = session.Token.Register(
                static () => throw new InvalidOperationException("session dispose failed"));
            throw primary;
        };

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        GameSession failedSession = failed
            ?? throw new InvalidOperationException("The fault hook saw no session.");
        Assert.True(first.IsDisposed);
        Assert.True(failedSession.IsDisposed);
        AssertFailClosed(form, loader);
    }

    [Fact]
    public void ApplyFaultRejectsReentrantLoadDuringCleanup()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using TemporaryGame thirdGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        InvalidOperationException? reentrant = null;
        InvalidOperationException primary = new("reentrant apply fault");
        form.ApplyBeforeSessionFaultForTest = session =>
        {
            try
            {
                loader.StartLoad(secondGame.Profile, null);
            }
            catch (InvalidOperationException ex)
            {
                reentrant = ex;
            }

            throw primary;
        };

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        InvalidOperationException guard = Assert.IsType<InvalidOperationException>(reentrant);
        Assert.Equal("Cannot start a load while a session is being applied.", guard.Message);
        Assert.True(first.IsDisposed);
        AssertFailClosed(form, loader);

        form.ApplyBeforeSessionFaultForTest = null;
        Task recovery = InvokeLoad(form, thirdGame.Root);
        PumpUntilTask(owner, recovery);
        GameSession recovered = Property<GameSession?>(form, "Session")
            ?? throw new InvalidOperationException("The recovery load published no session.");
        Assert.Same(recovered, loader.Current);
        Assert.False(recovered.IsDisposed);
    }

    [Fact]
    public void ApplyFaultCancellationCallbackCannotReenterLoader()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        InvalidOperationException? reentrant = null;
        InvalidOperationException primary = new("callback apply fault");
        form.ApplyBeforeSessionFaultForTest = session =>
        {
            _ = session.Token.Register(() =>
            {
                try
                {
                    loader.StartLoad(firstGame.Profile, null);
                }
                catch (InvalidOperationException ex)
                {
                    reentrant = ex;
                }
            });
            throw primary;
        };

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        InvalidOperationException guard = Assert.IsType<InvalidOperationException>(reentrant);
        Assert.Equal("A load supersede transition is already in progress.", guard.Message);
        Assert.True(first.IsDisposed);
        AssertFailClosed(form, loader);
    }

    [Fact]
    public void PublishedApplyFaultAfterLoaderLeftApplyStillFailsClosedUntilRecovery()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using TemporaryGame thirdGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        GameSession? failed = null;
        InvalidOperationException primary =
            new("apply fault after the apply transition ended");
        form.ApplyBeforeSessionFaultForTest = session =>
        {
            failed = session;
            loader.EndApply(Field<int>(loader, "_applyingGeneration"));
            throw primary;
        };

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        GameSession failedSession = failed
            ?? throw new InvalidOperationException("The fault hook saw no session.");
        Assert.True(first.IsDisposed);
        Assert.False(failedSession.IsDisposed);
        Assert.Same(failedSession, loader.Current);
        Assert.True(Field<bool>(form, "_failedApply"));
        AssertFailClosed(form, loader, loaderRetainsSession: true);

        form.ApplyBeforeSessionFaultForTest = null;
        Task recovery = InvokeLoad(form, thirdGame.Root);
        PumpUntilTask(owner, recovery);
        PumpUntilTexturesIdle(owner, form);

        GameSession recovered = Property<GameSession?>(form, "Session")
            ?? throw new InvalidOperationException("The recovery load published no session.");
        Assert.Same(recovered, loader.Current);
        Assert.False(Field<bool>(form, "_failedApply"));
        Assert.True(failedSession.IsDisposed);
        Assert.False(recovered.IsDisposed);
        Assert.Equal(thirdGame.Root, recovered.Profile.Root);
    }

    [Fact]
    public void FailedApplyPresentationResetFaultCannotSkipFailClosedGating()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using TemporaryGame thirdGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        CancellationScope resetScope = new();
        CancellationScope laterScope = new();
        try
        {
            GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
            GameSession first = LoadFirstSession(owner, form, firstGame);

            // Put real stale preview state in place: a visible chooser and a selected texture
            // whose decode is still pending when the next apply fails.
            using TemporaryTexture textureFile = new(8);
            BitmapHead head = TextureHead(4, 4);
            TextureEntry staleTexture = new(
                textureFile.Path,
                new DpcEntry(0, 0, 0, 0, 0, 0, 0, 0, 0),
                head);
            TextureOccurrence staleOccurrence = new(
                0, textureFile.Path, textureFile.Path, staleTexture.Row.BodyOffset, head);
            TextureInspector inspector = Field<TextureInspector>(form, "_textureInspector");
            Control chooser = Field<Control>(form, "_chooser");
            chooser.Visible = true;
            inspector.SetTexture(
                staleOccurrence,
                staleTexture,
                [staleOccurrence],
                0,
                0,
                ChannelView.Rgb,
                true,
                1f,
                PointF.Empty,
                false);
            Assert.Same(staleOccurrence, inspector.Occurrence);
            Assert.Same(staleTexture, inspector.Texture);
            Assert.True(IsLocallyVisible(chooser), "the chooser should start visible");

            bool materialDetachedDuringCallback = false;
            bool laterDetachedDuringCallback = false;
            int laterCancellations = 0;
            _ = resetScope.Token.Register(() =>
            {
                // Every owned scope must already be detached when a cancellation callback runs.
                materialDetachedDuringCallback =
                    Field<object?>(form, "_materialCancel") is null;
                laterDetachedDuringCallback = Field<object?>(form, "_audioListCancel") is null;
                throw new InvalidOperationException("presentation reset failed");
            });
            _ = laterScope.Token.Register(() => laterCancellations++);
            SetField(form, "_materialCancel", resetScope);
            SetField(form, "_audioListCancel", laterScope);
            InvalidOperationException primary =
                new("apply fault with a faulty presentation reset");
            form.ApplyBeforeSessionFaultForTest = _ => throw primary;

            Task secondLoad = InvokeLoad(form, secondGame.Root);
            Exception? fault = PumpUntilFaulted(owner, secondLoad);

            Assert.Same(primary, fault);
            Assert.True(first.IsDisposed);
            Assert.True(materialDetachedDuringCallback);
            Assert.True(laterDetachedDuringCallback);
            Assert.Equal(1, laterCancellations);
            Assert.Null(Field<object?>(form, "_materialCancel"));
            Assert.Null(Field<object?>(form, "_audioListCancel"));
            AssertFailClosed(form, loader);
            Assert.Null(inspector.Occurrence);
            Assert.Null(inspector.Texture);
            Assert.False(Field<PreviewControl>(inspector, "_preview").HasImage);
            Assert.False(IsLocallyVisible(chooser));

            // Clearing the injected cancellation fault must allow a clean third load and
            // leave no stale preview or chooser state behind.
            form.ApplyBeforeSessionFaultForTest = null;
            SetField(form, "_materialCancel", null);
            SetField(form, "_audioListCancel", null);
            Task recovery = InvokeLoad(form, thirdGame.Root);
            PumpUntilTask(owner, recovery);
            PumpUntilTexturesIdle(owner, form);

            GameSession recovered = Property<GameSession?>(form, "Session")
                ?? throw new InvalidOperationException("The recovery load published no session.");
            Assert.Same(recovered, loader.Current);
            Assert.False(Field<bool>(form, "_failedApply"));
            Assert.False(Property<bool>(form, "IsLoading"));
            Assert.False(Property<bool>(form, "IsApplying"));
            Assert.Equal(thirdGame.Root, recovered.Profile.Root);
            Assert.NotNull(Field<object?>(form, "_navigation"));
            Assert.Null(inspector.Occurrence);
            Assert.Null(inspector.Texture);
            Assert.False(Field<PreviewControl>(inspector, "_preview").HasImage);
            Assert.False(IsLocallyVisible(chooser));
            Assert.True(first.IsDisposed);
            Assert.False(recovered.IsDisposed);
        }
        finally
        {
            SetField(form, "_materialCancel", null);
            SetField(form, "_audioListCancel", null);
            resetScope.Release();
            laterScope.Release();
        }
    }

    [Fact]
    public void CloseDuringApplyFaultDisposesOnceAndPreservesPrimary()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        BrowserForm form = new(autoLoad: false, saveSettings: false);
        try
        {
            GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
            GameSession first = LoadFirstSession(owner, form, firstGame);
            InvalidOperationException primary = new("close apply fault");
            GameSession? failed = null;
            int failedCancellations = 0;
            form.ApplyBeforeSessionFaultForTest = session =>
            {
                failed = session;
                _ = session.Token.Register(
                    () => Interlocked.Increment(ref failedCancellations));
                FormClosingEventArgs args = new(CloseReason.UserClosing, cancel: false);
                ClosingMethod().Invoke(form, [null, args]);
                Assert.True(args.Cancel);
                Assert.True(Field<bool>(form, "_closeAfterApply"));
                throw primary;
            };

            Task secondLoad = InvokeLoad(form, secondGame.Root);
            Exception? fault = PumpUntilFaulted(owner, secondLoad);

            Assert.Same(primary, fault);
            Assert.True(form.IsDisposed, "the deferred close should dispose the unshown form");
            Assert.True(first.IsDisposed);
            GameSession failedSession = failed
                ?? throw new InvalidOperationException("The fault hook saw no session.");
            Assert.True(failedSession.IsDisposed);
            Assert.Equal(1, failedCancellations);
            Assert.Null(loader.Current);
            Assert.False(loader.IsLoading);
            Assert.Null(Record.Exception(form.Dispose));
            Assert.Null(Record.Exception(loader.Close));
        }
        finally
        {
            if (!form.IsDisposed)
            {
                form.Dispose();
            }
        }
    }

    [Fact]
    public void ApplyFaultBeforeSessionRecoversOnReload()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using TemporaryGame thirdGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        GameSession? failed = null;
        form.ApplyBeforeSessionFaultForTest = session =>
        {
            failed = session;
            throw new InvalidOperationException("recovering apply fault");
        };
        Task failedLoad = InvokeLoad(form, secondGame.Root);
        Assert.NotNull(PumpUntilFaulted(owner, failedLoad));
        GameSession failedSession = failed
            ?? throw new InvalidOperationException("The fault hook saw no session.");
        AssertFailClosed(form, loader);

        form.ApplyBeforeSessionFaultForTest = null;
        Task recovery = InvokeLoad(form, thirdGame.Root);
        PumpUntilTask(owner, recovery);
        PumpUntilTexturesIdle(owner, form);

        GameSession recovered = Property<GameSession?>(form, "Session")
            ?? throw new InvalidOperationException("The recovery load published no session.");
        Assert.Same(recovered, loader.Current);
        Assert.False(Property<bool>(form, "IsLoading"));
        Assert.False(Property<bool>(form, "IsApplying"));
        Assert.Equal(thirdGame.Root, recovered.Profile.Root);
        Assert.Equal("APTStudio - Resonance - build unknown", form.Text);
        Assert.NotNull(Field<object?>(form, "_navigation"));
        Assert.True(Field<TextBox>(form, "_search").Enabled);
        Assert.True(Field<ComboBox>(form, "_sortCombo").Enabled);
        Assert.True(Field<Button>(form, "_sortDirection").Enabled);
        Assert.True(first.IsDisposed);
        Assert.True(failedSession.IsDisposed);
        Assert.False(recovered.IsDisposed);
    }

    [Fact]
    public void ApplyFaultInsideSessionRecoversOnReload()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using TemporaryGame thirdGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        object? partialNavigation = null;
        GameSession? failed = null;
        form.ApplyInsideSessionFaultForTest = session =>
        {
            failed = session;
            partialNavigation = Field<object?>(form, "_navigation");
            throw new InvalidOperationException("recovering inside fault");
        };
        Task failedLoad = InvokeLoad(form, secondGame.Root);
        Assert.NotNull(PumpUntilFaulted(owner, failedLoad));
        Assert.NotNull(partialNavigation);
        GameSession failedSession = failed
            ?? throw new InvalidOperationException("The fault hook saw no session.");
        AssertFailClosed(form, loader);

        form.ApplyInsideSessionFaultForTest = null;
        Task recovery = InvokeLoad(form, thirdGame.Root);
        PumpUntilTask(owner, recovery);
        PumpUntilTexturesIdle(owner, form);

        GameSession recovered = Property<GameSession?>(form, "Session")
            ?? throw new InvalidOperationException("The recovery load published no session.");
        Assert.Same(recovered, loader.Current);
        Assert.Equal(thirdGame.Root, recovered.Profile.Root);
        Assert.NotNull(Field<object?>(form, "_navigation"));
        Assert.True(first.IsDisposed);
        Assert.True(failedSession.IsDisposed);
        Assert.False(recovered.IsDisposed);
    }

    [Fact]
    public void FailedApplyKeepsOwnerThreadAffinity()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame firstGame = new();
        using TemporaryGame secondGame = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        GameSession first = LoadFirstSession(owner, form, firstGame);
        int hookThread = 0;
        InvalidOperationException primary = new("affinity apply fault");
        form.ApplyBeforeSessionFaultForTest = _ =>
        {
            hookThread = Environment.CurrentManagedThreadId;
            throw primary;
        };

        Task secondLoad = InvokeLoad(form, secondGame.Root);
        Exception? fault = PumpUntilFaulted(owner, secondLoad);

        Assert.Same(primary, fault);
        Assert.Equal(Environment.CurrentManagedThreadId, hookThread);
        Assert.True(first.IsDisposed);
        AssertFailClosed(form, loader);

        Exception? offThread = null;
        Task probe = Task.Run(() =>
        {
            try
            {
                _ = loader.Current;
            }
            catch (Exception ex)
            {
                offThread = ex;
            }
        });
        WaitForTask(probe, "the owner check did not finish");
        InvalidOperationException rejected = Assert.IsType<InvalidOperationException>(offThread);
        Assert.Contains("non-owner thread", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FindEntryRequiresExactOrdinalArchiveAndBodyPaths()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AssetEntry exact = GameSessionTestData.Entry(
            @"C:\game\DATAS\A.DPC", 0x10, 32, AssetClass.Bitmap);
        GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([exact]));
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        SetField(loader, "_current", session);
        TextureOccurrence occurrence = new(
            exact.NameHash,
            exact.ArchivePath,
            exact.BodyArchivePath,
            exact.Row.BodyOffset,
            exact.Bitmap!);
        MethodInfo find = typeof(BrowserForm).GetMethod(
            "FindEntry", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("FindEntry not found.");

        Assert.Same(exact, find.Invoke(form, [occurrence]));

        TextureOccurrence archiveVariant = occurrence with
        {
            ArchivePath = @"c:\game\datas\a.dpc",
        };
        Assert.Null(find.Invoke(form, [archiveVariant]));

        TextureOccurrence bodyVariant = occurrence with
        {
            BodyArchivePath = @"C:\GAME\DATAS\a.dpc",
        };
        Assert.Null(find.Invoke(form, [bodyVariant]));
    }

    [Fact]
    public void OccurrenceAndTextureCarryCurrentSourceRevision()
    {
        SourceRevision first = new(
            8, new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
        SourceRevision second = new(
            40, new DateTime(2026, 5, 2, 12, 0, 0, DateTimeKind.Utc));
        AssetEntry entry = GameSessionTestData.Entry(
            @"C:\game\DATAS\A.DPC", 0x10, 32, AssetClass.Bitmap) with
        {
            Revision = first,
        };
        AssetEntry changed = entry with { Revision = second };

        Assert.Equal(first, entry.Texture?.Revision);
        Assert.Equal(second, changed.Texture?.Revision);
        TextureOccurrence occurrence = ToOccurrence(entry);
        TextureOccurrence changedOccurrence = ToOccurrence(changed);
        Assert.Equal(first, occurrence.Revision);
        Assert.Equal(second, changedOccurrence.Revision);
        Assert.NotEqual(occurrence.Revision, changedOccurrence.Revision);

        AssetEntry noRevision = entry with { Revision = null };
        Assert.Null(noRevision.Texture?.Revision);
        Assert.Null(ToOccurrence(noRevision).Revision);
    }

    [Fact]
    public void LateQueuedProgressAfterPublicationDoesNotOverwriteStatus()
    {
        using TemporaryGame game = new();
        File.WriteAllBytes(
            Path.Combine(game.Root, "DATAS", "BROKEN.DPC"), new byte[8]);
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Label status = Field<Label>(form, "_status");
        SelectiveSynchronizationContext selective = new();
        SynchronizationContext? previous = SynchronizationContext.Current;
        try
        {
            // The load must capture the selective context, so install it after construction.
            SynchronizationContext.SetSynchronizationContext(selective);
            Task load = InvokeLoad(form, game.Root);
            PumpUntilTask(selective, load);
            PumpUntilTexturesIdle(selective, form);

            string publishedStatus = status.Text;
            Assert.DoesNotContain(
                "BROKEN.DPC", publishedStatus, StringComparison.OrdinalIgnoreCase);
            Assert.True(
                selective.HeldCount > 0,
                "the malformed extra archive should have queued catalog progress");

            selective.PumpHeld();

            Assert.Equal(publishedStatus, status.Text);
            Assert.DoesNotContain(
                "BROKEN.DPC", status.Text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void BuildArchiveCountsKeepsCaseVariantArchivesDistinct()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AssetEntry upperOne = GameSessionTestData.Entry(
            @"A.DPC", 0x10, 32, AssetClass.Bitmap);
        AssetEntry upperTwo = GameSessionTestData.Entry(
            @"A.DPC", 0x20, 32, AssetClass.Bitmap);
        AssetEntry lower = GameSessionTestData.Entry(
            @"a.dpc", 0x30, 32, AssetClass.Bitmap);
        AssetEntry other = GameSessionTestData.Entry(
            @"B.DPC", 0x40, 32, AssetClass.Bitmap);
        AssetCatalog catalog = GameSessionTestData.Catalog(
            [upperOne, upperTwo, lower, other],
            [
                GameSessionTestData.Archive(@"A.DPC", 2, 2),
                GameSessionTestData.Archive(@"a.dpc", 1, 1),
                GameSessionTestData.Archive(@"B.DPC", 1, 1),
            ]);
        GameSession session = GameSessionTestData.CreateSession(game.Profile, catalog);
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        SetField(loader, "_current", session);
        MethodInfo build = typeof(BrowserForm).GetMethod(
            "BuildArchiveCounts", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("BuildArchiveCounts not found.");

        Dictionary<string, int> counts = (Dictionary<string, int>)(build.Invoke(
            form, ["Textures"]) ?? throw new InvalidOperationException(
                "BuildArchiveCounts returned null."));

        Assert.Equal(2, counts[@"A.DPC"]);
        Assert.Equal(1, counts[@"a.dpc"]);
        Assert.Equal(1, counts[@"B.DPC"]);
        Assert.Equal(4, counts[""]);
    }

    [Fact]
    public void SkeletonCountUsesOrdinalArchiveIdentity()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        SkeletonHit hit = new(10, 0x1111, 0, 0, 0, 0, 1, 0);
        SkeletonCatalog catalog = new(
            [
                new SkeletonEntry(@"C:\game\DATAS\A.DPC", hit),
                new SkeletonEntry(@"C:\game\DATAS\a.dpc", hit),
            ],
            Array.Empty<SkeletonArchive>(),
            Array.Empty<CatalogFailure>(),
            2,
            0);
        SetField(form, "_skeletonCatalog", catalog);
        MethodInfo count = typeof(BrowserForm).GetMethod(
            "SkeletonCount", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("SkeletonCount not found.");

        Assert.Equal(1, (int)count.Invoke(form, [@"C:\game\DATAS\A.DPC"])!);
        Assert.Equal(1, (int)count.Invoke(form, [@"C:\game\DATAS\a.dpc"])!);
        Assert.Equal(2, (int)count.Invoke(form, [""])!);
        Assert.Equal(0, (int)count.Invoke(form, [@"C:\game\DATAS\B.DPC"])!);
    }

    [Fact]
    public void RenderInspectorWiresTheCurrentSessionIntoTheTextureInspector()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AssetEntry exact = GameSessionTestData.Entry(
            @"C:\game\DATAS\A.DPC", 0x10, 32, AssetClass.Bitmap);
        GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([exact]));
        GameSessionLoader loader = Field<GameSessionLoader>(form, "_sessionLoader");
        SetField(loader, "_current", session);
        TextureInspector inspector = Field<TextureInspector>(form, "_textureInspector");
        PreviewDecodeQueue decode = new();
        SetField(
            inspector,
            "_decode",
            (Func<TextureEntry, int, CancellationToken, (Bitmap Bitmap, int Width, int Height)>)
                decode.Decode);
        TextureOccurrence occurrence = new(
            exact.NameHash,
            exact.ArchivePath,
            exact.BodyArchivePath,
            exact.Row.BodyOffset,
            exact.Bitmap!);
        SetField(
            form,
            "_navigation",
            new BrowserNavigation(new BrowserState(
                BrowserView.Textures,
                "",
                "",
                TextureFilter.All,
                occurrence,
                0,
                0,
                ChannelView.Rgb,
                true,
                1f,
                PointF.Empty,
                null,
                0,
                null,
                null)));
        MethodInfo render = typeof(BrowserForm).GetMethod(
            "RenderInspector", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("RenderInspector not found.");

        render.Invoke(form, null);

        Assert.Same(session, Field<GameSession?>(inspector, "_session"));
        Assert.Same(occurrence, inspector.Occurrence);
        Assert.True(decode.WaitForCalls(1), "the wired inspector did not start a decode");
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "the wired inspector did not publish the image");
    }

    private static TextureOccurrence ToOccurrence(AssetEntry entry)
    {
        MethodInfo method = typeof(BrowserForm).GetMethod(
            "ToOccurrence", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("ToOccurrence not found.");
        return (TextureOccurrence)(method.Invoke(null, [entry])
            ?? throw new InvalidOperationException("ToOccurrence returned null."));
    }

    private static GameSessionLoadResult Result(GameSessionLoad load) =>
        load.Completion.GetAwaiter().GetResult();

    private static GameSession LoadFirstSession(
        OwnerSynchronizationContext owner,
        BrowserForm form,
        TemporaryGame game)
    {
        Task load = InvokeLoad(form, game.Root);
        PumpUntilTask(owner, load);
        PumpUntilTexturesIdle(owner, form);
        return Property<GameSession?>(form, "Session")
            ?? throw new InvalidOperationException("The first load published no session.");
    }

    private static Exception? PumpUntilFaulted(OwnerSynchronizationContext owner, Task task)
    {
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => task.IsCompleted,
            "the form load did not complete");
        return Record.Exception(() => task.GetAwaiter().GetResult());
    }

    private static void InvokeFormMethod(BrowserForm form, string name)
    {
        MethodInfo method = typeof(BrowserForm).GetMethod(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        method.Invoke(form, null);
    }

    private static void AssertFailClosed(
        BrowserForm form,
        GameSessionLoader loader,
        bool loaderRetainsSession = false)
    {
        Assert.Null(Property<GameSession?>(form, "Session"));
        Assert.Null(Property<GameProfile?>(form, "Profile"));
        Assert.Null(Property<AssetCatalog?>(form, "Catalog"));
        Assert.Empty(Property<IReadOnlyList<AssetEntry>>(form, "Assets"));
        Assert.Empty(Property<IReadOnlyList<ArchiveChoice>>(form, "Archives"));
        Assert.Equal(0, Property<int>(form, "TotalTextureCount"));
        Assert.Empty(Property<IReadOnlyDictionary<string, int>>(form, "TextureCounts"));
        Assert.Empty(Property<IReadOnlyDictionary<string, int>>(form, "AnimationCounts"));
        Assert.Empty(Property<IReadOnlyDictionary<ulong, int>>(form, "AnimationOccurrences"));
        Assert.Empty(Property<IReadOnlyDictionary<ulong, AssetEntry>>(form, "MeshRows"));
        Assert.Empty(Property<IReadOnlyDictionary<string, int>>(form, "MeshCounts"));
        Assert.Empty(Property<IReadOnlyDictionary<string, int>>(form, "SkinCounts"));
        Assert.False(Property<bool>(form, "IsLoading"));
        Assert.False(Property<bool>(form, "IsApplying"));
        Assert.False(loader.IsLoading);
        Assert.False(loader.IsApplying);
        Assert.Null(Field<object?>(loader, "_active"));
        Assert.Null(Field<object?>(loader, "_pendingOperation"));
        Assert.Null(Field<object?>(loader, "_pending"));
        Assert.False(Field<bool>(loader, "_applying"));
        if (loaderRetainsSession)
        {
            // FailApply could not run because the loader had already left the apply. The gate
            // must hide this uncommitted session until a successful apply replaces it.
            Assert.NotNull(loader.Current);
            Assert.Null(Field<object?>(loader, "_retired"));
        }
        else
        {
            Assert.Null(loader.Current);
            Assert.Null(Field<object?>(loader, "_current"));
            Assert.Null(Field<object?>(loader, "_retired"));
        }
        Assert.True(Field<bool>(form, "_failedApply"));
        Assert.Equal(
            "The game loaded, but the browser could not display it.",
            Field<Label>(form, "_status").Text);
        Assert.False(Field<TextBox>(form, "_search").Enabled);
        Assert.False(Field<Button>(form, "_filterButton").Enabled);
        Assert.False(Field<ComboBox>(form, "_sortCombo").Enabled);
        Assert.False(Field<Button>(form, "_sortDirection").Enabled);
        Assert.False(Field<Button>(form, "_exportSelected").Enabled);
        Assert.False(Field<Button>(form, "_back").Enabled);
        Assert.False(Field<Button>(form, "_forward").Enabled);
        Assert.Null(Field<object?>(form, "_navigation"));
        Assert.Equal(BrowserView.Textures, Field<BrowserView>(form, "_listView"));
        Assert.Equal(
            Property<bool>(form, "CompactToolbar") ? "0 sel" : "0 selected",
            Field<Label>(form, "_selectionCount").Text);
        Assert.False(IsLocallyVisible(Field<Control>(form, "_titleLine")));
        Assert.False(IsLocallyVisible(Field<Button>(form, "_openSkin")));
        Assert.False(IsLocallyVisible(Field<Button>(form, "_openSkeleton")));
        Assert.False(IsLocallyVisible(Field<Button>(form, "_openMaterial")));
        Assert.False(IsLocallyVisible(Field<Button>(form, "_copyHash")));
        Assert.False(IsLocallyVisible(Field<TableLayoutPanel>(form, "_textureToolbar")));
        AssetList list = Field<AssetList>(form, "_textureList");
        IReadOnlyList<AssetColumn> columns = BrowserColumns.For(
            BrowserView.Textures, list.ClientSize.Width);
        Assert.Equal(columns, list.Columns);
        Assert.Equal(columns, Field<AssetListHeader>(form, "_textureHeader").Columns);
        Assert.Empty(list.Rows);
        int opens = 0;
        EventHandler openHandler = (_, _) => opens++;
        list.OpenRequested += openHandler;
        try
        {
            list.ActivateSelected();
        }
        finally
        {
            list.OpenRequested -= openHandler;
        }

        Assert.Equal(0, opens);
        TextureInspector inspector = Field<TextureInspector>(form, "_textureInspector");
        Assert.Null(inspector.Occurrence);
        Assert.Null(inspector.Texture);
    }

    private static bool IsLocallyVisible(Control control)
    {
        // Control.Visible also requires every parent to be visible, and these tests never show a
        // window. Read the control's own Visible bit so the assertion covers the presentation state
        // the form set rather than the fact that the test host has no visible top-level window.
        FieldInfo state = typeof(Control).GetField(
            "_state", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("Control state field not found.");
        object bits = state.GetValue(control)
            ?? throw new InvalidOperationException("Control state was null.");
        return (Convert.ToInt32(bits, CultureInfo.InvariantCulture) & 0x02) != 0;
    }

    private static void WaitForTask(Task task, string because)
    {
        if (!task.Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException(because);
        }
    }

    private static Task InvokeLoad(BrowserForm form, string root)
    {
        MethodInfo load = typeof(BrowserForm).GetMethod(
            "LoadGameAsync",
            BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            types: [typeof(string)],
            modifiers: null)
            ?? throw new InvalidOperationException("LoadGameAsync not found.");
        object? result = load.Invoke(form, [root]);
        return result as Task
            ?? throw new InvalidOperationException("LoadGameAsync did not return a task.");
    }

    private static void PumpUntilTask(OwnerSynchronizationContext owner, Task task)
    {
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => task.IsCompleted,
            "the form load did not complete");
        task.GetAwaiter().GetResult();
    }

    private static void PumpUntil(
        SelectiveSynchronizationContext context,
        Func<bool> condition,
        string because)
    {
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    context.PumpAll();
                    return condition();
                },
                TimeSpan.FromSeconds(10)),
            because);
    }

    private static void PumpUntilTask(SelectiveSynchronizationContext context, Task task)
    {
        PumpUntil(context, () => task.IsCompleted, "the form load did not complete");
        task.GetAwaiter().GetResult();
    }

    private static void PumpUntilTexturesIdle(
        SelectiveSynchronizationContext context,
        BrowserForm form)
    {
        PumpUntil(
            context,
            () => !Field<BrowserListQueries>(form, "_listQueries").IsTextureBuilding,
            "the texture list did not settle");
    }

    private static void PumpUntilTexturesIdle(
        OwnerSynchronizationContext owner,
        BrowserForm form)
    {
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !Field<BrowserListQueries>(form, "_listQueries").IsTextureBuilding,
            "the texture list did not settle");
    }

    private static MethodInfo ClosingMethod() =>
        typeof(BrowserForm).GetMethod(
            "OnFormClosing",
            BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            types: [typeof(object), typeof(FormClosingEventArgs)],
            modifiers: null)
        ?? throw new InvalidOperationException("OnFormClosing not found.");

    private static MethodInfo ApplySessionMethod() =>
        typeof(BrowserForm).GetMethod(
            "ApplySession",
            BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            types: [typeof(GameSession)],
            modifiers: null)
        ?? throw new InvalidOperationException("ApplySession not found.");

    private static void SetField(object target, string name, object? value)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        info.SetValue(target, value);
    }

    private static T Property<T>(object target, string name)
    {
        PropertyInfo info = target.GetType().GetProperty(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        object? value = info.GetValue(target);
        return value is null ? default! : (T)value;
    }

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        return (T)info.GetValue(target)!;
    }

    private static BitmapHead TextureHead(int width, int height)
    {
        TextureFormat format = TextureFormats.FromKey(0x1B);
        return new BitmapHead(
            0,
            0,
            BitmapKind.Flat,
            width,
            height,
            1,
            1,
            BitmapStorage.Raw,
            8,
            12,
            0,
            BitmapHead.LinkHeaderSize,
            0x1B,
            format,
            0);
    }

    private sealed class TemporaryTexture : IDisposable
    {
        private readonly string _directory;

        public TemporaryTexture(int length)
        {
            _directory = Directory.CreateTempSubdirectory("aptstudio-browser-form-").FullName;
            Path = System.IO.Path.Combine(_directory, "body.dpc");
            File.WriteAllBytes(Path, new byte[length]);
        }

        public string Path { get; }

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
