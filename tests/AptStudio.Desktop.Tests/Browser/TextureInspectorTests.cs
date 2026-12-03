// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class TextureInspectorTests
{
    [Fact]
    public void EmptyStateClearsPreviousDetailsMipAndImageControls()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0, ChannelView.Rgb, true, 1f, PointF.Empty, false);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "texture was not published");

        inspector.ShowEmpty();

        Assert.False(Field<PreviewControl>(inspector, "_preview").HasImage);
        Assert.Empty(Field<ComboBox>(inspector, "_mip").Items.Cast<object>());
        Assert.Equal(-1, Field<ComboBox>(inspector, "_mip").SelectedIndex);
        Assert.Empty(Field<ComboBox>(inspector, "_copies").Items.Cast<object>());
        Assert.Empty(Field<Panel>(inspector, "_detailsPanel").Controls.Cast<Control>());
        Assert.False(Field<Button>(inspector, "_details").Enabled);
        Assert.False(Field<Button>(inspector, "_fit").Enabled);
        Assert.False(Field<Button>(inspector, "_actual").Enabled);
        Assert.False(Field<ChannelSegments>(inspector, "_channelSegments").Enabled);
    }

    [Fact]
    public void SelectingAnotherTextureRemovesThePreviousImageBeforeDecoding()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture firstFile = new(8);
        using TemporaryTexture secondFile = new(40);
        TextureEntry first = Entry(firstFile.Path, 0, Head(4, 4, 1, 0x1B));
        TextureEntry second = Entry(secondFile.Path, 1, Head(4, 4, 1, 0x1B));
        TextureOccurrence firstOccurrence = Occurrence(first);
        TextureOccurrence secondOccurrence = Occurrence(second);

        inspector.SetTexture(
            firstOccurrence, first, [firstOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "first texture was not published");
        int published = 0;
        inspector.ViewChanged += (_, _) => published++;
        decode.AutoRelease = false;

        inspector.SetTexture(
            secondOccurrence, second, [secondOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false);

        Assert.True(decode.WaitForCalls(2), "second decode did not start");
        Assert.False(Field<PreviewControl>(inspector, "_preview").HasImage);
        Assert.Equal(0, published);

        decode.Call(1).Release();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "second texture was not published");
    }

    [Fact]
    public void SelectingAnotherTextureInvalidatesTheOldViewBeforeDetailsLayout()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture firstFile = new(8);
        using TemporaryTexture secondFile = new(40);
        TextureEntry first = Entry(firstFile.Path, 0, Head(4, 4, 1, 0x1B));
        TextureEntry second = Entry(secondFile.Path, 1, Head(4, 4, 1, 0x1B));
        TextureOccurrence firstOccurrence = Occurrence(first);
        TextureOccurrence secondOccurrence = Occurrence(second);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");
        Panel detailsPanel = Field<Panel>(inspector, "_detailsPanel");

        inspector.SetTexture(
            firstOccurrence, first, [firstOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "first texture was not published");

        int published = 0;
        inspector.ViewChanged += (_, _) => published++;
        decode.AutoRelease = false;

        int mutations = 0;
        ControlEventHandler layoutProbe = (_, _) =>
        {
            mutations++;
            Assert.False(
                preview.HasImage,
                "the previous image must be released before details layout can Fit");
            preview.Fit();
            Assert.Equal(0, published);
        };

        detailsPanel.ControlRemoved += layoutProbe;
        detailsPanel.ControlAdded += layoutProbe;
        try
        {
            inspector.SetTexture(
                secondOccurrence, second, [secondOccurrence], 0, 0,
                ChannelView.Rgb, true, 1f, PointF.Empty, false);

            Assert.True(decode.WaitForCalls(2), "second decode did not start");
            Assert.Equal(2, mutations); // remove old facts, add new facts
            Assert.False(preview.HasImage);
            Assert.Equal(0, published);
        }
        finally
        {
            detailsPanel.ControlRemoved -= layoutProbe;
            detailsPanel.ControlAdded -= layoutProbe;
        }

        decode.Call(1).Release();
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "second texture was not published");

        // WinForms layout may legitimately raise additional Fit/zoom notifications while the
        // context is pumped. The ordering contract is the pre-layout zero above; after
        // publication only require that at least one view change accompanied the image. Then
        // force one explicit view change so the event path is pinned deterministically.
        Assert.True(published >= 1, "the new selection should publish at least one view change");
        int beforeExplicit = published;
        preview.SetView(0.5f, new PointF(7, 9));
        Assert.Equal(beforeExplicit + 1, published);
    }

    [Fact]
    public void ViewChangedStaysSuppressedWhileTheViewIsNotCurrent()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "texture was not published");
        Assert.True(Field<bool>(inspector, "_viewIsCurrent"));

        int published = 0;
        inspector.ViewChanged += (_, _) => published++;
        SetField(inspector, "_viewIsCurrent", false);
        try
        {
            preview.SetView(2f, new PointF(10, 20));
            preview.Fit();
            Assert.Equal(0, published);
        }
        finally
        {
            SetField(inspector, "_viewIsCurrent", true);
        }

        preview.SetView(1.5f, new PointF(4, 6));
        Assert.Equal(1, published);
    }

    [Fact]
    public void ChangingMipInvalidatesTheOldImageBeforeMipChanged()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 2, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");
        ComboBox mip = Field<ComboBox>(inspector, "_mip");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "texture was not published");

        int observed = 0;
        inspector.MipChanged += (_, _) =>
        {
            observed++;
            Assert.False(
                preview.HasImage,
                "the previous mip image must be released before MipChanged is raised");
        };
        decode.AutoRelease = false;

        mip.SelectedIndex = 1;

        Assert.Equal(1, observed);
        Assert.True(decode.WaitForCalls(2), "the new mip decode did not start");
        Assert.False(preview.HasImage);

        decode.Call(1).Release();
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "the new mip was not published");
    }

    [Fact]
    public void TextureInspectorSupersededDecodeIsCancelledBeforePublication()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new() { AutoRelease = false };
        using TextureInspector inspector = new(decode.Decode);
        TextureEntry first = Entry("first-superseded.DPC", 0, Head(4, 4, 1, 0x1B));
        TextureEntry second = Entry("second-superseded.DPC", 1, Head(4, 4, 1, 0x1B));
        TextureOccurrence firstOccurrence = Occurrence(first);
        TextureOccurrence secondOccurrence = Occurrence(second);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");

        inspector.SetTexture(
            firstOccurrence, first, [firstOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false);
        Assert.True(decode.WaitForCalls(1), "first decode did not start");

        inspector.SetTexture(
            secondOccurrence, second, [secondOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false);
        Assert.True(decode.WaitForCalls(2), "second decode did not start");
        Assert.True(decode.Call(0).Token.IsCancellationRequested);

        int posted = owner.Context.PostCount;
        decode.Call(0).Release();
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "superseded decode continuation was not posted");
        owner.Context.PumpAll();

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(decode.Call(0).Bitmap, "first bitmap was not created"));
        Assert.False(preview.HasImage);

        decode.Call(1).Release();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => preview.HasImage,
            "second texture was not published");
        ThumbnailTestSupport.AssertUsable(
            ThumbnailTestSupport.RequireBitmap(decode.Call(1).Bitmap, "second bitmap was not created"));
    }

    [Fact]
    public void SameTextureReapplicationWhileDecodingKeepsTheLatestView()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new() { AutoRelease = false };
        TextureEntry texture = Entry("reapply.DPC", 0, Head(4096, 4096, 1, 0x1B, 8));
        TextureOccurrence occurrence = Occurrence(texture);

        Assert.IsType<TestSynchronizationContext>(SynchronizationContext.Current);
        using TextureInspector inspector = new(decode.Decode);
        Assert.Same(owner.Context, SynchronizationContext.Current);

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        Assert.True(decode.WaitForCalls(1), "first decode did not start");
        int published = 0;
        inspector.ViewChanged += (_, _) => published++;

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, false, 1.25f, new PointF(20, 30), false, authority.Session);

        Assert.Equal(1, decode.Calls);
        Assert.False(decode.Call(0).Token.IsCancellationRequested);
        Assert.Equal(0, published);

        int posted = owner.Context.PostCount;
        decode.Call(0).Release();
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "decode continuation was not posted");
        owner.Context.PumpAll();

        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");
        Assert.True(preview.HasImage);
        Assert.False(preview.IsFit);
        Assert.Equal(1.25f, preview.Zoom, 3);
        Assert.Equal(new PointF(20, 30), preview.Origin);
        Assert.Equal(1, published);
    }

    [Fact]
    public void SameTextureReapplicationAfterPublicationKeepsTheImageAndPublishesOneView()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(
            file.Path, 0, Head(4, 4, 1, 0x1B), CaptureRevision(file.Path));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");
        Panel detailsPanel = Field<Panel>(inspector, "_detailsPanel");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "texture was not published");
        Bitmap publishedImage = ThumbnailTestSupport.RequireBitmap(
            decode.Call(0).Bitmap, "first bitmap was not created");

        List<TextureViewState> views = [];
        inspector.ViewChanged += (_, view) => views.Add(view);

        int mutations = 0;
        ControlEventHandler layoutProbe = (_, _) =>
        {
            mutations++;
            if (preview.IsFit)
            {
                preview.Fit();
            }
        };

        detailsPanel.ControlRemoved += layoutProbe;
        detailsPanel.ControlAdded += layoutProbe;
        try
        {
            inspector.SetTexture(
                occurrence, texture, [occurrence], 0, 0,
                ChannelView.Alpha, false, 1.5f, new PointF(12, 18), false, authority.Session);
        }
        finally
        {
            detailsPanel.ControlRemoved -= layoutProbe;
            detailsPanel.ControlAdded -= layoutProbe;
        }

        string snapshot =
            $"views={views.Count}, mutations={mutations}, payloads=[{string.Join("; ", views)}]";
        Assert.True(views.Count == 1, snapshot);
        Assert.True(mutations == 2, snapshot);
        Assert.Equal(1, decode.Calls);
        Assert.True(preview.HasImage);
        ThumbnailTestSupport.AssertUsable(publishedImage);
        Assert.Equal(
            ChannelView.Alpha,
            Field<ChannelSegments>(inspector, "_channelSegments").SelectedChannel);
        TextureViewState view = Assert.Single(views);
        Assert.False(view.Fit);
        Assert.Equal(1.5f, view.Zoom, 3);
        Assert.Equal(new PointF(12, 18), view.Pan);
    }

    [Fact]
    public void SameTextureReapplicationAllowsLaterFitResizeAndSetViewNotifications()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(
            file.Path, 0, Head(4, 4, 1, 0x1B), CaptureRevision(file.Path));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "texture was not published");

        List<TextureViewState> reapplyViews = [];
        EventHandler<TextureViewState> reapplyHandler = (_, view) => reapplyViews.Add(view);
        inspector.ViewChanged += reapplyHandler;
        try
        {
            inspector.SetTexture(
                occurrence, texture, [occurrence], 0, 0,
                ChannelView.Alpha, false, 1.5f, new PointF(12, 18), false, authority.Session);
        }
        finally
        {
            inspector.ViewChanged -= reapplyHandler;
        }

        Assert.True(
            reapplyViews.Count == 1,
            $"reapply views={reapplyViews.Count}, payloads=[{string.Join("; ", reapplyViews)}]");

        // Detach from the table layout so the direct resize is not followed by a parent re-layout.
        Control? previewParent = preview.Parent;
        previewParent?.Controls.Remove(preview);
        try
        {
            List<TextureViewState> laterViews = [];
            inspector.ViewChanged += (_, view) => laterViews.Add(view);

            preview.Fit();
            Assert.True(
                laterViews.Count == 1,
                $"after Fit views={laterViews.Count}, payloads=[{string.Join("; ", laterViews)}]");
            TextureViewState fitView = Assert.Single(laterViews);
            Assert.True(fitView.Fit);

            Size before = preview.Size;
            preview.Size = new Size(before.Width + 19, before.Height + 23);
            Assert.True(
                laterViews.Count == 2,
                $"after resize views={laterViews.Count}, payloads=[{string.Join("; ", laterViews)}]");
            Assert.True(laterViews[1].Fit);
            Assert.Equal(
                new Size(before.Width + 19, before.Height + 23),
                preview.Size);

            preview.SetView(0.75f, new PointF(5, 6));
            Assert.True(
                laterViews.Count == 3,
                $"after SetView views={laterViews.Count}, payloads=[{string.Join("; ", laterViews)}]");
            TextureViewState setView = laterViews[2];
            Assert.False(setView.Fit);
            Assert.Equal(0.75f, setView.Zoom, 3);
            Assert.Equal(new PointF(5, 6), setView.Pan);
        }
        finally
        {
            previewParent?.Controls.Add(preview);
        }
    }

    [Fact]
    public void UnsupportedTextureKeepsTechnicalDetailsAndDisablesImageOnlyControls()
    {
        using OwnerSynchronizationContext owner = new();
        PreviewDecodeQueue decode = new() { Error = new NotSupportedException("unsupported") };
        using TextureInspector inspector = new(decode.Decode);
        TextureEntry texture = Entry("unsupported.DPC", 0, Head(4, 4, 1, 0x20));
        TextureOccurrence occurrence = Occurrence(texture);

        Assert.False(TextureDecoder.CanDecodeMip0(texture.Head));
        int posted = owner.Context.PostCount;
        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0, ChannelView.Rgb, true, 1f, PointF.Empty, false);

        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "decode failure continuation was not posted");
        owner.Context.PumpAll();

        Button details = Field<Button>(inspector, "_details");
        Assert.True(details.Enabled);
        Assert.False(Field<Button>(inspector, "_fit").Enabled);
        Assert.False(Field<Button>(inspector, "_actual").Enabled);
        Assert.False(Field<ChannelSegments>(inspector, "_channelSegments").Enabled);
        Assert.False(Field<ComboBox>(inspector, "_mip").Enabled);
        Assert.False(Field<Button>(inspector, "_export").Enabled);

        details.PerformClick();
        Assert.True(Field<Panel>(inspector, "_detailsPanel").Visible);
        Assert.NotEmpty(Field<Panel>(inspector, "_detailsPanel").Controls.Cast<Control>());
    }

    [Fact]
    public void TextureInspectorDefaultDecodeReadsTheTexture()
    {
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));

        (Bitmap Bitmap, int Width, int Height) result =
            TextureInspector.DecodePreview(texture, 0, CancellationToken.None);

        using (result.Bitmap)
        {
            Assert.Equal(4, result.Width);
            Assert.Equal(4, result.Height);
            Assert.Equal(4, result.Bitmap.Width);
            Assert.Equal(4, result.Bitmap.Height);
        }

        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(
            () => TextureInspector.DecodePreview(texture, 0, canceled.Token));
    }

    [Fact]
    public void ChangedEntryRevisionAtTheSameOffsetStartsANewDecode()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        SourceRevision firstRevision = CaptureRevision(file.Path);
        TextureEntry first = Entry(file.Path, 0, Head(4, 4, 1, 0x1B), firstRevision);
        TextureOccurrence firstOccurrence = Occurrence(first);

        inspector.SetTexture(
            firstOccurrence, first, [firstOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "first texture was not published");

        File.WriteAllBytes(file.Path, new byte[40]);
        SourceRevision secondRevision = CaptureRevision(file.Path);
        Assert.NotEqual(firstRevision, secondRevision);
        TextureEntry second = Entry(file.Path, 0, Head(4, 4, 1, 0x1B), secondRevision);
        TextureOccurrence secondOccurrence = Occurrence(second);

        inspector.SetTexture(
            secondOccurrence, second, [secondOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);

        Assert.True(decode.WaitForCalls(2), "the changed revision did not start a new decode");
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "second texture was not published");
        Bitmap secondImage = ThumbnailTestSupport.RequireBitmap(
            decode.Call(1).Bitmap, "the second bitmap was not created");
        Assert.Same(secondImage, Field<Bitmap?>(preview, "_image"));

        // The same current entry and revision must still reuse the published view. A new-decode
        // path would have cleared the image synchronously.
        inspector.SetTexture(
            secondOccurrence, second, [secondOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        Assert.True(preview.HasImage);
        Assert.Same(secondImage, Field<Bitmap?>(preview, "_image"));
    }

    [Fact]
    public void PublishedPreviewWithoutACapturedRevisionIsNotReused()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "first texture was not published");

        // A null revision cannot authorize reuse of the published bytes: the source may have
        // changed without a detector. The next selection decodes again, best effort.
        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        Assert.True(
            decode.WaitForCalls(2),
            "an unverified published preview must not be reused");
    }

    [Fact]
    public void UnverifiedSourcePreviewCarriesAnExplicitNote()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "texture was not published");

        Label subtitle = Field<Label>(inspector, "_subtitle");
        Assert.Contains("source revision unavailable", subtitle.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiedSourcePreviewDoesNotCarryTheUnverifiedNote()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(
            file.Path, 0, Head(4, 4, 1, 0x1B), CaptureRevision(file.Path));
        TextureOccurrence occurrence = Occurrence(texture);

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "texture was not published");

        Label subtitle = Field<Label>(inspector, "_subtitle");
        Assert.DoesNotContain("source revision unavailable", subtitle.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void StaleOccurrenceRevisionUsesTheCurrentEntryRevisionForReuse()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        SourceRevision firstRevision = CaptureRevision(file.Path);
        TextureEntry first = Entry(file.Path, 0, Head(4, 4, 1, 0x1B), firstRevision);
        TextureOccurrence firstOccurrence = Occurrence(first);

        inspector.SetTexture(
            firstOccurrence, first, [firstOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "first texture was not published");

        File.WriteAllBytes(file.Path, new byte[40]);
        SourceRevision secondRevision = CaptureRevision(file.Path);
        TextureEntry second = Entry(file.Path, 0, Head(4, 4, 1, 0x1B), secondRevision);
        TextureOccurrence staleOccurrence = Occurrence(second, firstRevision);

        inspector.SetTexture(
            staleOccurrence, second, [staleOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);

        Assert.True(
            decode.WaitForCalls(2),
            "the current entry revision must force a decode even when the occurrence is stale");
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "second texture was not published");
        Bitmap secondImage = ThumbnailTestSupport.RequireBitmap(
            decode.Call(1).Bitmap, "the second bitmap was not created");
        Assert.Same(secondImage, Field<Bitmap?>(preview, "_image"));

        TextureOccurrence restale = Occurrence(second, firstRevision);
        inspector.SetTexture(
            restale, second, [restale], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        Assert.True(preview.HasImage);
        Assert.Same(secondImage, Field<Bitmap?>(preview, "_image"));
    }

    [Fact]
    public void CaseVariantBodyPathIsNotTheSameSource()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        SourceRevision revision = CaptureRevision(file.Path);
        TextureEntry first = Entry(file.Path, 0, Head(4, 4, 1, 0x1B), revision);
        TextureOccurrence firstOccurrence = Occurrence(first);

        inspector.SetTexture(
            firstOccurrence, first, [firstOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "first texture was not published");

        string variantPath = Path.Combine(Path.GetDirectoryName(file.Path)!, "BODY.DPC");
        SourceRevision variantRevision = CaptureRevision(variantPath);
        TextureEntry variant = Entry(
            variantPath, 0, Head(4, 4, 1, 0x1B), variantRevision);
        TextureOccurrence variantOccurrence = Occurrence(variant);

        inspector.SetTexture(
            variantOccurrence, variant, [variantOccurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);

        Assert.True(
            decode.WaitForCalls(2),
            "a case-only body path variant must not reuse the previous decode");
    }

    [Fact]
    public void DifferentSessionWithReusedRevisionStartsANewDecode()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession firstSession = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]), revision: 1);
        using GameSession secondSession = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]), revision: 1);
        PreviewDecodeQueue decode = new() { AutoRelease = false };
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, firstSession);
        Assert.True(decode.WaitForCalls(1), "the first decode did not start");
        decode.Call(0).Release();
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "the first session image was not published");
        Bitmap firstImage = ThumbnailTestSupport.RequireBitmap(
            decode.Call(0).Bitmap, "the first bitmap was not created");

        Assert.Equal(firstSession.Revision, secondSession.Revision);
        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, secondSession);

        // Session reference is publication authority; equal revisions are not identity.
        Assert.False(preview.HasImage);
        Assert.True(decode.WaitForCalls(2), "the reused revision did not start a new decode");
        decode.Call(1).Release();
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "the second session image was not published");
        Bitmap secondImage = ThumbnailTestSupport.RequireBitmap(
            decode.Call(1).Bitmap, "the second bitmap was not created");
        Assert.NotSame(firstImage, secondImage);
    }

    [Fact]
    public void SessionDisposeCancelsDecodeDisposesTheStaleBitmapAndReleasesTheLease()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        PreviewDecodeQueue decode = new() { AutoRelease = false };
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, session);
        Assert.True(decode.WaitForCalls(1), "the decode did not start");

        session.Dispose();

        Assert.True(decode.Call(0).Token.IsCancellationRequested);
        Assert.True(
            session.Token.WaitHandle.WaitOne(0),
            "the lease must keep the session token source alive while the worker is blocked");
        int lateCallbacks = 0;
        using (CancellationTokenRegistration registration =
            session.Token.Register(() => lateCallbacks++))
        {
            Assert.Equal(1, lateCallbacks);
        }

        int posted = owner.Context.PostCount;
        decode.Call(0).Release();
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "the cancelled decode continuation was not posted");
        owner.Context.PumpAll();

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(decode.Call(0).Bitmap, "decode bitmap was not created"));
        Assert.False(preview.HasImage);

        // The lease is released only after the scheduled decode delegate ends.
        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
    }

    [Fact]
    public void DisposedSessionDoesNotStartADecode()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);
        session.Dispose();

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, session);

        Assert.Equal(0, decode.Calls);
        Assert.Equal(
            "The game session is closed.",
            Field<string?>(Field<PreviewControl>(inspector, "_preview"), "_message"));
    }

    [Fact]
    public void FailedSameSelectionDecodeRetriesOnTheNextSetTexture()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new() { Error = new IOException("decode failed") };
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        int posted = owner.Context.PostCount;
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "the failed decode continuation was not posted");
        owner.Context.PumpAll();
        Assert.Equal("decode failed", Field<string?>(preview, "_message"));
        Assert.False(preview.HasImage);

        decode.Error = null;
        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);

        Assert.True(
            decode.WaitForCalls(2),
            "the failed same-selection decode must retry on the next SetTexture");
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "the retried decode was not published");
    }

    [Fact]
    public void ClosedSessionReuseAfterAPublishedImageClearsItAndDisablesExport()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");
        Button export = Field<Button>(inspector, "_export");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "the texture was not published");
        Assert.True(export.Enabled);

        session.Dispose();
        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, session);

        Assert.False(preview.HasImage);
        Assert.Equal(
            "The game session is closed.",
            Field<string?>(preview, "_message"));
        Assert.False(export.Enabled);
        Assert.False(inspector.CanExport);
        Assert.Equal(1, decode.Calls);
    }

    [Fact]
    public void SessionDisposalDisablesExport()
    {
        using OwnerSynchronizationContext owner = new();
        using TemporaryGame game = new();
        using GameSession session = GameSessionTestData.CreateSession(
            game.Profile, GameSessionTestData.Catalog([]));
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B));
        TextureOccurrence occurrence = Occurrence(texture);
        Button export = Field<Button>(inspector, "_export");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => Field<PreviewControl>(inspector, "_preview").HasImage,
            "the texture was not published");
        Assert.True(inspector.CanExport);

        session.Dispose();
        inspector.SetExporting(false);

        Assert.False(inspector.CanExport);
        Assert.False(export.Enabled);
    }

    [Fact]
    public void ReapplyingAfterADiskChangeClearsTheImageAndDisablesExport()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        SourceRevision revision = CaptureRevision(file.Path);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B), revision);
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");
        Button export = Field<Button>(inspector, "_export");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "texture was not published");
        Assert.True(export.Enabled);

        File.WriteAllBytes(file.Path, new byte[40]);

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);

        Assert.Equal(
            TextureInspector.SourceChangedMessage,
            Field<string?>(preview, "_message"));
        Assert.False(preview.HasImage);
        Assert.False(export.Enabled);
        Assert.Equal(1, decode.Calls);
    }

    [Fact]
    public void NullRevisionReapplicationDecodesAgainWithoutClaimingIdentity()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new() { AutoRelease = false };
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(
            file.Path, 0, Head(4, 4, 1, 0x1B), revision: null);
        TextureOccurrence occurrence = Occurrence(texture);
        PreviewControl preview = Field<PreviewControl>(inspector, "_preview");

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        Assert.True(decode.WaitForCalls(1), "the first decode did not start");
        decode.Call(0).Release();
        ThumbnailTestSupport.PumpUntil(
            owner.Context, () => preview.HasImage, "texture was not published");
        Assert.True(inspector.CanExport);

        File.WriteAllBytes(file.Path, new byte[40]);

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);

        // Null revision is unavailable detection, not identity. The published bytes are not
        // reused; the selection clears and decodes again best effort.
        Assert.True(
            decode.WaitForCalls(2),
            "an unverified published image must not be reused");
        Assert.False(preview.HasImage);
        decode.Call(1).Release();
        ThumbnailTestSupport.PumpUntil(
            owner.Context,
            () => preview.HasImage && decode.Call(1).Bitmap is not null,
            "the best-effort redecoded image was not published");
        Assert.True(inspector.CanExport);
    }

    [Fact]
    public void ChangedRevisionBeforeDecodeStartsShowsSourceChanged()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new();
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        SourceRevision revision = CaptureRevision(file.Path);
        File.WriteAllBytes(file.Path, new byte[40]);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B), revision);
        TextureOccurrence occurrence = Occurrence(texture);

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);

        Assert.Equal(0, decode.Calls);
        Assert.Equal(
            TextureInspector.SourceChangedMessage,
            Field<string?>(Field<PreviewControl>(inspector, "_preview"), "_message"));
        Assert.False(Field<Button>(inspector, "_export").Enabled);
    }

    [Fact]
    public void ChangedRevisionAfterDecodeDisposesTheResultAndShowsSourceChanged()
    {
        using OwnerSynchronizationContext owner = new();
        using LiveSession authority = new();
        PreviewDecodeQueue decode = new() { AutoRelease = false };
        using TextureInspector inspector = new(decode.Decode);
        using TemporaryTexture file = new(8);
        SourceRevision revision = CaptureRevision(file.Path);
        TextureEntry texture = Entry(file.Path, 0, Head(4, 4, 1, 0x1B), revision);
        TextureOccurrence occurrence = Occurrence(texture);

        inspector.SetTexture(
            occurrence, texture, [occurrence], 0, 0,
            ChannelView.Rgb, true, 1f, PointF.Empty, false, authority.Session);
        Assert.True(decode.WaitForCalls(1), "the decode did not start");

        File.WriteAllBytes(file.Path, new byte[40]);
        int posted = owner.Context.PostCount;
        decode.Call(0).Release();
        Assert.True(
            owner.Context.WaitForPost(posted + 1, TimeSpan.FromSeconds(10)),
            "the decode continuation was not posted");
        owner.Context.PumpAll();

        ThumbnailTestSupport.AssertDisposed(
            ThumbnailTestSupport.RequireBitmap(decode.Call(0).Bitmap, "decode bitmap was not created"));
        Assert.False(Field<PreviewControl>(inspector, "_preview").HasImage);
        Assert.Equal(
            TextureInspector.SourceChangedMessage,
            Field<string?>(Field<PreviewControl>(inspector, "_preview"), "_message"));
        Assert.False(Field<Button>(inspector, "_export").Enabled);
    }

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        return (T)info.GetValue(target)!;
    }

    private static void SetField(object target, string name, object? value)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        info.SetValue(target, value);
    }

    private static TextureEntry Entry(
        string path,
        uint sectors,
        BitmapHead head,
        SourceRevision? revision = null) =>
        new(path, new DpcEntry(0, 0, 0, sectors, 0, 0, 0, 0, 0), head) { Revision = revision };

    private static TextureOccurrence Occurrence(
        TextureEntry entry,
        SourceRevision? revision = null) =>
        new(
            0,
            entry.ArchivePath,
            entry.ArchivePath,
            entry.Row.BodyOffset,
            entry.Head,
            revision ?? entry.Revision);

    private static BitmapHead Head(int width, int height, int mips, ushort key, uint stored = 8)
    {
        TextureFormat format = TextureFormats.FromKey(key);
        return new BitmapHead(
            0,
            0,
            BitmapKind.Flat,
            width,
            height,
            1,
            mips,
            BitmapStorage.Raw,
            stored,
            12,
            0,
            BitmapHead.LinkHeaderSize,
            key,
            format,
            0);
    }

    private sealed class LiveSession : IDisposable
    {
        private readonly TemporaryGame _game = new();

        public LiveSession() => Session = GameSessionTestData.CreateSession(
            _game.Profile, GameSessionTestData.Catalog([]));

        public GameSession Session { get; }

        public void Dispose()
        {
            Session.Dispose();
            _game.Dispose();
        }
    }

    private sealed class TemporaryTexture : IDisposable
    {
        private readonly string _directory;

        public TemporaryTexture(int length)
        {
            _directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "aptstudio-inspector",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Path = System.IO.Path.Combine(_directory, "body.dpc");
            File.WriteAllBytes(Path, new byte[length]);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
