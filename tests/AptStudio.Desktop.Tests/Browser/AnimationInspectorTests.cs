// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Animations;
using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class AnimationInspectorTests
{
    [Fact]
    public void PackedRotationModelRejectionShowsModelLimitationAndDisablesPlayback()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using AnimationInspector inspector = new();

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        string? message = PreviewMessage(inspector);
        Assert.Equal(
            "Packed rotation values are outside the current unit-sphere model. " +
            "Packed rotation playback is unsupported for the shipped encoding.",
            message);
        Assert.Contains(AnimationText.PackedRotationUnsupported, message);
        Assert.DoesNotContain("corrupt", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("damaged", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("invalid file", message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Field<Button>(inspector, "_play").Enabled);
        Assert.False(Field<TrackBar>(inspector, "_scrub").Enabled);
        Assert.False(Field<Button>(inspector, "_large").Enabled);
        Assert.False(Field<Button>(inspector, "_bind").Enabled);
        Assert.False(Field<ComboBox>(inspector, "_skin").Enabled);
        Label subtitle = Field<Label>(inspector, "_subtitle");
        Assert.Contains("1.000 s", subtitle.Text);
        Assert.Contains("30 keys", subtitle.Text);
        Assert.Contains("1 bones", subtitle.Text);
        Assert.Equal("0x123456789ABCDEF0", Field<Label>(inspector, "_hash").Text);
        Assert.Equal("No skin shares these bone names.", Field<Label>(inspector, "_candidate").Text);
        Assert.Equal("frame -", Field<Label>(inspector, "_frame").Text);
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void MalformedPackedClipShowsTechnicalMessageOnly()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation valid = new(AnimationFixture.PackedValid());
        using TemporaryAnimation animation =
            new(AnimationFixture.PackedExtentMismatch(1000, 0x1234));
        using AnimationInspector inspector = new();

        inspector.SetClip(valid.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.NotNull(Field<AnimationClip?>(inspector, "_clip"));

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        string? message = PreviewMessage(inspector);
        Assert.Equal(
            "animation 0x0000000000001234: packed stream of 1000 bits does not fit the body.",
            message);
        Assert.DoesNotContain(AnimationText.PackedRotationUnsupported, message);
        Assert.DoesNotContain("corrupt", message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Field<Button>(inspector, "_play").Enabled);
        Assert.False(Field<TrackBar>(inspector, "_scrub").Enabled);
        Assert.False(Field<Button>(inspector, "_large").Enabled);
        Assert.False(Field<Button>(inspector, "_bind").Enabled);
        Assert.False(Field<ComboBox>(inspector, "_skin").Enabled);
        Assert.Equal("No skin shares these bone names.", Field<Label>(inspector, "_candidate").Text);
        Assert.Equal("frame -", Field<Label>(inspector, "_frame").Text);
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void NoReadableRotationBlockShowsLayoutLimitationNotCorruption()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation =
            new(AnimationFixture.PackedNoReadableBlock());
        using AnimationInspector inspector = new();

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        string? message = PreviewMessage(inspector);
        Assert.Equal(
            "No rotation block in this clip is readable under the current packed layout. " +
            "Packed rotation playback is unsupported for the shipped encoding.",
            message);
        Assert.Contains(AnimationText.PackedRotationUnsupported, message);
        Assert.DoesNotContain("corrupt", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("damaged", message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Field<Button>(inspector, "_play").Enabled);
        Assert.False(Field<TrackBar>(inspector, "_scrub").Enabled);
        Assert.False(Field<Button>(inspector, "_large").Enabled);
        Assert.False(Field<Button>(inspector, "_bind").Enabled);
        Assert.False(Field<ComboBox>(inspector, "_skin").Enabled);
        Assert.Equal("No skin shares these bone names.", Field<Label>(inspector, "_candidate").Text);
        Assert.Equal("frame -", Field<Label>(inspector, "_frame").Text);
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void ValidFrameClipKeepsMetadataOnlyBehavior()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.Frames();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        int clipReads = 0;
        using AnimationInspector inspector = new(
            (_, _) => body,
            (_, _, _) =>
            {
                Interlocked.Increment(ref clipReads);
                return new AnimationClipReadResult(
                    AnimationClipReadKind.Decoded,
                    new AnimationClip(0.5f, 1, 1, 1, [], 0),
                    "");
            });

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Label subtitle = Field<Label>(inspector, "_subtitle");
        Assert.Contains("0.500 s", subtitle.Text);
        Assert.Contains("4 frame entries", subtitle.Text);
        Assert.Contains("2 track terminators", subtitle.Text);
        Assert.Equal(AnimationText.FrameClipPreviewUnsupported, PreviewMessage(inspector));
        Assert.Equal(AnimationText.FrameBoneNamesNotEvaluated, Field<Label>(inspector, "_candidate").Text);
        Assert.False(Field<Button>(inspector, "_play").Enabled);
        Assert.False(Field<TrackBar>(inspector, "_scrub").Enabled);
        Assert.False(Field<Button>(inspector, "_large").Enabled);
        Assert.False(Field<Button>(inspector, "_bind").Enabled);
        Assert.False(Field<ComboBox>(inspector, "_skin").Enabled);
        Assert.Equal(0, Volatile.Read(ref clipReads));
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        Assert.False(Field<bool>(inspector, "_loading"));
    }

    [Fact]
    public void ValidPackedClipDecodesOnceAndIsRetained()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AssetEntry entry = animation.Entry with
        {
            BodyArchivePath = animation.FilePath + ".missing",
        };
        AnimationBody body = fixture.CreateBody();
        AnimationClip expected = new(1f, 30, 1, 30, [], 0);
        int bodyReads = 0;
        int clipReads = 0;
        int testThread = Environment.CurrentManagedThreadId;
        int bodyThread = 0;
        int clipThread = 0;
        using AnimationInspector inspector = new(
            (_, _) =>
            {
                Volatile.Write(ref bodyThread, Environment.CurrentManagedThreadId);
                Interlocked.Increment(ref bodyReads);
                return body;
            },
            (_, _, _) =>
            {
                Volatile.Write(ref clipThread, Environment.CurrentManagedThreadId);
                Interlocked.Increment(ref clipReads);
                return new AnimationClipReadResult(
                    AnimationClipReadKind.Decoded, expected, "");
            });

        inspector.SetClip(entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.Equal(1, Volatile.Read(ref bodyReads));
        Assert.Equal(1, Volatile.Read(ref clipReads));
        Assert.NotEqual(testThread, Volatile.Read(ref bodyThread));
        Assert.NotEqual(testThread, Volatile.Read(ref clipThread));
        Assert.Same(expected, Field<AnimationClip?>(inspector, "_clip"));
        Assert.Equal("No skin shares this clip's bone names.", PreviewMessage(inspector));
        Assert.Equal("No skin shares these bone names.", Field<Label>(inspector, "_candidate").Text);
        Assert.False(Field<Button>(inspector, "_play").Enabled);
        Assert.False(Field<TrackBar>(inspector, "_scrub").Enabled);
        Assert.False(Field<Button>(inspector, "_large").Enabled);
        Assert.False(Field<Button>(inspector, "_bind").Enabled);
        Assert.False(Field<ComboBox>(inspector, "_skin").Enabled);
        Assert.False(Field<bool>(inspector, "_loading"));
    }

    [Fact]
    public void PlaybackSamplesDeclaredDurationOnDelayedTicks()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        AnimationFixture fixture = AnimationFixture.PackedValid(2f);
        using TemporaryAnimation animation = new(fixture);
        AnimationBody original = fixture.CreateBody();
        AnimationBody body = original with
        {
            Data = original.Data with
            {
                BoneTable = new AnimationTableDiscovery(
                    Found: true,
                    ScanExhausted: false,
                    CandidateCount: 2,
                    Ambiguous: true,
                    SelectedOffset: 16,
                    SelectedCount: 1),
            },
        };
        AnimationClip clip = new(2f, 30, 1, 30, [], 0);
        AnimationSkinCandidate candidate = new(
            skin.NameHash,
            Path.GetFileName(skin.ArchivePath),
            skin,
            skeletonRoot,
            0,
            0,
            0,
            0,
            1);
        long now = 0;
        using AnimationInspector inspector = new(
            (_, _) => body,
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.Decoded, clip, ""),
            (_, _, _, _) => Candidates(candidate),
            () => now);

        inspector.SetClip(animation.Entry, [mesh], game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.True(Field<Button>(inspector, "_play").Enabled);
        Assert.Contains(
            "bone table inferred, ambiguous",
            Field<Label>(inspector, "_subtitle").Text,
            StringComparison.Ordinal);

        Invoke(inspector, "TogglePlay");
        now = 500;
        Invoke(inspector, "AdvancePlayback");
        PosePreview preview = Field<PosePreview>(inspector, "_preview");
        Assert.Equal(7, Field<int>(preview, "_frame"));

        now = 1000;
        Invoke(inspector, "AdvancePlayback");
        Assert.Equal(15, Field<int>(preview, "_frame"));

        now = 1990;
        Invoke(inspector, "AdvancePlayback");
        Assert.Equal(29, Field<int>(preview, "_frame"));

        now = 2000;
        Invoke(inspector, "AdvancePlayback");
        Assert.Equal(0, Field<int>(preview, "_frame"));
    }

    [Fact]
    public void SupersededSelectionCancelsAndCannotPublish()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture firstFixture = AnimationFixture.PackedValid(2f);
        AnimationFixture secondFixture =
            AnimationFixture.Frames(0.5f, 0x2222222222222222);
        using TemporaryAnimation first = new(firstFixture);
        using TemporaryAnimation second = new(secondFixture);
        AnimationBody firstBody = firstFixture.CreateBody();
        AnimationBody secondBody = secondFixture.CreateBody();
        BlockingAnimationReader reader = new(
            index => index == 0 ? firstBody : secondBody,
            throwOnCancellation: false);
        using AnimationInspector inspector = new(reader.Read, AnimationClipReader.TryRead);

        inspector.SetClip(first.Entry, Array.Empty<AssetEntry>(), game.Profile);
        Assert.True(reader.WaitForCalls(1), "first body read did not start.");
        BlockingAnimationCall firstCall = reader.Call(0);
        Assert.False(firstCall.Token.IsCancellationRequested);

        inspector.SetClip(second.Entry, Array.Empty<AssetEntry>(), game.Profile);
        Assert.True(
            firstCall.Token.IsCancellationRequested,
            "the superseded selection did not cancel its worker token.");
        (int Active, int Waiting, int GateCount) workerState = default;
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    workerState = inspector.WorkerStateForTest;
                    return workerState.Active + workerState.Waiting >= 2;
                },
                TimeSpan.FromSeconds(10)),
            "the second body worker did not start.");
        Assert.Equal(1, workerState.Active);
        Assert.Equal(1, workerState.Waiting);
        Assert.Equal(0, workerState.GateCount);

        // The bounded worker starts the new read only after the canceled read leaves the gate.
        int posted = owner.Context.PostCount;
        firstCall.Release();
        Assert.True(reader.WaitForCalls(2), "second body read did not start.");
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "the superseded continuation was not posted.");

        // Pump the superseded continuation while the winner is still blocked. It must
        // not publish the first clip over the second selection's loading state.
        owner.Context.PumpAll();
        Assert.Equal("0x2222222222222222", Field<Label>(inspector, "_hash").Text);
        Assert.Contains("reading clip", Field<Label>(inspector, "_subtitle").Text);
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        Assert.True(Field<bool>(inspector, "_loading"));

        reader.Call(1).Release();
        PumpUntilLoaded(owner, inspector);

        Label subtitle = Field<Label>(inspector, "_subtitle");
        string publishedSubtitle = subtitle.Text;
        Assert.Contains("0.500 s", publishedSubtitle);
        Assert.Contains("frame entries", publishedSubtitle);
        Assert.DoesNotContain("30 keys", publishedSubtitle);
        Assert.Equal("0x2222222222222222", Field<Label>(inspector, "_hash").Text);
        Assert.Equal(AnimationText.FrameClipPreviewUnsupported, PreviewMessage(inspector));

        // The superseded continuation was posted before the winner and was pumped with it.
        Assert.Equal(publishedSubtitle, subtitle.Text);
        Assert.Equal(AnimationText.FrameClipPreviewUnsupported, PreviewMessage(inspector));
        Assert.False(Field<bool>(inspector, "_loading"));
    }

    [Fact]
    public void ShowEmptyCancelsInFlightLoad()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        BlockingAnimationReader reader = new(_ => body);
        using AnimationInspector inspector = new(reader.Read, AnimationClipReader.TryRead);

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        Assert.True(reader.WaitForCalls(1), "body read did not start.");
        BlockingAnimationCall call = reader.Call(0);
        Assert.False(call.Token.IsCancellationRequested);

        inspector.ShowEmpty();
        Assert.True(call.Token.IsCancellationRequested);

        int posted = owner.Context.PostCount;
        call.Release();
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "cancelled body read continuation was not posted.");
        owner.Context.PumpAll();

        Assert.Equal("Select an animation clip.", PreviewMessage(inspector));
        Assert.Equal("Select a clip.", Field<Label>(inspector, "_subtitle").Text);
        Assert.False(Field<bool>(inspector, "_loading"));
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void SuccessfulSameSelectionReusesLoadedClipOnce()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationClip expected = new(1f, 30, 1, 30, [], 0);
        int bodyReads = 0;
        int clipReads = 0;
        using AnimationInspector inspector = new(
            (_, _) =>
            {
                Interlocked.Increment(ref bodyReads);
                return body;
            },
            (_, _, _) =>
            {
                Interlocked.Increment(ref clipReads);
                return new AnimationClipReadResult(
                    AnimationClipReadKind.Decoded, expected, "");
            });

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.Equal(1, Volatile.Read(ref bodyReads));
        Assert.Equal(1, Volatile.Read(ref clipReads));
        Assert.Same(expected, Field<AnimationClip?>(inspector, "_clip"));

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.Equal(1, Volatile.Read(ref bodyReads));
        Assert.Equal(1, Volatile.Read(ref clipReads));
        Assert.Same(expected, Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void CaseOnlyArchiveOrBodyPathStartsANewLoad()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationClip expected = new(1f, 30, 1, 30, [], 0);
        AnimationSkinCandidate candidate = Candidate(animation);
        int bodyReads = 0;
        using AnimationInspector inspector = new(
            (_, _) =>
            {
                Interlocked.Increment(ref bodyReads);
                return body;
            },
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.Decoded, expected, ""),
            (_, _, _, _) => Candidates(candidate));

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.Equal(1, Volatile.Read(ref bodyReads));
        Assert.NotEmpty(
            Field<IReadOnlyList<AnimationSkinCandidate>>(inspector, "_candidates"));

        // Same identity must reuse the loaded clip even with candidates present.
        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.Equal(1, Volatile.Read(ref bodyReads));

        AssetEntry caseVariant = animation.Entry with
        {
            ArchivePath = SwapCase(animation.Entry.ArchivePath),
            BodyArchivePath = SwapCase(animation.Entry.BodyArchivePath),
        };
        inspector.SetClip(caseVariant, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.Equal(2, Volatile.Read(ref bodyReads));
        Assert.Same(expected, Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void NewSelectionClearsStaleCandidatesBeforeBodyRead()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture firstFixture =
            AnimationFixture.PackedValid(1f, 0x1111111111111111);
        AnimationFixture secondFixture =
            AnimationFixture.Frames(0.5f, 0x2222222222222222);
        using TemporaryAnimation first = new(firstFixture);
        using TemporaryAnimation second = new(secondFixture);
        AnimationBody firstBody = firstFixture.CreateBody();
        AnimationBody secondBody = secondFixture.CreateBody();
        BlockingAnimationReader reader = new(
            index => index == 0 ? firstBody : secondBody);
        AnimationSkinCandidate candidate = Candidate(first);
        using AnimationInspector inspector = new(
            reader.Read,
            AnimationClipReader.TryRead,
            (_, _, _, _) => Candidates(candidate));

        inspector.SetClip(first.Entry, Array.Empty<AssetEntry>(), game.Profile);
        Assert.True(reader.WaitForCalls(1), "first body read did not start.");
        reader.Call(0).Release();
        PumpUntilLoaded(owner, inspector);
        Assert.NotEmpty(
            Field<IReadOnlyList<AnimationSkinCandidate>>(inspector, "_candidates"));
        Assert.NotEmpty(Field<ComboBox>(inspector, "_skin").Items);

        inspector.SetClip(second.Entry, Array.Empty<AssetEntry>(), game.Profile);
        Assert.True(reader.WaitForCalls(2), "second body read did not start.");

        Assert.Empty(Field<IReadOnlyList<AnimationSkinCandidate>>(inspector, "_candidates"));
        Assert.Empty(Field<ComboBox>(inspector, "_skin").Items);
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        Assert.False(Field<Button>(inspector, "_play").Enabled);
        Assert.False(Field<TrackBar>(inspector, "_scrub").Enabled);
        Assert.False(Field<ComboBox>(inspector, "_skin").Enabled);
        Assert.True(Field<bool>(inspector, "_loading"));
        Assert.Equal("Loading animation...", PreviewMessage(inspector));
        Assert.Equal("frame -", Field<Label>(inspector, "_frame").Text);

        reader.Call(1).Release();
        PumpUntilLoaded(owner, inspector);
    }

    [Fact]
    public void BodyFailureRetryWithStaleCandidatesReadsAgain()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture firstFixture =
            AnimationFixture.PackedValid(1f, 0x1111111111111111);
        AnimationFixture secondFixture =
            AnimationFixture.PackedValid(1f, 0x2222222222222222);
        using TemporaryAnimation first = new(firstFixture);
        using TemporaryAnimation second = new(secondFixture);
        AnimationBody firstBody = firstFixture.CreateBody();
        AnimationBody secondBody = secondFixture.CreateBody();
        AnimationClip clip = new(1f, 30, 1, 30, [], 0);
        AnimationSkinCandidate candidate = Candidate(first);
        int secondReads = 0;
        using AnimationInspector inspector = new(
            (entry, _) =>
            {
                if (entry.NameHash == second.Entry.NameHash
                    && Interlocked.Increment(ref secondReads) == 1)
                {
                    throw new InvalidDataException("second body is missing");
                }

                return entry.NameHash == first.Entry.NameHash ? firstBody : secondBody;
            },
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.Decoded, clip, ""),
            (_, _, _, _) => Candidates(candidate));

        inspector.SetClip(first.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.NotEmpty(
            Field<IReadOnlyList<AnimationSkinCandidate>>(inspector, "_candidates"));

        inspector.SetClip(second.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        Assert.Equal(1, Volatile.Read(ref secondReads));
        Assert.Contains("second body is missing", PreviewMessage(inspector));

        inspector.SetClip(second.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.Equal(2, Volatile.Read(ref secondReads));
        Assert.Same(clip, Field<AnimationClip?>(inspector, "_clip"));
        Assert.Contains("Bone names:", Field<Label>(inspector, "_candidate").Text);
    }

    [Fact]
    public void ClipFailureRetryRecomputesBodyCandidatesAndClip()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationClip clip = new(1f, 30, 1, 30, [], 0);
        AnimationSkinCandidate candidate = Candidate(animation);
        int bodyReads = 0;
        int candidateLoads = 0;
        int clipReads = 0;
        using AnimationInspector inspector = new(
            (_, _) =>
            {
                Interlocked.Increment(ref bodyReads);
                return body;
            },
            (_, _, _) =>
            {
                if (Interlocked.Increment(ref clipReads) == 1)
                {
                    return new AnimationClipReadResult(
                        AnimationClipReadKind.MalformedData,
                        null,
                        "clip read failed");
                }

                return new AnimationClipReadResult(
                    AnimationClipReadKind.Decoded, clip, "");
            },
            (_, _, _, _) =>
            {
                Interlocked.Increment(ref candidateLoads);
                return Candidates(candidate);
            });

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        Assert.NotEmpty(
            Field<IReadOnlyList<AnimationSkinCandidate>>(inspector, "_candidates"));
        Assert.Equal("clip read failed", PreviewMessage(inspector));

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.Equal(2, Volatile.Read(ref bodyReads));
        Assert.Equal(2, Volatile.Read(ref candidateLoads));
        Assert.Equal(2, Volatile.Read(ref clipReads));
        Assert.Same(clip, Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void CandidatePresentPathReadsBodyOnceAndClipOnce()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationClip clip = new(1f, 30, 1, 30, [], 0);
        AnimationSkinCandidate candidate = Candidate(animation);
        int bodyReads = 0;
        int candidateLoads = 0;
        int clipReads = 0;
        using AnimationInspector inspector = new(
            (_, _) =>
            {
                Interlocked.Increment(ref bodyReads);
                return body;
            },
            (_, _, _) =>
            {
                Interlocked.Increment(ref clipReads);
                return new AnimationClipReadResult(
                    AnimationClipReadKind.Decoded, clip, "");
            },
            (_, _, _, _) =>
            {
                Interlocked.Increment(ref candidateLoads);
                return Candidates(candidate);
            });

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.Equal(1, Volatile.Read(ref bodyReads));
        Assert.Equal(1, Volatile.Read(ref candidateLoads));
        Assert.Equal(1, Volatile.Read(ref clipReads));
        Assert.Single(Field<ComboBox>(inspector, "_skin").Items);
        Assert.Same(clip, Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void DisposedSessionFailsAcquisitionWithoutReads()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile,
            GameSessionTestData.Catalog(Array.Empty<AssetEntry>()));
        session.Dispose();
        int reads = 0;
        using AnimationInspector inspector = new(
            (_, _) =>
            {
                Interlocked.Increment(ref reads);
                throw new InvalidOperationException("body read should not start");
            },
            (_, _, _) =>
            {
                Interlocked.Increment(ref reads);
                throw new InvalidOperationException("clip read should not start");
            },
            (_, _, _, _) =>
            {
                Interlocked.Increment(ref reads);
                throw new InvalidOperationException("candidate scan should not start");
            });

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile, session);

        Assert.Equal(0, Volatile.Read(ref reads));
        Assert.False(Field<bool>(inspector, "_loading"));
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        Assert.Empty(Field<IReadOnlyList<AnimationSkinCandidate>>(inspector, "_candidates"));
        Assert.Equal("The game session is closed.", PreviewMessage(inspector));
    }

    [Fact]
    public void SessionDisposeDuringBlockedReadCancelsWithoutPublishing()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile,
            GameSessionTestData.Catalog(Array.Empty<AssetEntry>()));
        BlockingAnimationReader reader = new(_ => body);
        using AnimationInspector inspector = new(
            reader.Read,
            AnimationClipReader.TryRead);

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile, session);
        Assert.True(reader.WaitForCalls(1), "body read did not start.");
        BlockingAnimationCall call = reader.Call(0);
        Assert.False(call.Token.IsCancellationRequested);

        session.Dispose();
        Assert.True(call.Token.IsCancellationRequested);
        _ = session.Token.WaitHandle;

        call.Release();
        PumpUntilLoaded(owner, inspector);

        Assert.False(Field<bool>(inspector, "_loading"));
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        Assert.Empty(Field<IReadOnlyList<AnimationSkinCandidate>>(inspector, "_candidates"));
        Assert.Empty(Field<ComboBox>(inspector, "_skin").Items);
        Assert.Equal("Loading animation...", PreviewMessage(inspector));
        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
    }

    [Fact]
    public void DifferentSessionWithSameIdentityStartsANewLoad()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationClip clip = new(1f, 30, 1, 30, [], 0);
        AnimationSkinCandidate candidate = Candidate(animation);
        using GameSession firstSession = GameSessionTestData.CreateSession(
            game.Profile,
            GameSessionTestData.Catalog(Array.Empty<AssetEntry>()));
        using GameSession secondSession = GameSessionTestData.CreateSession(
            game.Profile,
            GameSessionTestData.Catalog(Array.Empty<AssetEntry>()));
        int bodyReads = 0;
        int clipReads = 0;
        using AnimationInspector inspector = new(
            (_, _) =>
            {
                Interlocked.Increment(ref bodyReads);
                return body;
            },
            (_, _, _) =>
            {
                Interlocked.Increment(ref clipReads);
                return new AnimationClipReadResult(
                    AnimationClipReadKind.Decoded, clip, "");
            },
            (_, _, _, _) => Candidates(candidate));

        inspector.SetClip(
            animation.Entry, Array.Empty<AssetEntry>(), game.Profile, firstSession);
        PumpUntilLoaded(owner, inspector);
        Assert.Equal(1, Volatile.Read(ref bodyReads));
        Assert.Same(clip, Field<AnimationClip?>(inspector, "_clip"));

        inspector.SetClip(
            animation.Entry, Array.Empty<AssetEntry>(), game.Profile, secondSession);
        PumpUntilLoaded(owner, inspector);

        Assert.Equal(2, Volatile.Read(ref bodyReads));
        Assert.Equal(2, Volatile.Read(ref clipReads));
        Assert.Same(clip, Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void RevisionChangeStartsANewLoad()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationClip expected = new(1f, 30, 1, 30, [], 0);
        AnimationSkinCandidate candidate = Candidate(animation);
        int bodyReads = 0;
        using AnimationInspector inspector = new(
            (_, _) =>
            {
                Interlocked.Increment(ref bodyReads);
                return body;
            },
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.Decoded, expected, ""),
            (_, _, _, _) => Candidates(candidate));

        AssetEntry first = animation.Entry with
        {
            Revision = new SourceRevision(1, DateTime.UtcNow),
        };
        AssetEntry second = first with
        {
            Revision = new SourceRevision(2, DateTime.UtcNow),
        };

        inspector.SetClip(first, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.Equal(1, Volatile.Read(ref bodyReads));
        Assert.NotEmpty(
            Field<IReadOnlyList<AnimationSkinCandidate>>(inspector, "_candidates"));

        // Same identity must reuse the loaded clip even with candidates present.
        inspector.SetClip(first, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.Equal(1, Volatile.Read(ref bodyReads));

        inspector.SetClip(second, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.Equal(2, Volatile.Read(ref bodyReads));
        Assert.Same(expected, Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void DifferentProfileInstanceWithSameRootStartsANewLoad()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationClip expected = new(1f, 30, 1, 30, [], 0);
        AnimationSkinCandidate candidate = Candidate(animation);
        int bodyReads = 0;
        using AnimationInspector inspector = new(
            (_, _) =>
            {
                Interlocked.Increment(ref bodyReads);
                return body;
            },
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.Decoded, expected, ""),
            (_, _, _, _) => Candidates(candidate));

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.Equal(1, Volatile.Read(ref bodyReads));

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);
        Assert.Equal(1, Volatile.Read(ref bodyReads));

        Assert.True(
            GameProfile.TryDetect(game.Root, out GameProfile? clone, out string? error),
            error);
        Assert.NotNull(clone);
        Assert.NotSame(game.Profile, clone);
        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), clone);
        PumpUntilLoaded(owner, inspector);

        Assert.Equal(2, Volatile.Read(ref bodyReads));
        Assert.Same(expected, Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void CandidateUsesDistinctNameDenominatorAndReportsTrackCounts()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationClip clip = new(1f, 30, 1, 30, [], 0);
        AnimationSkinCandidate candidate = Candidate(
            animation, matched: 2, unique: 2, total: 3, bones: 4);
        using AnimationInspector inspector = new(
            (_, _) => body,
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.Decoded, clip, ""),
            (_, _, _, _) => Candidates(candidate));

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        string label = Field<Label>(inspector, "_candidate").Text;
        Assert.Contains("Bone names: 2/2", label, StringComparison.Ordinal);
        Assert.DoesNotContain("2/3", label, StringComparison.Ordinal);
        Assert.Contains("3 tracks", label, StringComparison.Ordinal);
        Assert.Contains("1 duplicate", label, StringComparison.Ordinal);
        Assert.Contains(
            "Rig fit not verified",
            Field<Label>(inspector, "_hint").Text,
            StringComparison.Ordinal);

        ComboBox skin = Field<ComboBox>(inspector, "_skin");
        string item = Assert.IsType<string>(Assert.Single(skin.Items.Cast<object>()));
        Assert.Contains("2/2 names", item, StringComparison.Ordinal);
        Assert.DoesNotContain("2/3", item, StringComparison.Ordinal);
        Assert.Contains("3 tracks", item, StringComparison.Ordinal);
        Assert.Contains("1 duplicate", item, StringComparison.Ordinal);
    }

    [Fact]
    public void InferredAmbiguousDiscoveryIsVisibleInTheSubtitle()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody original = fixture.CreateBody();
        AnimationBody body = original with
        {
            Data = original.Data with
            {
                BoneTable = new AnimationTableDiscovery(
                    Found: true,
                    ScanExhausted: false,
                    CandidateCount: 2,
                    Ambiguous: true,
                    SelectedOffset: 16,
                    SelectedCount: 1),
            },
        };
        using AnimationInspector inspector = new(
            (_, _) => body,
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.Decoded,
                new AnimationClip(1f, 30, 1, 30, [], 0),
                ""),
            (_, _, _, _) => Candidates());

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        string subtitle = Field<Label>(inspector, "_subtitle").Text;
        Assert.Contains("bone table inferred, ambiguous", subtitle, StringComparison.Ordinal);
        Assert.Contains("0x10", subtitle, StringComparison.Ordinal);
        Assert.Contains("2 candidates", subtitle, StringComparison.Ordinal);
    }

    [Fact]
    public void PartialCandidateResultKeepsValidCandidateAndShowsDiagnostic()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationSkinCandidate candidate = Candidate(animation);
        AnimationSkinCandidateResult result = new(
            [candidate],
            [
                new AnimationCandidateDiagnostic(
                    AnimationCandidateDiagnosticKind.SkeletonReadFailure,
                    "bad-skeleton.DPC",
                    0,
                    "bad-skeleton.DPC: expected test decode failure"),
            ],
            IsComplete: false);
        using AnimationInspector inspector = new(
            (_, _) => body,
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.Decoded,
                new AnimationClip(1f, 30, 1, 30, [], 0),
                ""),
            (_, _, _, _) => result);

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        string label = Field<Label>(inspector, "_candidate").Text;
        Assert.Contains("partial scan", label, StringComparison.Ordinal);
        Assert.Contains(
            "expected test decode failure",
            Field<Label>(inspector, "_hint").Text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AmbiguousCandidateResultDoesNotClaimAnExhaustiveNoMatch()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationSkinCandidateResult result = new(
            Array.Empty<AnimationSkinCandidate>(),
            [
                new AnimationCandidateDiagnostic(
                    AnimationCandidateDiagnosticKind.SkeletonAmbiguous,
                    null,
                    null,
                    "skeleton 0x1 has two decodable occurrences."),
            ],
            IsComplete: false);
        using AnimationInspector inspector = new(
            (_, _) => body,
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.Decoded,
                new AnimationClip(1f, 30, 1, 30, [], 0),
                ""),
            (_, _, _, _) => result);

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        string? message = PreviewMessage(inspector);
        Assert.Contains("ambiguous", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "No skin shares this clip's bone names.",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "ambiguous",
            Field<Label>(inspector, "_candidate").Text,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClipFailureCandidateLabelUsesDistinctNameDenominatorAndTrackCounts()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        AnimationSkinCandidate candidate = Candidate(
            animation, matched: 2, unique: 2, total: 3, bones: 4);
        using AnimationInspector inspector = new(
            (_, _) => body,
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.MalformedData, null, "clip read failed"),
            (_, _, _, _) => Candidates(candidate));

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        string label = Field<Label>(inspector, "_candidate").Text;
        Assert.Contains("Bone names: 2/2", label, StringComparison.Ordinal);
        Assert.DoesNotContain("2/3", label, StringComparison.Ordinal);
        Assert.Contains("3 tracks", label, StringComparison.Ordinal);
        Assert.Contains("1 duplicate", label, StringComparison.Ordinal);
        Assert.Contains("skin 0x9999AAAABBBBCCCC", label, StringComparison.Ordinal);
    }

    [Fact]
    public void BodyErrorKeepsTheExistingTechnicalMessage()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using AnimationInspector inspector = new();
        AssetEntry missing = animation.Entry with { BodyError = "body is missing" };

        inspector.SetClip(missing, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        string? message = PreviewMessage(inspector);
        Assert.NotEqual(
            "Packed rotation playback is unsupported for the shipped encoding.",
            message);
        Assert.Contains("body is missing", message);
    }

    [Fact]
    public void ClipReadReceivesTheAsyncOperationToken()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        CancellationToken observed = default;
        using AnimationInspector inspector = new(
            (_, _) => body,
            (data, bodyBytes, token) =>
            {
                observed = token;
                return AnimationClipReader.TryRead(data, bodyBytes, token);
            });

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        Assert.NotEqual(default, observed);
        Assert.False(observed.IsCancellationRequested);
        Assert.NotNull(Field<AnimationClip?>(inspector, "_clip"));
    }

    [Fact]
    public void BudgetExceededIsReportedAsBudgetNotUnsupported()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        const string detail =
            "animation 0x123456789ABCDEF0: decoded rotation budget exceeded: " +
            "projected 1048577 rotations / 16777232 bytes exceeds 1048576 rotations / 16777216 bytes.";
        using AnimationInspector inspector = new(
            (_, _) => body,
            (_, _, _) => new AnimationClipReadResult(
                AnimationClipReadKind.DecodedBudgetExceeded, null, detail));

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
        PumpUntilLoaded(owner, inspector);

        string? message = PreviewMessage(inspector);
        Assert.Equal($"{AnimationText.PackedRotationBudgetExceeded} {detail}", message);
        Assert.Contains("budget exceeded", message, StringComparison.Ordinal);
        Assert.DoesNotContain(AnimationText.PackedRotationUnsupported, message);
        Assert.DoesNotContain("unit sphere", message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        Assert.False(Field<Button>(inspector, "_play").Enabled);
    }

    [Fact]
    public void TwentySelectionsKeepOneBodyReadAndTheNewestWins()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        int active = 0;
        int peak = 0;
        using AnimationInspector inspector = new(
            (_, token) =>
            {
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
                token.ThrowIfCancellationRequested();
                return body;
            },
            AnimationClipReader.TryRead);

        try
        {
            inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the first body read did not start.");
            Assert.Equal(1, Volatile.Read(ref active));

            for (int index = 1; index < 20; index++)
            {
                inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile);
            }

            release.Set();
            PumpUntilLoaded(owner, inspector);
        }
        finally
        {
            release.Set();
            owner.Context.PumpAll();
        }

        Assert.Equal(1, Volatile.Read(ref peak));
        Assert.Equal("0x123456789ABCDEF0", Field<Label>(inspector, "_hash").Text);
        Assert.NotNull(Field<AnimationClip?>(inspector, "_clip"));
        Assert.False(Field<bool>(inspector, "_loading"));
    }

    [Fact]
    public async Task SessionDisposalDuringCommitDrainSuppressesPublication()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        AnimationFixture fixture = AnimationFixture.PackedValid();
        using TemporaryAnimation animation = new(fixture);
        AnimationBody body = fixture.CreateBody();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        Assert.True(session.TryBeginCommit(out GameSessionCommit? acquired));
        using GameSessionCommit commit = acquired
            ?? throw new InvalidOperationException("commit permit was not acquired");
        BlockingAnimationReader reader = new(_ => body);
        using AnimationInspector inspector = new(reader.Read, AnimationClipReader.TryRead);

        inspector.SetClip(animation.Entry, Array.Empty<AssetEntry>(), game.Profile, session);
        Assert.True(reader.WaitForCalls(1), "the body read did not start.");
        BlockingAnimationCall call = reader.Call(0);
        Assert.False(call.Token.IsCancellationRequested);

        Task dispose = Task.Run(session.Dispose);
        Assert.True(
            SpinWait.SpinUntil(() => session.IsDisposed, TimeSpan.FromSeconds(10)),
            "session disposal did not publish its disposed state");
        Assert.False(dispose.IsCompleted, "dispose returned while the commit permit was held");
        // Dispose has not canceled the lifetime yet; only the live-session predicate can
        // suppress publication in this window.
        Assert.False(call.Token.IsCancellationRequested);

        try
        {
            call.Release();
            PumpUntilLoaded(owner, inspector);
        }
        finally
        {
            call.Release();
        }

        Assert.Null(Field<AnimationClip?>(inspector, "_clip"));
        Assert.False(Field<bool>(inspector, "_loading"));
        commit.Dispose();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => dispose.IsCompleted,
            "session dispose did not complete");
        await dispose;
    }

    private static void PumpUntilLoaded(
        OwnerSynchronizationContext owner,
        AnimationInspector inspector) =>
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !Field<bool>(inspector, "_loading"),
            "animation load did not complete.");

    private static string? PreviewMessage(AnimationInspector inspector)
    {
        PosePreview preview = Field<PosePreview>(inspector, "_preview");
        MeshView view = Field<MeshView>(preview, "_view");
        return Field<string?>(view, "_message");
    }

    private static string SwapCase(string value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (char.IsLetter(character))
            {
                char replacement = char.IsUpper(character)
                    ? char.ToLowerInvariant(character)
                    : char.ToUpperInvariant(character);
                return value[..index] + replacement + value[(index + 1)..];
            }
        }

        throw new InvalidOperationException($"path has no letter to case-swap: {value}");
    }

    private static AnimationSkinCandidateResult Candidates(
        params AnimationSkinCandidate[] candidates) =>
        new(candidates, Array.Empty<AnimationCandidateDiagnostic>(), IsComplete: true);

    private static AnimationSkinCandidate Candidate(
        TemporaryAnimation animation,
        int matched = 2,
        int unique = 2,
        int total = 3,
        int bones = 4)
    {
        AssetEntry skin = GameSessionTestData.Entry(
            animation.FilePath,
            0x9999AAAABBBBCCCC,
            32,
            AssetClass.Skin,
            bodyAvailable: true,
            includeBitmapHeader: false);
        return new AnimationSkinCandidate(
            skin.NameHash,
            Path.GetFileName(skin.ArchivePath),
            skin,
            0,
            matched,
            unique,
            total,
            total - unique,
            bones);
    }

    private static void Invoke(object target, string name)
    {
        MethodInfo method = target.GetType().GetMethod(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        method.Invoke(target, null);
    }

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        return (T)info.GetValue(target)!;
    }
}
