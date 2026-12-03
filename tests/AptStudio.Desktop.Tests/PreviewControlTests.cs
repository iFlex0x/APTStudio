// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Desktop.Tests.Browser;

namespace AptStudio.Desktop.Tests;

public sealed class PreviewControlTests
{
    [Fact]
    public void PreviewControlSetImageDisposesThePreviousImageAndOwningDisposeReleasesTheCurrent()
    {
        using PreviewControl preview = new();
        Bitmap first = new(50, 50);
        preview.SetImage(first);
        Bitmap second = new(50, 50);

        preview.SetImage(second);

        ThumbnailTestSupport.AssertDisposed(first);
        ThumbnailTestSupport.AssertUsable(second);

        preview.Dispose();

        ThumbnailTestSupport.AssertDisposed(second);
    }

    [Fact]
    public void PreviewControlSetImageWithTheSameInstanceKeepsItAlive()
    {
        using PreviewControl preview = new();
        Bitmap image = new(50, 50);
        preview.SetImage(image);

        preview.SetImage(image);

        ThumbnailTestSupport.AssertUsable(image);
        preview.Dispose();
        ThumbnailTestSupport.AssertDisposed(image);
    }

    [Fact]
    public void PreviewControlClearImageDisposesTheImageSilentlyAndAllowsRepublishing()
    {
        using PreviewControl preview = new();
        Bitmap first = new(50, 50);
        preview.SetImage(first);
        preview.SetView(2f, new PointF(3, 4));
        Assert.False(preview.IsFit);
        Assert.Equal(2f, preview.Zoom);

        int zoomChanged = 0;
        preview.ZoomChanged += (_, _) => zoomChanged++;

        preview.ClearImage();

        Assert.False(preview.HasImage);
        Assert.True(preview.IsFit);
        Assert.Equal(1f, preview.Zoom);
        Assert.Equal(0, zoomChanged);
        ThumbnailTestSupport.AssertDisposed(first);

        Bitmap second = new(50, 50);
        preview.SetImage(second);

        Assert.True(preview.HasImage);
        Assert.True(preview.IsFit);
        Assert.Equal(1, zoomChanged);
        ThumbnailTestSupport.AssertUsable(second);

        preview.Dispose();
        ThumbnailTestSupport.AssertDisposed(second);
    }

    [Fact]
    public void PanningAtActualSizePublishesTheFinalOrigin() =>
        ThumbnailTestSupport.RunSta(CheckActualSizePan, "actual-size preview pan");

    private static void CheckActualSizePan()
    {
        using Form form = new() { Width = 400, Height = 400, ShowInTaskbar = false };
        using PreviewControl preview = new() { Size = new Size(300, 300) };
        form.Controls.Add(preview);
        form.Show();
        preview.SetImage(new Bitmap(50, 50));
        preview.ActualSize();
        Assert.Equal(new PointF(125, 125), preview.Origin);
        Assert.Equal(1f, preview.Zoom);

        List<PointF> views = [];
        preview.ZoomChanged += (_, _) => views.Add(preview.Origin);

        // Pumping the queue during the drag can deliver real cursor movement to this window.
        PostedInput.MouseDown(preview, 150, 150, immediate: true);
        Assert.True(preview.Capture, "preview did not acquire mouse capture");
        PostedInput.MouseMove(preview, 160, 170, immediate: true);
        Assert.Equal(new PointF(135, 145), preview.Origin);
        PostedInput.MouseMove(preview, 180, 190, immediate: true);

        Assert.Equal(new PointF(155, 165), preview.Origin);
        Assert.NotEmpty(views);
        Assert.Equal(preview.Origin, views[^1]);
        int settled = views.Count;

        PostedInput.MouseMove(preview, 180, 190, immediate: true);
        Assert.Equal(settled, views.Count);

        PostedInput.MouseUp(preview, 180, 190, immediate: true);
        Assert.False(preview.Capture);
    }

    [Fact]
    public void CaptureLossStopsPanningAndRestoresTheCursor() =>
        ThumbnailTestSupport.RunSta(CheckCaptureLoss, "preview capture loss");

    private static void CheckCaptureLoss()
    {
        using Form form = new() { Width = 400, Height = 400, ShowInTaskbar = false };
        using PreviewControl preview = new() { Size = new Size(300, 300) };
        using Button next = new() { Left = 310, Text = "Next" };
        form.Controls.AddRange([preview, next]);
        form.Show();
        preview.SetImage(new Bitmap(50, 50));
        preview.ActualSize();

        PostedInput.MouseDown(preview, 150, 150, immediate: true);
        Assert.True(preview.Capture);
        PostedInput.MouseMove(preview, 160, 170, immediate: true);
        PointF moved = preview.Origin;
        Assert.NotEqual(new PointF(125, 125), moved);

        next.Capture = true;
        Assert.True(next.Capture);
        Assert.False(preview.Capture);
        Assert.Equal(Cursors.Default, preview.Cursor);

        PostedInput.MouseMove(preview, 190, 210, immediate: true);

        Assert.Equal(moved, preview.Origin);

        next.Capture = false;
        PostedInput.MouseDown(preview, 150, 150, immediate: true);
        PostedInput.MouseMove(preview, 170, 180, immediate: true);

        Assert.NotEqual(moved, preview.Origin);

        PostedInput.MouseUp(preview, 170, 180, immediate: true);
    }
}
