// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;
using System.Reflection;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;
using AptStudio.Desktop.Browser;
using K4os.Compression.LZ4;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class PoseViewTests
{
    private const ulong FixtureSkeletonHash = 0xAAAABBBBCCCCDDDD;
    private const ulong FixtureBoneHash = 0x1111222233334444;
    private const ulong FixtureMeshHash = 0x5555666677778888;
    private const ulong FixtureSkinHash = 0x9999AAAABBBBCCCC;

    [Fact]
    public void PackedSphereShowsClassifiedModelRejection()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using PoseView view = CreateView(game.Profile, animation.Entry);
        SetAnimationState(view, animation, syntheticSkin: false);

        RunUseAnimation(owner, view);

        string status = Field<Label>(view, "_status").Text;
        Assert.Equal(AnimationText.PackedRotationModelRejected, status);
        Assert.Contains(AnimationText.PackedRotationUnsupported, status);
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
        Assert.Equal("frame -", Field<Label>(view, "_frameLabel").Text);
        Assert.Null(Field<AnimationClipBinding?>(view, "_binding"));
        Assert.Equal(
            animation.Entry.NameHash.ToString("X16"),
            Field<TextBox>(view, "_animationBox").Text);
    }

    [Fact]
    public void PackedNoReadableBlockShowsClassifiedLayoutMessage()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation =
            new(AnimationFixture.PackedNoReadableBlock());
        using PoseView view = CreateView(game.Profile, animation.Entry);
        SetAnimationState(view, animation, syntheticSkin: false);

        RunUseAnimation(owner, view);

        string status = Field<Label>(view, "_status").Text;
        Assert.Equal(AnimationText.PackedRotationNoReadableBlock, status);
        Assert.Contains(AnimationText.PackedRotationUnsupported, status);
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
        Assert.Equal("frame -", Field<Label>(view, "_frameLabel").Text);
        Assert.Null(Field<AnimationClipBinding?>(view, "_binding"));
    }

    [Fact]
    public void PackedExtentMismatchShowsClassifiedTechnicalMessageOnly()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedExtentMismatch(1000, 0x1234);
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationClipReadResult oracle = AnimationClipReader.TryRead(body.Data, body.Body);
        Assert.Equal(AnimationClipReadKind.MalformedData, oracle.Kind);
        using PoseView view = CreateView(game.Profile, animation.Entry);
        SetAnimationState(view, animation, syntheticSkin: false);

        RunUseAnimation(owner, view);

        string status = Field<Label>(view, "_status").Text;
        Assert.Equal(
            "animation 0x0000000000001234: packed stream of 1000 bits does not fit the body.",
            status);
        Assert.DoesNotContain(AnimationText.PackedRotationUnsupported, status);
        Assert.DoesNotContain("unit sphere", status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("corrupt", status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("damaged", status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("invalid file", status, StringComparison.OrdinalIgnoreCase);
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
        Assert.Null(Field<AnimationClipBinding?>(view, "_binding"));
    }

    [Fact]
    public void FrameTableClipShowsUnrecognizedEncodingWithoutPackedClaim()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.Frames();
        using TemporaryAnimation animation = new(fixture);
        using PoseView view = CreateView(game.Profile, animation.Entry);
        SetAnimationState(view, animation, syntheticSkin: false);

        RunUseAnimation(owner, view);

        string status = Field<Label>(view, "_status").Text;
        Assert.Equal(AnimationText.FrameClipPreviewUnsupported, status);
        Assert.DoesNotContain(AnimationText.PackedRotationUnsupported, status);
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
        Assert.Equal("frame -", Field<Label>(view, "_frameLabel").Text);
        Assert.Null(Field<AnimationClipBinding?>(view, "_binding"));
    }

    [Fact]
    public void MissingAnimationBodyKeepsTechnicalStatus()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        string directory = Path.GetDirectoryName(animation.FilePath)
            ?? throw new InvalidOperationException("fixture directory missing.");
        AssetEntry missing = animation.Entry with
        {
            BodyArchivePath = Path.Combine(directory, "missing.dpc"),
        };
        using PoseView view = CreateView(game.Profile, missing);
        SetField(view, "_skeleton", Skeleton());
        Field<TextBox>(view, "_animationBox").Text =
            missing.NameHash.ToString("X16");

        RunUseAnimation(owner, view);

        string status = Field<Label>(view, "_status").Text;
        Assert.NotEqual(AnimationText.PackedRotationUnsupported, status);
        Assert.Contains("missing.dpc", status);
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
    }

    [Fact]
    public void UnavailableAnimationBodyShowsTheRecordedBodyError()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        string directory = Path.GetDirectoryName(animation.FilePath)
            ?? throw new InvalidOperationException("fixture directory missing.");
        AssetEntry unavailable = animation.Entry with
        {
            BodyArchivePath = Path.Combine(directory, "never-open-animation.dpc"),
            BodyError = "COMMON.DPC is missing.",
        };
        using PoseView view = CreateView(game.Profile, unavailable);
        SetField(view, "_skeleton", Skeleton());
        Field<TextBox>(view, "_animationBox").Text =
            unavailable.NameHash.ToString("X16");

        RunUseAnimation(owner, view);

        string status = Field<Label>(view, "_status").Text;
        Assert.Contains("COMMON.DPC is missing.", status);
        Assert.DoesNotContain("Could not find file", status);
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnimationForShotUsesTheSameClassificationAsUseAnimationAsync(
        bool extentMismatch)
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = extentMismatch
            ? AnimationFixture.PackedExtentMismatch(1000, 0x1234)
            : AnimationFixture.PackedSphere();
        using TemporaryAnimation animation = new(fixture);
        using PoseView asyncView = CreateView(game.Profile, animation.Entry);
        using PoseView shotView = CreateView(game.Profile, animation.Entry);
        SetAnimationState(asyncView, animation, syntheticSkin: true);
        SetAnimationState(shotView, animation, syntheticSkin: true);

        RunUseAnimation(owner, asyncView);
        bool applied = shotView.AnimationForShot(animation.Entry.NameHash, 0);

        Assert.False(applied);
        string expected = Field<Label>(asyncView, "_status").Text;
        Assert.Equal(expected, Field<Label>(shotView, "_status").Text);
        if (extentMismatch)
        {
            AnimationBody body = fixture.CreateBody();
            AnimationClipReadResult oracle = AnimationClipReader.TryRead(body.Data, body.Body);
            Assert.Equal(AnimationClipReadKind.MalformedData, oracle.Kind);
            Assert.Equal(oracle.Message, expected);
            Assert.DoesNotContain(AnimationText.PackedRotationUnsupported, expected);
        }
        else
        {
            Assert.Equal(AnimationText.PackedRotationModelRejected, expected);
        }

        Assert.False(Field<Button>(shotView, "_animationPlay").Enabled);
        Assert.Equal("frame -", Field<Label>(shotView, "_frameLabel").Text);
        Assert.Null(Field<AnimationClipBinding?>(shotView, "_binding"));
    }

    [Fact]
    public void DisposedViewTechnicalFailureReturnsFalseWithoutMutation()
    {
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        AssetEntry missing = MissingAnimation(animation);
        using PoseView view = new(
            game.Profile,
            [missing],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: missing);
        SetAnimationState(view, animation, syntheticSkin: true);
        AnimationClipBinding? binding = Field<AnimationClipBinding?>(view, "_binding");
        string statusText = Field<Label>(view, "_status").Text;
        string frameText = Field<Label>(view, "_frameLabel").Text;
        bool playEnabled = Field<Button>(view, "_animationPlay").Enabled;
        MeshView meshView = Field<MeshView>(view, "_view");
        Vector3[] points = Field<Vector3[]>(meshView, "_points");

        view.Dispose();

        bool applied = view.AnimationForShot(missing.NameHash, 0);

        Assert.False(applied);
        Assert.Same(binding, Field<AnimationClipBinding?>(view, "_binding"));
        Assert.Equal(statusText, Field<Label>(view, "_status").Text);
        Assert.Equal(frameText, Field<Label>(view, "_frameLabel").Text);
        Assert.Equal(playEnabled, Field<Button>(view, "_animationPlay").Enabled);
        Assert.Same(points, Field<Vector3[]>(meshView, "_points"));
    }

    [Fact]
    public async Task ClosedSessionStartsNoPoseLoad()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile,
            GameSessionTestData.Catalog(Array.Empty<AssetEntry>()));
        session.Dispose();
        int loadCalls = 0;
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: false,
            session: session,
            beforePoseLoadForTest: () => Interlocked.Increment(ref loadCalls));

        await view.LoadAsync();

        Assert.Equal(0, Volatile.Read(ref loadCalls));
        Assert.Equal("The game session is closed.", Field<Label>(view, "_status").Text);
        Assert.False(Field<bool>(view, "_loading"));
    }

    [Fact]
    public async Task AmbiguousSkeletonLoadShowsAnError()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) = CreatePoseFiles(game);
        string skeletonPath = Path.Combine(game.Root, "DATAS", "pose-skeleton.DPC");
        string secondPath = Path.Combine(game.Root, "DATAS", "pose-skeleton-copy.DPC");
        File.Copy(skeletonPath, secondPath, overwrite: true);
        using PoseView view = new(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            showAnimation: false);

        Task load = view.LoadAsync();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.IsCompleted,
            "ambiguous pose load did not complete.");
        await load;

        string status = Field<Label>(view, "_status").Text;
        Assert.Contains("ambiguous", status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Could not find file", status);
        Assert.False(Field<bool>(view, "_loaded"));
    }

    [Fact]
    public async Task MultiSetMeshPoseLoadFailsWithContextAndNoGeometry()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            CreatePoseFiles(game, multiSetMesh: true);
        using PoseView view = new(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            showAnimation: false);

        Task load = view.LoadAsync();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.IsCompleted,
            "multi-set pose load did not complete.");
        await load;

        Assert.False(view.LoadSucceeded);
        Assert.NotNull(view.LoadError);
        Assert.Contains(
            $"mesh 0x{FixtureMeshHash:X16}",
            view.LoadError,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("index sets", view.LoadError, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ToSurface", view.LoadError, StringComparison.Ordinal);
        Assert.False(Field<bool>(view, "_loaded"));
        Assert.Null(Field<SkinDeformer?>(view, "_deformer"));
    }

    [Fact]
    public async Task UnavailableSkinLoadShowsTheRecordedBodyError()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) = CreatePoseFiles(game);
        AssetEntry unavailable = skin with
        {
            BodyArchivePath = Path.Combine(
                Path.GetDirectoryName(skin.ArchivePath)!, "never-open-skin.dpc"),
            BodyError = "COMMON.DPC is missing.",
        };
        using PoseView view = new(
            game.Profile,
            [unavailable, mesh],
            unavailable,
            skeletonRoot,
            showAnimation: false);

        Task load = view.LoadAsync();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.IsCompleted,
            "pose load did not complete.");
        await load;

        string status = Field<Label>(view, "_status").Text;
        Assert.Contains("COMMON.DPC is missing.", status);
        Assert.DoesNotContain("Could not find file", status);
        Assert.False(Field<bool>(view, "_loaded"));
    }

    [Fact]
    public async Task MissingSkeletonLoadReportsContextAndSetsLoadFailed()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) = CreatePoseFiles(game);
        File.Delete(Path.Combine(game.Root, "DATAS", "pose-skeleton.DPC"));
        using PoseView view = new(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            showAnimation: false);

        Task load = view.LoadAsync();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.IsCompleted,
            "missing-skeleton pose load did not complete.");
        await load;

        Assert.False(view.LoadSucceeded);
        Assert.NotNull(view.LoadError);
        Assert.Contains("skeleton", view.LoadError, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not found", view.LoadError, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Could not find file", view.LoadError);
    }

    [Fact]
    public async Task DisposeReleasesTheRetainedSessionLease()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) = CreatePoseFiles(game);
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile,
            GameSessionTestData.Catalog([skin, mesh]));
        using PoseView view = new(
            game.Profile,
            [skin, mesh],
            skin,
            skeletonRoot,
            showAnimation: false,
            session: session);
        Task load = view.LoadAsync();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.IsCompleted,
            "pose load did not complete.");
        await load;

        Assert.True(Field<bool>(view, "_loaded"));
        Assert.NotNull(Field<SkinDeformer?>(view, "_deformer"));

        session.Dispose();
        _ = session.Token.WaitHandle;

        view.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
    }

    [Fact]
    public void UseAnimationTechnicalFailureStopsPlaybackAndClearsBinding()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = RotatedAnimation();
        using TemporaryAnimation animation = new(fixture);
        AssetEntry missing = MissingAnimation(animation);
        using PoseView view = new(
            game.Profile,
            [animation.Entry, missing],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry);
        SetAnimationState(view, animation, syntheticSkin: true);
        Assert.True(view.AnimationForShot(animation.Entry.NameHash, 0));
        TogglePlay(view);
        Assert.True(Field<bool>(view, "_animating"));
        AssertAnimatesAwayFromBind(view);
        Field<TextBox>(view, "_animationBox").Text =
            missing.NameHash.ToString("X16");

        RunUseAnimation(owner, view);

        AssertTechnicalFailureCleared(view, "missing-body.dpc");
    }

    [Fact]
    public void AnimationForShotTechnicalFailureStopsPlaybackAndClearsBinding()
    {
        using TemporaryGame game = new();
        AnimationFixture fixture = RotatedAnimation();
        using TemporaryAnimation animation = new(fixture);
        AssetEntry missing = MissingAnimation(animation);
        using PoseView view = new(
            game.Profile,
            [animation.Entry, missing],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry);
        SetAnimationState(view, animation, syntheticSkin: true);
        Assert.True(view.AnimationForShot(animation.Entry.NameHash, 0));
        TogglePlay(view);
        Assert.True(Field<bool>(view, "_animating"));
        AssertAnimatesAwayFromBind(view);

        bool applied = view.AnimationForShot(missing.NameHash, 0);

        Assert.False(applied);
        AssertTechnicalFailureCleared(view, "missing-body.dpc");
    }

    [Fact]
    public void PlaybackSamplesElapsedTimeAndDeclaredDuration()
    {
        using TemporaryGame game = new();
        AnimationFixture fixture = RotatedAnimation();
        using TemporaryAnimation animation = new(fixture);
        long now = 0;
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry,
            clockTimestampForTest: () => now);
        SetAnimationState(view, animation, syntheticSkin: true);
        BindForPlayback(view);

        TogglePlay(view);
        Assert.True(Field<bool>(view, "_animating"));

        now = 250;
        AdvanceFrame(view);
        Assert.Equal(7, Field<int>(view, "_frame"));

        now = 500;
        AdvanceFrame(view);
        Assert.Equal(15, Field<int>(view, "_frame"));

        now = 990;
        AdvanceFrame(view);
        Assert.Equal(29, Field<int>(view, "_frame"));

        now = 1000;
        AdvanceFrame(view);
        Assert.Equal(0, Field<int>(view, "_frame"));
        Assert.Equal("frame 0/29", Field<Label>(view, "_frameLabel").Text);
    }

    [Fact]
    public void RebindingToSingleFrameWhilePlayingStopsPlayback()
    {
        using TemporaryGame game = new();
        AnimationFixture fixture = RotatedAnimation();
        using TemporaryAnimation animation = new(fixture);
        long now = 0;
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry,
            clockTimestampForTest: () => now);
        SetAnimationState(view, animation, syntheticSkin: true);
        BindForPlayback(view);
        TogglePlay(view);
        now = 250;
        AdvanceFrame(view);
        Assert.Equal(7, Field<int>(view, "_frame"));

        BindForPlayback(view, 1f, 1);

        Assert.False(Field<bool>(view, "_animating"));
        Assert.False(Field<System.Windows.Forms.Timer>(view, "_timer").Enabled);
        Assert.Equal("Play", Field<Button>(view, "_animationPlay").Text);
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
        Assert.Equal(0, Field<int>(view, "_frame"));
    }

    [Fact]
    public void ShotWhilePlayingContinuesFromTheShotFrame()
    {
        using TemporaryGame game = new();
        AnimationFixture fixture = RotatedAnimation();
        using TemporaryAnimation animation = new(fixture);
        long now = 0;
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry,
            clockTimestampForTest: () => now);
        SetAnimationState(view, animation, syntheticSkin: true);
        BindForPlayback(view);
        TogglePlay(view);
        now = 250;
        AdvanceFrame(view);
        Assert.Equal(7, Field<int>(view, "_frame"));

        Assert.True(view.AnimationForShot(animation.Entry.NameHash, 10));
        Assert.Equal(10, Field<int>(view, "_frame"));

        now = 500;
        AdvanceFrame(view);
        Assert.Equal(17, Field<int>(view, "_frame"));
    }

    [Fact]
    public void SingleFrameClipDoesNotStartPlayback()
    {
        using TemporaryGame game = new();
        AnimationFixture fixture = RotatedAnimation();
        using TemporaryAnimation animation = new(fixture);
        long now = 0;
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry,
            clockTimestampForTest: () => now);
        SetAnimationState(view, animation, syntheticSkin: true);
        BindForPlayback(view, 1f, 1);

        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
        Assert.False(Field<System.Windows.Forms.Timer>(view, "_timer").Enabled);
        Assert.False(Field<bool>(view, "_animating"));
        Assert.Equal(0, Field<int>(view, "_frame"));
    }

    [Fact]
    public void PlaybackPauseResumeExcludesPausedTime()
    {
        using TemporaryGame game = new();
        AnimationFixture fixture = RotatedAnimation();
        using TemporaryAnimation animation = new(fixture);
        long now = 0;
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry,
            clockTimestampForTest: () => now);
        SetAnimationState(view, animation, syntheticSkin: true);
        BindForPlayback(view);

        TogglePlay(view);
        now = 250;
        AdvanceFrame(view);
        Assert.Equal(7, Field<int>(view, "_frame"));

        TogglePlay(view);
        Assert.False(Field<System.Windows.Forms.Timer>(view, "_timer").Enabled);
        now = 10_250;
        AdvanceFrame(view);
        Assert.Equal(7, Field<int>(view, "_frame"));

        TogglePlay(view);
        Assert.True(Field<System.Windows.Forms.Timer>(view, "_timer").Enabled);
        now = 10_500;
        AdvanceFrame(view);
        Assert.Equal(14, Field<int>(view, "_frame"));
    }

    [Fact]
    public void PlaybackUsesDeclaredDurationNotTheFallbackGrid()
    {
        using TemporaryGame game = new();
        AnimationFixture fixture = RotatedAnimation();
        using TemporaryAnimation animation = new(fixture);
        long now = 0;
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry,
            clockTimestampForTest: () => now);
        SetAnimationState(view, animation, syntheticSkin: true);
        BindForPlayback(view, 2f);

        TogglePlay(view);
        now = 500;
        AdvanceFrame(view);
        Assert.Equal(7, Field<int>(view, "_frame"));
    }

    [Fact]
    public void RebindingWhilePlayingContinuesPlaybackFromTheFirstFrame()
    {
        using TemporaryGame game = new();
        AnimationFixture fixture = RotatedAnimation();
        using TemporaryAnimation animation = new(fixture);
        long now = 0;
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry,
            clockTimestampForTest: () => now);
        SetAnimationState(view, animation, syntheticSkin: true);
        BindForPlayback(view);
        TogglePlay(view);
        now = 250;
        AdvanceFrame(view);
        Assert.Equal(7, Field<int>(view, "_frame"));

        BindForPlayback(view);
        Assert.True(Field<bool>(view, "_animating"));
        Assert.Equal(0, Field<int>(view, "_frame"));

        now = 500;
        AdvanceFrame(view);
        Assert.Equal(7, Field<int>(view, "_frame"));
    }

    [Fact]
    public async Task UnexpectedPoseLoadFaultCleansUpInFlightState()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile,
            GameSessionTestData.Catalog(Array.Empty<AssetEntry>()));
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: false,
            session: session,
            beforePoseLoadForTest: () =>
                throw new InvalidOperationException("pose setup fault"));
        Task load = view.LoadAsync();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.IsCompleted,
            "pose load did not fault");
        await Assert.ThrowsAsync<InvalidOperationException>(() => load);

        Assert.False(Field<bool>(view, "_loadInFlight"));
        Assert.False(Field<bool>(view, "_loading"));
        Assert.Null(Field<CancellationTokenSource?>(view, "_loadCancel"));

        session.Dispose();
        _ = session.Token.WaitHandle;
        view.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
    }

    [Fact]
    public async Task DisposeDuringBlockedPoseLoadRetainsLeaseUntilWorkerEnds()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile,
            GameSessionTestData.Catalog(Array.Empty<AssetEntry>()));
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: false,
            session: session,
            beforePoseLoadForTest: () =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            });
        Task load = view.LoadAsync();
        Assert.True(
            entered.Wait(TimeSpan.FromSeconds(10)),
            "pose load did not reach the barrier");

        try
        {
            session.Dispose();
            _ = session.Token.WaitHandle;
            view.Dispose();
            Assert.False(load.IsCompleted);
            _ = session.Token.WaitHandle;

            release.Set();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => load.IsCompleted,
                "pose load did not finish after the barrier was released");
            await load;

            Assert.False(Field<bool>(view, "_loaded"));
            Assert.Null(Field<SkinDeformer?>(view, "_deformer"));
            Assert.Null(Field<SkeletonData?>(view, "_skeleton"));
            Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task SecondUseCancelsBlockedFirstBeforeItPublishes()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation first = new(
            AnimationFixture.PackedValid(2f, 0x1111111111111111));
        using TemporaryAnimation second = new(
            AnimationFixture.PackedRotated(
                32768, 32768, 55924, FixtureBoneHash, 0x2222222222222222));
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken firstToken = default;
        int calls = 0;
        using PoseView view = CreateAnimationView(
            game.Profile,
            [first.Entry, second.Entry],
            token =>
            {
                if (Interlocked.Increment(ref calls) != 1)
                {
                    return;
                }

                firstToken = token;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            });
        SetAnimationState(view, second, syntheticSkin: true);
        Field<TextBox>(view, "_animationBox").Text =
            first.Entry.NameHash.ToString("X16");

        Task firstTask = UseAnimation(view);
        Assert.True(
            entered.Wait(TimeSpan.FromSeconds(10)),
            "the first animation load did not block");
        Assert.False(firstToken.IsCancellationRequested);

        Field<TextBox>(view, "_animationBox").Text =
            second.Entry.NameHash.ToString("X16");
        Task secondTask = UseAnimation(view);
        Assert.True(
            firstToken.IsCancellationRequested,
            "the newer animation use did not cancel the blocked first load");

        try
        {
            // The newer worker waits for the canceled worker to leave the bounded gate.
            release.Set();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => secondTask.IsCompleted,
                "the second animation load did not complete");
            await secondTask;
            AnimationClipBinding binding = Field<AnimationClipBinding>(view, "_binding");
            Assert.Equal(1, binding.MappedBones);
            Assert.Contains(
                "| 1 animated | frame 0 of 29",
                Field<Label>(view, "_status").Text,
                StringComparison.Ordinal);
            Assert.Equal("frame 0/29", Field<Label>(view, "_frameLabel").Text);
            Assert.True(Field<Button>(view, "_animationPlay").Enabled);

            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => firstTask.IsCompleted,
                "the canceled first animation load did not complete");
            await firstTask;
            Assert.Same(binding, Field<AnimationClipBinding>(view, "_binding"));
            Assert.Contains(
                "| 1 animated | frame 0 of 29",
                Field<Label>(view, "_status").Text,
                StringComparison.Ordinal);
            Assert.Equal("frame 0/29", Field<Label>(view, "_frameLabel").Text);
            Assert.True(Field<Button>(view, "_animationUse").Enabled);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task DisposeDuringBlockedAnimationLoadCancelsAndDoesNotPublish()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(
            AnimationFixture.PackedRotated(
                32768, 32768, 55924, FixtureBoneHash));
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken token = default;
        PoseView view = CreateAnimationView(
            game.Profile,
            [animation.Entry],
            value =>
            {
                token = value;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            });
        try
        {
            SetAnimationState(view, animation, syntheticSkin: true);
            AnimationClipBinding initial = Field<AnimationClipBinding>(view, "_binding");

            Task task = UseAnimation(view);
            Assert.True(
                entered.Wait(TimeSpan.FromSeconds(10)),
                "the animation load did not block");

            view.Dispose();
            Assert.True(token.IsCancellationRequested, "dispose did not cancel the load");
            release.Set();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => task.IsCompleted,
                "the disposed animation load did not complete");
            await task;

            Assert.Same(initial, Field<AnimationClipBinding>(view, "_binding"));
            Assert.Null(Field<CancellationTokenSource?>(view, "_animationCancel"));
        }
        finally
        {
            release.Set();
            view.Dispose();
        }
    }

    [Fact]
    public async Task SessionDisposalCancelsLinkedAnimationLoad()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(
            AnimationFixture.PackedRotated(
                32768, 32768, 55924, FixtureBoneHash));
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) = CreatePoseFiles(game);
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken token = default;
        using PoseView view = new(
            game.Profile,
            [skin, mesh, animation.Entry],
            skin,
            skeletonRoot,
            showAnimation: true,
            animationEntry: animation.Entry,
            session: session,
            beforeAnimationLoadForTest: value =>
            {
                token = value;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            });

        Task load = view.LoadAsync();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => load.IsCompleted,
            "the pose load did not complete");
        await load;
        Assert.True(Field<bool>(view, "_loaded"));
        Assert.Null(Field<AnimationClipBinding?>(view, "_binding"));

        Field<TextBox>(view, "_animationBox").Text =
            animation.Entry.NameHash.ToString("X16");
        Task use = UseAnimation(view);
        Assert.True(
            entered.Wait(TimeSpan.FromSeconds(10)),
            "the animation load did not block");
        Assert.False(token.IsCancellationRequested);

        session.Dispose();
        Assert.True(
            token.IsCancellationRequested,
            "session disposal did not cancel the linked animation load");
        release.Set();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => use.IsCompleted,
            "the canceled animation load did not complete");
        await use;

        Assert.Null(Field<AnimationClipBinding?>(view, "_binding"));
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
    }

    [Fact]
    public async Task MissingSkeletonRestoresTheAnimationButton()
    {
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using PoseView view = CreateAnimationView(game.Profile, [animation.Entry]);
        Field<Button>(view, "_animationUse").Enabled = false;

        Task task = UseAnimation(view);
        await task;

        Assert.True(Field<Button>(view, "_animationUse").Enabled);
    }

    [Fact]
    public void ValidAnimationUseStillBindsAndEnablesPlay()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(
            AnimationFixture.PackedRotated(
                32768, 32768, 55924, FixtureBoneHash));
        using PoseView view = CreateAnimationView(game.Profile, [animation.Entry]);
        SetAnimationState(view, animation, syntheticSkin: true);
        Field<TextBox>(view, "_animationBox").Text =
            animation.Entry.NameHash.ToString("X16");

        RunUseAnimation(owner, view);

        AnimationClipBinding binding = Field<AnimationClipBinding>(view, "_binding");
        Assert.Equal(1, binding.MappedBones);
        Assert.Contains(
            "| 1 animated | frame 0 of 29",
            Field<Label>(view, "_status").Text,
            StringComparison.Ordinal);
        Assert.Equal("frame 0/29", Field<Label>(view, "_frameLabel").Text);
        Assert.True(Field<Button>(view, "_animationPlay").Enabled);
        Assert.True(Field<Button>(view, "_animationUse").Enabled);
    }

    [Fact]
    public void ClipReadReceivesTheAsyncOperationToken()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(RotatedAnimation());
        CancellationToken observed = default;
        using PoseView view = CreateAnimationView(
            game.Profile,
            [animation.Entry],
            readClipForTest: (data, body, token) =>
            {
                observed = token;
                return AnimationClipReader.TryRead(data, body, token);
            });
        SetAnimationState(view, animation, syntheticSkin: true);

        RunUseAnimation(owner, view);

        Assert.NotEqual(default, observed);
        Assert.False(observed.IsCancellationRequested);
        Assert.NotNull(Field<AnimationClipBinding?>(view, "_binding"));
        Assert.Contains("| 1 animated", Field<Label>(view, "_status").Text);
    }

    [Fact]
    public void BudgetExceededShowsBudgetDiagnosticWithoutUnsupportedClaim()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(RotatedAnimation());
        const string detail =
            "animation 0x1111222233334444: decoded rotation budget exceeded: " +
            "projected 1048577 rotations / 16777232 bytes exceeds 1048576 rotations / 16777216 bytes.";
        using PoseView view = CreateAnimationView(
            game.Profile,
            [animation.Entry],
            readClipForTest: (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.DecodedBudgetExceeded, null, detail));
        SetAnimationState(view, animation, syntheticSkin: true);

        RunUseAnimation(owner, view);

        string status = Field<Label>(view, "_status").Text;
        Assert.Equal($"{AnimationText.PackedRotationBudgetExceeded} {detail}", status);
        Assert.Contains("budget exceeded", status, StringComparison.Ordinal);
        Assert.DoesNotContain(AnimationText.PackedRotationUnsupported, status);
        Assert.DoesNotContain("unit sphere", status, StringComparison.OrdinalIgnoreCase);
        Assert.Null(Field<AnimationClipBinding?>(view, "_binding"));
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
    }

    [Fact]
    public async Task SessionDisposalDuringCommitDrainSuppressesPublication()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(RotatedAnimation());
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        Assert.True(session.TryBeginCommit(out GameSessionCommit? acquired));
        using GameSessionCommit commit = acquired
            ?? throw new InvalidOperationException("commit permit was not acquired");
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken operationToken = default;
        using PoseView view = new(
            game.Profile,
            [animation.Entry],
            animation.Entry,
            0,
            showAnimation: true,
            animationEntry: animation.Entry,
            session: session,
            beforeAnimationLoadForTest: token =>
            {
                operationToken = token;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            });
        SetAnimationState(view, animation, syntheticSkin: true);
        AnimationClipBinding initial = Field<AnimationClipBinding>(view, "_binding");
        string initialStatus = Field<Label>(view, "_status").Text;

        Task use = UseAnimation(view);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the load did not block");
        Task dispose = Task.Run(session.Dispose);
        Assert.True(
            SpinWait.SpinUntil(() => session.IsDisposed, TimeSpan.FromSeconds(10)),
            "session disposal did not publish its disposed state");
        Assert.False(dispose.IsCompleted, "dispose returned while the commit permit was held");
        // Dispose has not canceled the lifetime yet; only the live-session predicate can
        // suppress publication in this window.
        Assert.False(operationToken.IsCancellationRequested);

        try
        {
            release.Set();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => use.IsCompleted,
                "the load did not finish after the drain barrier");
            await use;

            Assert.Same(initial, Field<AnimationClipBinding>(view, "_binding"));
            Assert.Equal(initialStatus, Field<Label>(view, "_status").Text);
            Assert.False(Field<Button>(view, "_animationUse").Enabled);
        }
        finally
        {
            release.Set();
        }

        commit.Dispose();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => dispose.IsCompleted,
            "session dispose did not complete");
        await dispose;
    }

    [Fact]
    public async Task ScreenshotBypassesBlockedAsyncWorkerAndCancelsIt()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(RotatedAnimation());
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken token = default;
        using PoseView view = CreateAnimationView(
            game.Profile,
            [animation.Entry],
            value =>
            {
                token = value;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            });
        SetAnimationState(view, animation, syntheticSkin: true);

        Task asyncUse = UseAnimation(view);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the async load did not block");
        try
        {
            Assert.True(
                view.AnimationForShot(animation.Entry.NameHash, 0),
                "the synchronous screenshot path was blocked by the async worker");
            Assert.True(token.IsCancellationRequested, "the screenshot did not cancel the async load");
        }
        finally
        {
            release.Set();
        }

        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => asyncUse.IsCompleted,
            "the canceled async load did not complete");
        await asyncUse;
        AnimationClipBinding binding = Field<AnimationClipBinding>(view, "_binding");
        Assert.Equal(1, binding.MappedBones);
        Assert.Contains("| 1 animated", Field<Label>(view, "_status").Text);
        Assert.True(Field<Button>(view, "_animationPlay").Enabled);
    }

    [Fact]
    public async Task TwentySelectionsKeepOneAsyncWorkerAndTheNewestWins()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(RotatedAnimation());
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        int active = 0;
        int peak = 0;
        int entries = 0;
        using PoseView view = CreateAnimationView(
            game.Profile,
            [animation.Entry],
            _ =>
            {
                Interlocked.Increment(ref entries);
                int now = Interlocked.Increment(ref active);
                int seen;
                do
                {
                    seen = Volatile.Read(ref peak);
                }
                while (now > seen && Interlocked.CompareExchange(ref peak, now, seen) != seen);

                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
                Interlocked.Decrement(ref active);
            });
        SetAnimationState(view, animation, syntheticSkin: true);

        Task[] tasks = new Task[20];
        try
        {
            Field<TextBox>(view, "_animationBox").Text =
                animation.Entry.NameHash.ToString("X16");
            tasks[0] = UseAnimation(view);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "no worker started");
            Assert.Equal(1, Volatile.Read(ref active));

            for (int index = 1; index < tasks.Length; index++)
            {
                Field<TextBox>(view, "_animationBox").Text =
                    animation.Entry.NameHash.ToString("X16");
                tasks[index] = UseAnimation(view);
            }

            release.Set();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => tasks.All(task => task.IsCompleted),
                "the burst did not drain");
            await Task.WhenAll(tasks);
        }
        finally
        {
            release.Set();
        }

        Assert.Equal(1, Volatile.Read(ref peak));
        // The first worker is canceled and the newest selection runs after it leaves the gate.
        // A canceled waiter can still acquire the semaphore on its cancellation race, so the
        // total number of hook entries is bounded but not exactly two.
        Assert.InRange(Volatile.Read(ref entries), 2, 20);
        Assert.NotNull(Field<AnimationClipBinding?>(view, "_binding"));
        Assert.Contains("| 1 animated", Field<Label>(view, "_status").Text);
        Assert.True(Field<Button>(view, "_animationPlay").Enabled);
    }

    [Fact]
    public async Task StaleTechnicalFailureDoesNotReplaceANewerBinding()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation first = new(
            AnimationFixture.PackedRotated(
                32768, 32768, 55924, FixtureBoneHash, 0x1111111111111111));
        using TemporaryAnimation second = new(
            AnimationFixture.PackedRotated(
                32768, 32768, 55924, FixtureBoneHash, 0x2222222222222222));
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        int calls = 0;
        CancellationToken firstToken = default;
        using PoseView view = CreateAnimationView(
            game.Profile,
            [first.Entry, second.Entry],
            readClipForTest: (data, body, token) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstToken = token;
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(10));
                    throw new InvalidDataException("stale clip read failure");
                }

                return AnimationClipReader.TryRead(data, body, token);
            });
        SetAnimationState(view, second, syntheticSkin: true);
        Field<TextBox>(view, "_animationBox").Text = first.Entry.NameHash.ToString("X16");

        Task firstUse = UseAnimation(view);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the first load did not block");
        Field<TextBox>(view, "_animationBox").Text = second.Entry.NameHash.ToString("X16");
        Task secondUse = UseAnimation(view);
        Assert.True(firstToken.IsCancellationRequested);
        Assert.False(Field<Button>(view, "_animationUse").Enabled);

        try
        {
            release.Set();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => secondUse.IsCompleted,
                "the newer load did not complete");
            await secondUse;
            Assert.NotNull(Field<AnimationClipBinding?>(view, "_binding"));
            Assert.Contains("| 1 animated", Field<Label>(view, "_status").Text);
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => firstUse.IsCompleted,
                "the stale load did not complete");
            await firstUse;
        }
        finally
        {
            release.Set();
        }

        Assert.DoesNotContain("stale clip read failure", Field<Label>(view, "_status").Text);
        Assert.NotNull(Field<AnimationClipBinding?>(view, "_binding"));
        Assert.True(Field<Button>(view, "_animationUse").Enabled);
    }

    [Fact]
    public async Task InvalidHashSupersedesABlockedLoadWithoutPublishing()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(RotatedAnimation());
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken token = default;
        using PoseView view = CreateAnimationView(
            game.Profile,
            [animation.Entry],
            value =>
            {
                token = value;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            });
        SetAnimationState(view, animation, syntheticSkin: true);
        AnimationClipBinding initial = Field<AnimationClipBinding>(view, "_binding");
        string initialStatus = Field<Label>(view, "_status").Text;

        Task use = UseAnimation(view);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the load did not block");
        Field<TextBox>(view, "_animationBox").Text = "not-a-hash";
        await UseAnimation(view);

        Assert.True(token.IsCancellationRequested);
        Assert.Equal("animation hash must be 16 hex digits.", Field<Label>(view, "_status").Text);
        try
        {
            release.Set();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => use.IsCompleted,
                "the superseded load did not complete");
            await use;
        }
        finally
        {
            release.Set();
        }

        Assert.Same(initial, Field<AnimationClipBinding>(view, "_binding"));
        Assert.Equal("animation hash must be 16 hex digits.", Field<Label>(view, "_status").Text);
        Assert.NotEqual(initialStatus, Field<Label>(view, "_status").Text);
    }

    [Fact]
    public async Task DisposeDuringClipReadCancelsTheWorkerBeforePublication()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new(RotatedAnimation());
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        CancellationToken token = default;
        PoseView view = CreateAnimationView(
            game.Profile,
            [animation.Entry],
            readClipForTest: (data, body, value) =>
            {
                token = value;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
                return AnimationClipReader.TryRead(data, body, value);
            });
        try
        {
            SetAnimationState(view, animation, syntheticSkin: true);
            AnimationClipBinding initial = Field<AnimationClipBinding>(view, "_binding");
            string initialStatus = Field<Label>(view, "_status").Text;

            Task use = UseAnimation(view);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the clip read did not block");
            view.Dispose();
            Assert.True(token.IsCancellationRequested, "dispose did not cancel the clip read");

            release.Set();
            ThumbnailTestSupport.PumpUntil(
                owner.Context,
                () => use.IsCompleted,
                "the disposed clip read did not complete");
            await use;

            Assert.Same(initial, Field<AnimationClipBinding>(view, "_binding"));
            Assert.Equal(initialStatus, Field<Label>(view, "_status").Text);
            Assert.Null(Field<CancellationTokenSource?>(view, "_animationCancel"));
        }
        finally
        {
            release.Set();
            view.Dispose();
        }
    }

    private static PoseView CreateView(GameProfile profile, AssetEntry animation) =>
        new(
            profile,
            [animation],
            animation,
            0,
            showAnimation: true,
            animationEntry: animation);

    private static PoseView CreateAnimationView(
        GameProfile profile,
        IReadOnlyList<AssetEntry> animations,
        Action<CancellationToken>? beforeAnimationLoadForTest = null,
        Func<AnimationData, byte[], CancellationToken, AnimationClipReadResult>? readClipForTest = null) =>
        new(
            profile,
            animations,
            animations[0],
            0,
            showAnimation: true,
            animationEntry: null,
            beforeAnimationLoadForTest: beforeAnimationLoadForTest,
            readClipForTest: readClipForTest);

    private static void SetAnimationState(
        PoseView view,
        TemporaryAnimation animation,
        bool syntheticSkin)
    {
        SkeletonData skeleton = Skeleton();
        if (syntheticSkin)
        {
            (SkeletonData fixtureSkeleton, SkinDeformer deformer) =
                CreateSkeletonAndDeformer();
            skeleton = fixtureSkeleton;
            SetField(view, "_deformer", deformer);
            Field<MeshView>(view, "_view").SetMesh(deformer.Deform(null));
        }

        SetField(view, "_skeleton", skeleton);
        SetField(
            view,
            "_binding",
            AnimationClipBinding.Create(
                new AnimationClip(1f, 30, 1, 30, Array.Empty<AnimationClipBone>(), 0),
                skeleton));
        Field<Button>(view, "_animationPlay").Enabled = true;
        Field<Label>(view, "_frameLabel").Text = "frame 5/29";
        Field<TextBox>(view, "_animationBox").Text =
            animation.Entry.NameHash.ToString("X16");
    }

    private static SkeletonData Skeleton() => new(
        new SkeletonHead(SkeletonHead.SkeletonClass, 0x123456789ABCDEF0, 0, 0, 0, 0, 1),
        Array.Empty<SkeletonBone>(),
        0,
        0);

    private static (SkeletonData Skeleton, SkinDeformer Deformer) CreateSkeletonAndDeformer()
    {
        byte[] skeletonBody = CreateSkeletonBody();
        SkeletonHead skeletonHead = new(
            SkeletonHead.SkeletonClass,
            FixtureSkeletonHash,
            0,
            0,
            (uint)skeletonBody.Length,
            (uint)skeletonBody.Length,
            1);
        SkeletonData skeleton = SkeletonData.Parse(skeletonHead, skeletonBody, "fixture");

        byte[] skinBody = CreateSkinBody();
        SkinHead skinHead = new(
            SkinHead.SkinClass,
            FixtureSkinHash,
            0,
            0,
            (uint)skinBody.Length,
            (uint)skinBody.Length,
            3,
            SkinStorage.Lz4);
        SkinData skin = SkinData.Parse(skinHead, skinBody, "fixture", _ => 1);
        SkinDeformer deformer = SkinDeformer.Create(
            skin,
            skeleton,
            hash => hash == FixtureMeshHash
                ? new MeshGeometry([new Vector3(1, 0, 0)], [], Vector3.Zero, Vector3.Zero)
                : null);
        return (skeleton, deformer);
    }

    private static AnimationFixture RotatedAnimation() =>
        AnimationFixture.PackedRotated(
            32768,
            32768,
            55924,
            FixtureBoneHash);

    private static byte[] CreateSkeletonBody()
    {
        byte[] skeletonBody = new byte[4 + SkeletonData.BoneRecordSize];
        BinaryPrimitives.WriteInt32LittleEndian(skeletonBody, 1);
        const int bone = 4;
        BinaryPrimitives.WriteUInt64LittleEndian(
            skeletonBody.AsSpan(bone + 0xC4), FixtureBoneHash);
        BinaryPrimitives.WriteUInt64LittleEndian(
            skeletonBody.AsSpan(bone + 0xCC), FixtureSkeletonHash);
        BinaryPrimitives.WriteInt32LittleEndian(skeletonBody.AsSpan(bone + 0x120), -1);
        BinaryPrimitives.WriteInt32LittleEndian(skeletonBody.AsSpan(bone + 0x124), -1);
        BinaryPrimitives.WriteSingleLittleEndian(skeletonBody.AsSpan(bone + 0xD4), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(skeletonBody.AsSpan(bone + 0xE8), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(skeletonBody.AsSpan(bone + 0xFC), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(skeletonBody.AsSpan(bone + 0x110), 1f);
        return skeletonBody;
    }

    private static byte[] CreateSkinBody()
    {
        // One mesh link, one 12-byte vertex, one skin bone. The vertex block carries the
        // measured 02 01 20 00 flag word at offset 24.
        byte[] skinBody = new byte[64];
        BinaryPrimitives.WriteInt32LittleEndian(skinBody, 1);
        BinaryPrimitives.WriteUInt64LittleEndian(skinBody.AsSpan(4), FixtureMeshHash);
        BinaryPrimitives.WriteInt32LittleEndian(skinBody.AsSpan(12), 1);
        BinaryPrimitives.WriteInt32LittleEndian(skinBody.AsSpan(16), 1);
        BinaryPrimitives.WriteInt32LittleEndian(skinBody.AsSpan(20), 12);
        skinBody[24] = 0x02;
        skinBody[25] = 0x01;
        skinBody[26] = 0x20;
        skinBody[27] = 0x00;
        BinaryPrimitives.WriteUInt64LittleEndian(skinBody.AsSpan(28), FixtureSkinHash);
        BinaryPrimitives.WriteInt32LittleEndian(skinBody.AsSpan(36), 0);
        BinaryPrimitives.WriteInt32LittleEndian(skinBody.AsSpan(48), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(
            skinBody.AsSpan(52), FixtureBoneHash);
        BinaryPrimitives.WriteInt32LittleEndian(skinBody.AsSpan(60), 0);
        return skinBody;
    }

    // Shared with the inspector/large-view playback tests; keep the fixture stable.
    internal static (AssetEntry Skin, AssetEntry Mesh, ulong SkeletonRoot) CreatePoseFiles(
        TemporaryGame game,
        bool multiSetMesh = false)
    {
        string data = Path.Combine(game.Root, "DATAS");
        string skeletonPath = Path.Combine(data, "pose-skeleton.DPC");
        string skinPath = Path.Combine(data, "pose-skin.DPC");
        string meshPath = Path.Combine(data, "pose-mesh.DPC");

        byte[] skeletonObject = SkeletonObject();
        byte[] skeletonFile = new byte[Math.Max(0x101, skeletonObject.Length)];
        skeletonObject.CopyTo(skeletonFile, 0);
        File.WriteAllBytes(skeletonPath, skeletonFile);

        byte[] skinObject = SkinObject();
        File.WriteAllBytes(skinPath, skinObject);

        byte[] meshObject = multiSetMesh ? MultiSetMeshObject() : MeshObject();
        File.WriteAllBytes(meshPath, meshObject);

        AssetEntry skin = new(
            skinPath,
            skinPath,
            false,
            new DpcEntry(
                FixtureSkinHash,
                SkinHead.SkinClass,
                0,
                0,
                (uint)skinObject.Length,
                0,
                0,
                0,
                0),
            null,
            null);
        AssetEntry mesh = new(
            meshPath,
            meshPath,
            false,
            new DpcEntry(
                FixtureMeshHash,
                MeshHead.ClassHash,
                0,
                0,
                (uint)meshObject.Length,
                0,
                0,
                0,
                0),
            null,
            null);
        return (skin, mesh, FixtureSkeletonHash);
    }

    internal static AssetEntry CreateDifferentValidMesh(TemporaryGame game)
    {
        string path = Path.Combine(game.Root, "DATAS", "pose-mesh-different.DPC");
        byte[] payload = MinimalMeshPayload();
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(0x2C), 4f);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(0x30), 5f);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(0x34), 6f);
        byte[] mesh = Lz4Object(payload, MeshHead.ClassHash, FixtureMeshHash, 0x40, 11);
        File.WriteAllBytes(path, mesh);
        return new AssetEntry(
            path,
            path,
            false,
            new DpcEntry(
                FixtureMeshHash,
                MeshHead.ClassHash,
                0,
                0,
                (uint)mesh.Length,
                0,
                0,
                0,
                0),
            null,
            null);
    }

    private static byte[] SkeletonObject() =>
        Lz4Object(
            CreateSkeletonBody(),
            SkeletonHead.SkeletonClass,
            FixtureSkeletonHash,
            SkeletonHead.HeaderSize + SkeletonHead.ExtraSize,
            1);

    private static byte[] SkinObject() =>
        Lz4Object(
            CreateSkinBody(),
            SkinHead.SkinClass,
            FixtureSkinHash,
            SkinHead.HeaderSize + 3,
            3);

    private static byte[] MeshObject() =>
        Lz4Object(
            MinimalMeshPayload(),
            MeshHead.ClassHash,
            FixtureMeshHash,
            0x40,
            11);

    private static byte[] MultiSetMeshObject() =>
        Lz4Object(
            MultiSetMeshPayload(),
            MeshHead.ClassHash,
            FixtureMeshHash,
            0x40,
            11);

    // Two indexed streams. ToSurface can preview both sets; ToGeometry must
    // reject the record rather than silently project only set zero.
    private static byte[] MultiSetMeshPayload()
    {
        const int firstStride = 32;
        const int secondStride = 32;
        const int secondCount = 3;
        int size = 0x18 + 20 + 4 * firstStride + 20 + secondCount * secondStride
            + 4 + 16 + 6 * 2 + 16 + 3 * 2 + 8 + 2 * 40 + 24;
        byte[] payload = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x14), 2);
        int at = 0x18;
        WriteMeshStream(payload, ref at, 4, firstStride, 0x0102, 0xA1);
        WriteMeshPosition(payload, at, 0, 0f, 0f, 0f);
        WriteMeshPosition(payload, at, 1, 1f, 0f, 0f);
        WriteMeshPosition(payload, at, 2, 1f, 1f, 0f);
        WriteMeshPosition(payload, at, 3, 0f, 1f, 0f);
        at += 4 * firstStride;

        WriteMeshStream(payload, ref at, secondCount, secondStride, 0x0102, 0xA2);
        WriteMeshPosition(payload, at, 0, 2f, 0f, 0f);
        WriteMeshPosition(payload, at, 1, 2f, 1f, 0f);
        WriteMeshPosition(payload, at, 2, 2f, 2f, 0f);
        at += secondCount * secondStride;

        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), 2);
        at += 4;
        WriteMeshIndexSet(payload, ref at, 6, 0xA3);
        WriteMeshIndex(payload, at, 0);
        WriteMeshIndex(payload, at + 2, 1);
        WriteMeshIndex(payload, at + 4, 2);
        WriteMeshIndex(payload, at + 6, 0);
        WriteMeshIndex(payload, at + 8, 2);
        WriteMeshIndex(payload, at + 10, 3);
        at += 12;
        WriteMeshIndexSet(payload, ref at, 3, 0xA5);
        WriteMeshIndex(payload, at, 0);
        WriteMeshIndex(payload, at + 2, 1);
        WriteMeshIndex(payload, at + 4, 2);
        at += 6;

        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 4), 2);
        at += 8;
        WriteMeshGroup(payload, ref at, 4, 0, 2);
        WriteMeshGroup(payload, ref at, 3, 0, 1);
        return payload;
    }

    private static void WriteMeshStream(
        byte[] payload,
        ref int at,
        int count,
        int stride,
        ushort flags,
        ulong hash)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), (uint)count);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 4), (uint)stride);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 8), flags);
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(at + 12), hash);
        at += 20;
    }

    private static void WriteMeshPosition(
        byte[] payload,
        int at,
        int vertex,
        float x,
        float y,
        float z)
    {
        int position = at + vertex * 32;
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(position), x);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(position + 4), y);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(position + 8), z);
    }

    private static void WriteMeshIndexSet(byte[] payload, ref int at, int count, ulong hash)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), (uint)count);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 4), 0x0102);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 6), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(at + 8), hash);
        at += 16;
    }

    private static void WriteMeshIndex(byte[] payload, int at, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at), value);

    private static void WriteMeshGroup(
        byte[] payload,
        ref int at,
        int vertices,
        int indexOffset,
        int faces)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), 0x00020004);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 8), (uint)vertices);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 12), (uint)indexOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 16), (uint)faces);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 28), 0xFFFF0020);
        at += 40;
    }

    private static byte[] Lz4Object(
        byte[] body,
        ulong classHash,
        ulong nameHash,
        int payloadOffset,
        ushort version)
    {
        byte[] frame = Lz4Frame(body, out uint stored);
        byte[] obj = new byte[payloadOffset + frame.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(obj, classHash);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(8), nameHash);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(0x10), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x24), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x28), (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x2C), stored);
        BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(0x30), version);
        obj[0x32] = 2;
        frame.CopyTo(obj, payloadOffset);
        return obj;
    }

    private static byte[] Lz4Frame(byte[] body, out uint storedSize)
    {
        byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
        int written = LZ4Codec.Encode(body, block);
        storedSize = (uint)(written + 8);
        byte[] frame = new byte[storedSize];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), storedSize);
        block.AsSpan(0, written).CopyTo(frame.AsSpan(8));
        return frame;
    }

    private static byte[] MinimalMeshPayload()
    {
        byte[] payload = new byte[0x96];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x14), 1);
        int at = 0x18;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 4), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 8), 0x0102);
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(at + 12), 0xA1);
        at = 0x4C;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), 1);
        at = 0x50;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 4), 0x0102);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at + 6), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(at + 8), 0xA3);
        at = 0x66;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 4), 1);
        at = 0x6E;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), 0x00020004);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 12), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at + 20), 0);
        return payload;
    }

    private static AssetEntry MissingAnimation(TemporaryAnimation animation)
    {
        string directory = Path.GetDirectoryName(animation.FilePath)
            ?? throw new InvalidOperationException("fixture directory missing.");
        return GameSessionTestData.Entry(
            Path.Combine(directory, "missing-body.dpc"),
            0x7777666655554444,
            32,
            AssetClass.Animation,
            bodyAvailable: true,
            includeBitmapHeader: false);
    }

    private static void TogglePlay(PoseView view)
    {
        MethodInfo method = typeof(PoseView).GetMethod(
            "TogglePlay", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("TogglePlay not found.");
        method.Invoke(view, null);
    }

    private static void AdvanceFrame(PoseView view)
    {
        MethodInfo method = typeof(PoseView).GetMethod(
            "AdvanceFrame", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("AdvanceFrame not found.");
        method.Invoke(view, null);
    }

    private static void BindForPlayback(
        PoseView view, float duration = 1f, int frameCount = 30)
    {
        MethodInfo method = typeof(PoseView).GetMethod(
            "BindAnimation", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("BindAnimation not found.");
        AnimationClip clip = new(
            duration,
            (uint)frameCount,
            1,
            frameCount,
            Array.Empty<AnimationClipBone>(),
            0);
        Assert.True((bool)method.Invoke(view, [clip])!);
    }

    private static void AssertAnimatesAwayFromBind(PoseView view)
    {
        SkinDeformer deformer = Field<SkinDeformer>(view, "_deformer")
            ?? throw new InvalidOperationException("deformer was not set");
        MeshView meshView = Field<MeshView>(view, "_view");
        Vector3[] bind = deformer.Deform(null).Positions;
        Vector3[] shown = Field<Vector3[]>(meshView, "_points");
        Assert.NotEmpty(shown);
        Assert.Equal(bind.Length, shown.Length);
        Assert.False(
            shown.SequenceEqual(bind),
            "fixture did not animate away from the bind pose");
    }

    private static void AssertTechnicalFailureCleared(PoseView view, string expectedFile)
    {
        Assert.Null(Field<AnimationClipBinding?>(view, "_binding"));
        Assert.Equal("frame -", Field<Label>(view, "_frameLabel").Text);
        Assert.False(Field<Button>(view, "_animationPlay").Enabled);
        Assert.False(Field<bool>(view, "_animating"));
        Assert.Equal("Play", Field<Button>(view, "_animationPlay").Text);
        Assert.Contains(expectedFile, Field<Label>(view, "_status").Text);
        SkinDeformer deformer = Field<SkinDeformer>(view, "_deformer")
            ?? throw new InvalidOperationException("deformer was not set");
        MeshView meshView = Field<MeshView>(view, "_view");
        Assert.True(
            deformer.Deform(null).Positions.SequenceEqual(
                Field<Vector3[]>(meshView, "_points")),
            "mesh was not reset to the bind pose");
        Assert.False(Field<System.Windows.Forms.Timer>(view, "_timer").Enabled);
    }

    private static void RunUseAnimation(OwnerSynchronizationContext owner, PoseView view)
    {
        Task task = UseAnimation(view);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => task.IsCompleted,
            "animation load did not complete.");
        task.GetAwaiter().GetResult();
    }

    private static Task UseAnimation(PoseView view)
    {
        MethodInfo method = typeof(PoseView).GetMethod(
            "UseAnimationAsync", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("UseAnimationAsync not found.");
        return (Task)method.Invoke(view, null)!;
    }

    private static void SetField(object target, string name, object value)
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
