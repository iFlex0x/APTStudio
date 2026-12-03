// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Textures;
using AptStudio.Desktop;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class ThumbnailWiringTests
{
    [Fact]
    public void VisibleRowsFeedTheTextureCacheAndSelectionDoesNotReRequest()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AssetList list = Field<AssetList>(form, "_textureList");
        Field(typeof(BrowserForm), "_navigation").SetValue(
            form,
            new BrowserNavigation(new BrowserState(
                BrowserView.Textures,
                "",
                "",
                TextureFilter.All,
                Texture: null,
                ListIndex: 0,
                Mip: 0,
                Channel: ChannelView.Rgb,
                Fit: true,
                Zoom: 1f,
                Pan: PointF.Empty,
                Material: null,
                MaterialSlot: 0,
                LinkedTexture: null,
                Animation: null)));
        Invoke(form, "SetListMode", BrowserView.Textures);
        list.Size = new Size(500, 60);

        AssetEntry[] entries =
        [
            TextureAsset("wiring-0.dpc", 0x100),
            TextureAsset("wiring-1.dpc", 0x101),
            TextureAsset("wiring-2.dpc", 0x102),
            TextureAsset("wiring-3.dpc", 0x103),
        ];
        AssetRow[] rows = entries
            .Select((entry, index) => new AssetRow(
                $"row-{index}", [$"row-{index}"], entry))
            .ToArray();
        Invoke(form, "SetListRows", rows, null, null);

        ThumbnailCache original = Field<ThumbnailCache>(form, "_thumbnailCache");
        BlockingDecode decode = new();
        ThumbnailCache replacement = new(decode.Decode);
        Field(typeof(BrowserForm), "_thumbnailCache").SetValue(form, replacement);
        original.Dispose();
        int raised = 0;
        list.VisibleRowsChanged += _ => raised++;
        try
        {
            Paint(list);
            Assert.True(
                ThumbnailTestSupport.WaitForStart(decode.Started, TimeSpan.FromSeconds(10)),
                "visible texture decode did not start");
            Assert.Equal(1, raised);
            Assert.Equal(1, decode.Calls);
            Assert.Equal(
                1,
                replacement.PendingCountForTest);

            IReadOnlyList<TextureEntry> visible = replacement.VisibleSourcesForTest;
            Assert.Single(visible);
            Assert.Equal("wiring-1.dpc", visible[0].ArchivePath);

            list.SelectedIndex = 0;
            Paint(list);

            Assert.Equal(1, raised);
            Assert.Equal(1, decode.Calls);
            Assert.Equal(
                1,
                replacement.PendingCountForTest);
            Assert.Single(replacement.VisibleSourcesForTest);
            Assert.Equal("wiring-1.dpc", visible[0].ArchivePath);
        }
        finally
        {
            decode.Release();
        }
    }

    [Fact]
    public void ThumbnailFaultStatusRestoresThePreviousMessageAndColor()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Label status = Field<Label>(form, "_status");
        status.Text = "Ready";
        status.ForeColor = BrowserVisual.Faint;
        int ownerThread = Environment.CurrentManagedThreadId;
        int faultThread = 0;
        int recoveredThread = 0;
        (ThumbnailCache texture, _) = ReplaceThumbnailCaches(form);
        texture.Faulted += (_, _) => faultThread = Environment.CurrentManagedThreadId;
        texture.Recovered += (_, _) => recoveredThread = Environment.CurrentManagedThreadId;

        texture.SetVisible([Texture("status-fault.dpc", 1)]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => status.Text == "Texture thumbnails stopped after an unexpected error.",
            "texture fault status was not shown");
        Assert.Equal(ownerThread, faultThread);
        Assert.Equal(Theme.Error, status.ForeColor);
        Assert.True(
            SpinWait.SpinUntil(
                () => texture.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted texture worker did not exit");

        Assert.True(texture.TryRecover());
        owner.Context.PumpAll();

        Assert.Equal(ownerThread, recoveredThread);
        Assert.Equal("Ready", status.Text);
        Assert.Equal(BrowserVisual.Faint, status.ForeColor);
    }

    [Fact]
    public void NewerStatusMessageSurvivesThumbnailRecovery()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Label status = Field<Label>(form, "_status");
        status.Text = "Ready";
        status.ForeColor = BrowserVisual.Faint;
        (ThumbnailCache texture, _) = ReplaceThumbnailCaches(form);

        texture.SetVisible([Texture("status-newer.dpc", 1)]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => status.Text == "Texture thumbnails stopped after an unexpected error.",
            "texture fault status was not shown");
        Assert.True(
            SpinWait.SpinUntil(
                () => texture.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted texture worker did not exit");

        status.Text = "Exporting selected texture";
        Assert.True(texture.TryRecover());
        owner.Context.PumpAll();

        Assert.Equal("Exporting selected texture", status.Text);
        Assert.NotEqual(Theme.Error, status.ForeColor);
        Assert.Equal(BrowserVisual.Faint, status.ForeColor);
    }

    [Fact]
    public void TwoFaultOrderingNeverLeavesStaleTextOrRed()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Label status = Field<Label>(form, "_status");
        status.Text = "Ready";
        status.ForeColor = BrowserVisual.Faint;
        (ThumbnailCache texture, ModelThumbnailCache model) = ReplaceThumbnailCaches(form);

        texture.SetVisible([Texture("status-order-texture.dpc", 1)]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => status.Text == "Texture thumbnails stopped after an unexpected error.",
            "texture fault status was not shown");
        Assert.Equal(Theme.Error, status.ForeColor);

        status.Text = "Searching textures...";
        Assert.Equal(Theme.Error, status.ForeColor);

        model.SetCatalog(new Dictionary<ulong, AssetEntry>());
        model.SetVisible([ModelEntry(0x250)], ThumbnailKind.Skin);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => status.Text == "Model thumbnails stopped after an unexpected error.",
            "model fault did not replace the texture fault status");
        Assert.Equal(Theme.Error, status.ForeColor);
        Assert.True(
            SpinWait.SpinUntil(
                () => texture.WorkerCompletion.IsCompleted
                    && model.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted workers did not exit");

        Assert.True(model.TryRecover());
        owner.Context.PumpAll();
        Assert.Equal(
            "Texture thumbnails stopped after an unexpected error.",
            status.Text);
        Assert.Equal(Theme.Error, status.ForeColor);

        Assert.True(texture.TryRecover());
        owner.Context.PumpAll();
        Assert.Equal("Searching textures...", status.Text);
        Assert.Equal(BrowserVisual.Faint, status.ForeColor);
    }

    [Fact]
    public void NewerStatusAfterBothFaultsKeepsItsTextAndRestoresOnlyColor()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Label status = Field<Label>(form, "_status");
        status.Text = "Ready";
        status.ForeColor = BrowserVisual.Faint;
        (ThumbnailCache texture, ModelThumbnailCache model) = ReplaceThumbnailCaches(form);

        texture.SetVisible([Texture("status-both-texture.dpc", 1)]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => status.Text == "Texture thumbnails stopped after an unexpected error.",
            "texture fault status was not shown");
        model.SetCatalog(new Dictionary<ulong, AssetEntry>());
        model.SetVisible([ModelEntry(0x251)], ThumbnailKind.Skin);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => status.Text == "Model thumbnails stopped after an unexpected error.",
            "model fault did not replace the texture fault status");
        Assert.True(
            SpinWait.SpinUntil(
                () => texture.WorkerCompletion.IsCompleted
                    && model.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted workers did not exit");

        status.Text = "Searching materials...";
        Assert.True(model.TryRecover());
        owner.Context.PumpAll();
        Assert.Equal("Searching materials...", status.Text);
        Assert.Equal(Theme.Error, status.ForeColor);

        Assert.True(texture.TryRecover());
        owner.Context.PumpAll();
        Assert.Equal("Searching materials...", status.Text);
        Assert.Equal(BrowserVisual.Faint, status.ForeColor);
    }

    [Fact]
    public void OlderThumbnailRecoveryDoesNotClearANewerFault()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Label status = Field<Label>(form, "_status");
        status.Text = "Ready";
        status.ForeColor = BrowserVisual.Faint;
        (ThumbnailCache texture, ModelThumbnailCache model) = ReplaceThumbnailCaches(form);

        texture.SetVisible([Texture("status-older.dpc", 1)]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => status.Text == "Texture thumbnails stopped after an unexpected error.",
            "texture fault status was not shown");

        model.SetCatalog(new Dictionary<ulong, AssetEntry>());
        model.SetVisible([ModelEntry(0x200)], ThumbnailKind.Skin);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => status.Text == "Model thumbnails stopped after an unexpected error.",
            "model fault did not replace the texture fault status");
        Assert.Equal(Theme.Error, status.ForeColor);
        Assert.True(
            SpinWait.SpinUntil(
                () => texture.WorkerCompletion.IsCompleted
                    && model.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted workers did not exit");

        Assert.True(texture.TryRecover());
        owner.Context.PumpAll();
        Assert.Equal(
            "Model thumbnails stopped after an unexpected error.",
            status.Text);
        Assert.Equal(Theme.Error, status.ForeColor);

        Assert.True(model.TryRecover());
        owner.Context.PumpAll();
        Assert.Equal("Ready", status.Text);
        Assert.Equal(BrowserVisual.Faint, status.ForeColor);
    }

    [Fact]
    public void RecoveredThumbnailCacheRefreshesVisibleRowsWithoutSetVisible()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        AssetList list = Field<AssetList>(form, "_textureList");
        Field(typeof(BrowserForm), "_navigation").SetValue(
            form,
            new BrowserNavigation(new BrowserState(
                BrowserView.Textures,
                "",
                "",
                TextureFilter.All,
                Texture: null,
                ListIndex: 0,
                Mip: 0,
                Channel: ChannelView.Rgb,
                Fit: true,
                Zoom: 1f,
                Pan: PointF.Empty,
                Material: null,
                MaterialSlot: 0,
                LinkedTexture: null,
                Animation: null)));
        Invoke(form, "SetListMode", BrowserView.Textures);
        list.Size = new Size(500, 60);
        AssetEntry row = TextureAsset("refresh-visible.dpc", 0x110);
        Invoke(
            form,
            "SetListRows",
            new[] { new AssetRow("refresh-row", ["refresh-row"], row) },
            null,
            null);

        int decodes = 0;
        ThumbnailCache texture = new(_ =>
        {
            if (Interlocked.Increment(ref decodes) == 1)
            {
                throw new InvalidOperationException("first visible request faulted");
            }

            return new Bitmap(32, 32);
        });
        ModelThumbnailCache model = new((_, _, _) =>
            new Bitmap(BrowserVisual.ThumbnailSize, BrowserVisual.ThumbnailSize));
        InstallThumbnailCaches(form, texture, model);

        int raised = 0;
        list.VisibleRowsChanged += _ => raised++;
        Paint(list);
        Assert.Equal(1, raised);
        Assert.True(
            SpinWait.SpinUntil(() => texture.Fault is not null, TimeSpan.FromSeconds(10)),
            "first visible request did not fault");
        Assert.True(
            SpinWait.SpinUntil(
                () => texture.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted texture worker did not exit");
        Assert.Equal(1, Volatile.Read(ref decodes));

        Assert.True(texture.TryRecover());
        owner.Context.PumpAll();

        Paint(list);

        Assert.Equal(2, raised);
        Assert.True(
            SpinWait.SpinUntil(() => Volatile.Read(ref decodes) == 2, TimeSpan.FromSeconds(10)),
            "recovered cache was not re-requested by the refreshed viewport");
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => texture.IsIdle,
            "recovered visible request did not settle");
    }

    [Fact]
    public void ReconciledThumbnailFaultSurvivesUpdateStatus()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Label status = Field<Label>(form, "_status");
        status.Text = "Ready";
        status.ForeColor = BrowserVisual.Faint;
        (ThumbnailCache texture, _) = ReplaceThumbnailCaches(form);

        owner.Context.RejectPosts();
        texture.SetVisible([Texture("status-reconcile.dpc", 1)]);
        Assert.True(
            SpinWait.SpinUntil(
                () => texture.Fault is not null && texture.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "rejected texture fault was not recorded");
        Assert.Equal("Ready", status.Text);
        owner.Context.AcceptPosts();

        Invoke(form, "UpdateStatus");
        Assert.Equal(
            "Texture thumbnails stopped after an unexpected error.",
            status.Text);
        Assert.Equal(Theme.Error, status.ForeColor);

        status.Text = "Normal status";
        status.ForeColor = BrowserVisual.Faint;
        Invoke(form, "UpdateStatus");
        Assert.Equal(
            "Texture thumbnails stopped after an unexpected error.",
            status.Text);
        Assert.Equal(Theme.Error, status.ForeColor);
    }

    [Fact]
    public void ReconciledModelFaultSurvivesUpdateStatus()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Label status = Field<Label>(form, "_status");
        status.Text = "Ready";
        status.ForeColor = BrowserVisual.Faint;
        (_, ModelThumbnailCache model) = ReplaceThumbnailCaches(form);

        owner.Context.RejectPosts();
        model.SetCatalog(new Dictionary<ulong, AssetEntry>());
        model.SetVisible([ModelEntry(0xB000)], ThumbnailKind.Skin);
        Assert.True(
            SpinWait.SpinUntil(
                () => model.Fault is not null && model.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "model worker fault was not recorded");
        Assert.Equal("Ready", status.Text);
        owner.Context.AcceptPosts();

        Invoke(form, "UpdateStatus");

        Assert.Equal(
            "Model thumbnails stopped after an unexpected error.",
            status.Text);
        Assert.Equal(Theme.Error, status.ForeColor);
    }

    [Fact]
    public void FaultedViewStatusUpdateKeepsTheNewViewAsRecoveryBaseline()
    {
        using OwnerSynchronizationContext owner = new();
        using BrowserForm form = new(autoLoad: false, saveSettings: false);
        Label status = Field<Label>(form, "_status");
        status.Text = "Ready";
        status.ForeColor = BrowserVisual.Faint;
        (ThumbnailCache texture, _) = ReplaceThumbnailCaches(form);

        texture.SetVisible([Texture("status-view-switch.dpc", 1)]);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => status.Text == "Texture thumbnails stopped after an unexpected error.",
            "texture fault status was not shown");
        Assert.True(
            SpinWait.SpinUntil(
                () => texture.WorkerCompletion.IsCompleted,
                TimeSpan.FromSeconds(10)),
            "faulted texture worker did not exit");

        Field(typeof(BrowserForm), "_navigation").SetValue(
            form,
            new BrowserNavigation(new BrowserState(
                BrowserView.Animations,
                "",
                "",
                TextureFilter.All,
                Texture: null,
                ListIndex: 0,
                Mip: 0,
                Channel: ChannelView.Rgb,
                Fit: true,
                Zoom: 1f,
                Pan: PointF.Empty,
                Material: null,
                MaterialSlot: 0,
                LinkedTexture: null,
                Animation: null)));
        Invoke(form, "UpdateStatus");
        Assert.Equal(
            "Texture thumbnails stopped after an unexpected error.",
            status.Text);
        Assert.Equal(Theme.Error, status.ForeColor);

        Assert.True(texture.TryRecover());
        owner.Context.PumpAll();

        Assert.Contains("clips", status.Text);
        Assert.DoesNotContain("Ready", status.Text);
        Assert.Equal(BrowserVisual.Faint, status.ForeColor);
    }

    private static (ThumbnailCache Texture, ModelThumbnailCache Model) ReplaceThumbnailCaches(
        BrowserForm form)
    {
        ThumbnailCache texture = new(
            _ => throw new InvalidOperationException("status texture fault"));
        ModelThumbnailCache model = new(
            (_, _, _) => throw new InvalidOperationException("status model fault"));
        InstallThumbnailCaches(form, texture, model);
        return (texture, model);
    }

    private static void InstallThumbnailCaches(
        BrowserForm form,
        ThumbnailCache texture,
        ModelThumbnailCache model)
    {
        ThumbnailCache originalTexture = Field<ThumbnailCache>(form, "_thumbnailCache");
        ModelThumbnailCache originalModel = Field<ModelThumbnailCache>(form, "_modelThumbnails");
        Field(typeof(BrowserForm), "_thumbnailCache").SetValue(form, texture);
        Field(typeof(BrowserForm), "_modelThumbnails").SetValue(form, model);
        originalTexture.Dispose();
        originalModel.Dispose();
        Invoke(form, "WireThumbnailFaults");
    }

    private static TextureEntry Texture(string path, int bodyIndex)
    {
        DpcEntry row = new(0, BitmapHead.ClassHash, 0, (uint)bodyIndex, 0, 0, 0, 0, 0);
        return new TextureEntry(path, row, Head(64, 2));
    }

    private static AssetEntry ModelEntry(ulong hash)
    {
        DpcEntry row = new(hash, AssetClass.Skin, 0, 0, 0, 0, 0, 0, 0);
        return new AssetEntry("model.dpc", "model.dpc", false, row, null, null);
    }

    private static void Paint(AssetList list)
    {
        using Bitmap surface = new(500, 240);
        using Graphics graphics = Graphics.FromImage(surface);
        PaintEventArgs args = new(graphics, new Rectangle(0, 0, 500, 240));
        MethodInfo paint = typeof(AssetList).GetMethod(
            "OnPaint", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("OnPaint not found.");
        paint.Invoke(list, [args]);
    }

    private static void Invoke(BrowserForm form, string method, params object?[] arguments)
    {
        MethodInfo info = typeof(BrowserForm).GetMethod(
            method, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{method} not found.");
        info.Invoke(form, arguments);
    }

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException($"{name} not found.");

    private static T Field<T>(object target, string name) =>
        (T)(Field(target.GetType(), name).GetValue(target)
            ?? throw new InvalidOperationException($"{name} is null."));

    private static AssetEntry TextureAsset(string path, ulong hash)
    {
        DpcEntry row = new(hash, AssetClass.Bitmap, 0, 0, 0, 0, 0, 0, 0);
        return new AssetEntry(path, path, false, row, Head(64, 2), null);
    }

    private static BitmapHead Head(int width, int mips)
    {
        ushort key = 0x1B;
        TextureFormat format = TextureFormats.FromKey(key);
        return new BitmapHead(
            0,
            0,
            BitmapKind.Flat,
            width,
            width,
            1,
            mips,
            BitmapStorage.Raw,
            0,
            4,
            0,
            BitmapHead.LinkHeaderSize,
            key,
            format,
            BitmapHead.HeaderSize);
    }
}
