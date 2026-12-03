// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class AnimationLargeViewTests
{
    [Fact]
    public void LargeViewUsesDistinctNameDenominatorAndReportsTrackCounts()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using AnimationLargeView view = new();
        AnimationLargeState state = new(
            0x9999AAAABBBBCCCC,
            animation.Entry.ArchivePath,
            32,
            0x9D330C091490A041,
            0,
            false,
            2,
            3,
            4,
            1f,
            30,
            UniqueTrackNames: 2,
            DuplicateTracks: 1);

        view.ShowState(
            game.Profile,
            Array.Empty<AssetEntry>(),
            animation.Entry,
            animation.Entry,
            state);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !Field<bool>(view, "_loading"),
            "large animation view load did not complete.");

        string label = Field<Label>(view, "_candidate").Text;
        Assert.Contains("Bone names: 2/2", label, StringComparison.Ordinal);
        Assert.DoesNotContain("2/3", label, StringComparison.Ordinal);
        Assert.Contains("3 tracks", label, StringComparison.Ordinal);
        Assert.Contains("1 duplicate", label, StringComparison.Ordinal);
        Assert.Contains(
            "Rig fit not verified",
            Field<Label>(view, "_hint").Text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void LargeViewDoesNotPresentMissingDistinctCountsAsMatchedOverTotal()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using TemporaryAnimation animation = new();
        using AnimationLargeView view = new();
        AnimationLargeState state = new(
            0x9999AAAABBBBCCCC,
            animation.Entry.ArchivePath,
            32,
            0x9D330C091490A041,
            0,
            false,
            2,
            3,
            4,
            1f,
            30);

        view.ShowState(
            game.Profile,
            Array.Empty<AssetEntry>(),
            animation.Entry,
            animation.Entry,
            state);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !Field<bool>(view, "_loading"),
            "large animation view load did not complete.");

        string label = Field<Label>(view, "_candidate").Text;
        Assert.Contains("counts unavailable", label, StringComparison.Ordinal);
        Assert.DoesNotContain("2/3", label, StringComparison.Ordinal);
        Assert.Contains(
            "Rig fit not verified",
            Field<Label>(view, "_hint").Text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PlaybackSamplesDeclaredDurationOnDelayedTicks()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        (AssetEntry skin, AssetEntry mesh, ulong skeletonRoot) =
            PoseViewTests.CreatePoseFiles(game);
        using TemporaryAnimation animation =
            new(AnimationFixture.PackedValid(2f));
        long now = 0;
        using AnimationLargeView view = new(() => now);
        AnimationLargeState state = new(
            skin.NameHash,
            skin.ArchivePath,
            skin.Row.BodyOffset,
            skeletonRoot,
            0,
            false,
            0,
            0,
            1,
            2f,
            1,
            UniqueTrackNames: 0,
            DuplicateTracks: 0);

        view.ShowState(
            game.Profile,
            [skin, mesh],
            skin,
            animation.Entry,
            state);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => !Field<bool>(view, "_loading"),
            "large animation view load did not complete.");
        Assert.True(Field<Button>(view, "_play").Enabled);

        Invoke(view, "TogglePlay");
        now = 500;
        Invoke(view, "AdvancePlayback");
        PosePreview preview = Field<PosePreview>(view, "_preview");
        Assert.Equal(7, Field<int>(preview, "_frame"));

        now = 1000;
        Invoke(view, "AdvancePlayback");
        Assert.Equal(15, Field<int>(preview, "_frame"));

        now = 1990;
        Invoke(view, "AdvancePlayback");
        Assert.Equal(29, Field<int>(preview, "_frame"));

        now = 2000;
        Invoke(view, "AdvancePlayback");
        Assert.Equal(0, Field<int>(preview, "_frame"));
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
