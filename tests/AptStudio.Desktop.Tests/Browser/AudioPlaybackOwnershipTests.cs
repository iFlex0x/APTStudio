// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Reflection;
using AptStudio.Core.Audio;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class AudioPlaybackOwnershipTests
{
    [Fact]
    public void PendingPlaybackRejectsChangedSelectionOrView()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AudioEntry first = Entry(1);
        AudioEntry second = Entry(2);
        SetNavigation(form, BrowserView.Audio, first);
        CancellationScope scope = new();
        CancellationScope other = new();
        SetField(form, "_audioGeneration", 3);
        SetField(form, "_audioPlaybackVersion", 4);
        SetField(form, "_audioPlaybackCancel", scope);
        try
        {
            string firstKey = BrowserKeys.Audio(first);
            Assert.True(form.IsCurrentAudioPlayback(firstKey, 3, 4, scope));

            SetNavigation(form, BrowserView.Audio, second);
            Assert.False(form.IsCurrentAudioPlayback(firstKey, 3, 4, scope));

            string secondKey = BrowserKeys.Audio(second);
            SetNavigation(form, BrowserView.Textures, second);
            Assert.False(form.IsCurrentAudioPlayback(secondKey, 3, 4, scope));

            SetNavigation(form, BrowserView.Audio, first);
            Assert.False(form.IsCurrentAudioPlayback(firstKey, 2, 4, scope));
            Assert.False(form.IsCurrentAudioPlayback(firstKey, 3, 3, scope));
            Assert.False(form.IsCurrentAudioPlayback(firstKey, 3, 4, other));
        }
        finally
        {
            SetField<CancellationScope?>(form, "_audioPlaybackCancel", null);
            scope.Release();
            other.Release();
        }
    }

    [Fact]
    public void AudioRowsResetCancelsAndInvalidatesPendingPlayback()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AudioEntry entry = Entry(1);
        SetNavigation(form, BrowserView.Audio, entry);
        CancellationScope scope = new();
        SetField(form, "_audioPlaybackCancel", scope);
        SetField(form, "_audioPlaybackVersion", 7);
        try
        {
            ApplyAudioRows(form, Array.Empty<AssetRow>());

            Assert.True(scope.Token.IsCancellationRequested);
            Assert.True(Field<int>(form, "_audioPlaybackVersion") > 7);
        }
        finally
        {
            SetField<CancellationScope?>(form, "_audioPlaybackCancel", null);
            scope.Release();
        }
    }

    [Fact]
    public void LeavingAudioViewCancelsAndInvalidatesPendingPlayback()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AudioEntry entry = Entry(1);
        SetNavigation(form, BrowserView.Audio, entry);
        CancellationScope scope = new();
        SetField(form, "_audioPlaybackCancel", scope);
        SetField(form, "_audioPlaybackVersion", 11);
        try
        {
            SetNavigation(form, BrowserView.Textures, entry);
            RenderState(form);

            Assert.True(scope.Token.IsCancellationRequested);
            Assert.True(Field<int>(form, "_audioPlaybackVersion") > 11);
        }
        finally
        {
            SetField<CancellationScope?>(form, "_audioPlaybackCancel", null);
            scope.Release();
        }
    }

    private static void SetNavigation(
        BrowserForm form,
        BrowserView view,
        AudioEntry audio)
    {
        BrowserState state = new(
            view,
            "",
            "",
            TextureFilter.All,
            null,
            0,
            0,
            ChannelView.Rgb,
            true,
            1f,
            PointF.Empty,
            null,
            0,
            null,
            null,
            Audio: audio);
        SetField(form, "_navigation", new BrowserNavigation(state));
    }

    private static void ApplyAudioRows(BrowserForm form, IReadOnlyList<AssetRow> rows)
    {
        MethodInfo apply = typeof(BrowserForm).GetMethod(
            "ApplyAudioRows", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("ApplyAudioRows not found.");
        apply.Invoke(form, [rows]);
    }

    private static void RenderState(BrowserForm form)
    {
        MethodInfo render = typeof(BrowserForm).GetMethod(
            "RenderState", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("RenderState not found.");
        render.Invoke(form, null);
    }

    private static AudioEntry Entry(uint id) =>
        new(
            "test.pck",
            "TEST.PC.PCK",
            1,
            id,
            0,
            128,
            0,
            "en",
            new WemInfo(0xFFFF, 1, 44100, 0, null),
            null);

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
