// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Reflection;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class FontOwnershipTests
{
    public static TheoryData<Func<Control>> SharedFontControls => new()
    {
        () => new ScopePanel(),
        () => new SkinPartPreview(),
        () => new SkinPartView(),
    };

    [Theory]
    [MemberData(nameof(SharedFontControls))]
    public void SharedFontControlsDisposeWithoutReleasingBrowserVisualFonts(
        Func<Control> create)
    {
        Control control = create();
        try
        {
            control.Size = new Size(960, 700);
            control.CreateControl();
            control.Dispose();
            AssertSharedFontsUsable();
        }
        finally
        {
            if (!control.IsDisposed)
            {
                control.Dispose();
            }
        }
    }

    [Fact]
    public void PoseViewDisposeReleasesOwnedDpiFontsAndPreservesSharedFonts()
    {
        using TemporaryGame game = new();
        PoseView view = new(
            game.Profile,
            Array.Empty<AssetEntry>(),
            Entry(),
            0,
            showAnimation: false);
        try
        {
            view.SetDpiScale(1.25f);
            DataGridView bones = Field<DataGridView>(view, "_bones");
            Label status = Field<Label>(view, "_status");
            Font header = HeaderFont(bones);
            Font statusFont = ControlFont(status);
            Assert.False(FontTestSupport.IsSharedOrSystem(header));
            Assert.False(FontTestSupport.IsSharedOrSystem(statusFont));

            view.Dispose();

            FontTestSupport.AssertDisposed(header);
            FontTestSupport.AssertDisposed(statusFont);
            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void PoseViewSetDpiScaleWithSameScaleKeepsOwnedFontsLive()
    {
        using TemporaryGame game = new();
        PoseView view = new(
            game.Profile,
            Array.Empty<AssetEntry>(),
            Entry(),
            0,
            showAnimation: false);
        try
        {
            view.Size = new Size(960, 700);
            view.CreateControl();
            DataGridView bones = Field<DataGridView>(view, "_bones");
            Label status = Field<Label>(view, "_status");

            view.SetDpiScale(1.5f);
            Font header = HeaderFont(bones);
            Font statusFont = ControlFont(status);
            Assert.NotSame(BrowserVisual.GridHeader, header);

            // An equal-value Control.Font assignment is ignored. The second call must
            // keep the installed fonts alive instead of disposing them behind the control.
            view.SetDpiScale(1.5f);

            Assert.Same(header, HeaderFont(bones));
            Assert.Same(statusFont, ControlFont(status));
            FontTestSupport.AssertUsable(header);
            FontTestSupport.AssertUsable(statusFont);
            Assert.True(TextRenderer.MeasureText("bone", header).Width > 0);
            Assert.True(TextRenderer.MeasureText("status", statusFont).Width > 0);

            view.Dispose();

            FontTestSupport.AssertDisposed(header);
            FontTestSupport.AssertDisposed(statusFont);
            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void PoseViewSetDpiScaleReleasesThePreviousOwnedFonts()
    {
        using TemporaryGame game = new();
        PoseView view = new(
            game.Profile,
            Array.Empty<AssetEntry>(),
            Entry(),
            0,
            showAnimation: false);
        try
        {
            DataGridView bones = Field<DataGridView>(view, "_bones");
            Label status = Field<Label>(view, "_status");
            Font initialHeader = HeaderFont(bones);
            Assert.Same(BrowserVisual.GridHeader, initialHeader);

            view.SetDpiScale(1.5f);
            Font firstHeader = HeaderFont(bones);
            Font firstStatus = ControlFont(status);
            Assert.NotSame(initialHeader, firstHeader);
            Assert.NotSame(BrowserVisual.GridHeader, firstHeader);

            view.SetDpiScale(2f);
            Font secondHeader = HeaderFont(bones);
            Font secondStatus = ControlFont(status);

            FontTestSupport.AssertDisposed(firstHeader);
            FontTestSupport.AssertDisposed(firstStatus);
            FontTestSupport.AssertUsable(secondHeader);
            FontTestSupport.AssertUsable(secondStatus);
            AssertSharedFontsUsable();

            view.Dispose();

            FontTestSupport.AssertDisposed(secondHeader);
            FontTestSupport.AssertDisposed(secondStatus);
            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void AudioViewDisposeReleasesConstructorTitleFont()
    {
        AudioView view = new();
        try
        {
            Font title = ControlFont(Field<Label>(view, "_title"));
            Assert.False(FontTestSupport.IsSharedOrSystem(title));
            FontTestSupport.AssertUsable(title);

            view.Dispose();

            FontTestSupport.AssertDisposed(title);
            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void AudioViewSetDpiScaleReleasesThePreviousOwnedFonts()
    {
        AudioView view = new();
        try
        {
            view.SetDpiScale(1.5f);
            Font[] first = AudioFonts(view);
            foreach (Font font in first)
            {
                Assert.False(FontTestSupport.IsSharedOrSystem(font));
                FontTestSupport.AssertUsable(font);
            }

            view.SetDpiScale(2f);
            Font[] second = AudioFonts(view);
            foreach (Font font in first)
            {
                FontTestSupport.AssertDisposed(font);
            }

            foreach (Font font in second)
            {
                FontTestSupport.AssertUsable(font);
            }

            AssertSharedFontsUsable();

            view.Dispose();

            foreach (Font font in second)
            {
                FontTestSupport.AssertDisposed(font);
            }

            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void AudioViewSetDpiScaleWithSameScaleKeepsInstalledFonts()
    {
        AudioView view = new();
        try
        {
            view.SetDpiScale(1.5f);
            Font[] first = AudioFonts(view);

            // Equal-value Control.Font assignments are ignored, so the second call must keep the
            // installed owned instances instead of disposing them behind the controls.
            view.SetDpiScale(1.5f);
            Font[] second = AudioFonts(view);
            for (int index = 0; index < first.Length; index++)
            {
                Assert.Same(first[index], second[index]);
                FontTestSupport.AssertUsable(second[index]);
            }

            view.Dispose();

            foreach (Font font in first)
            {
                FontTestSupport.AssertDisposed(font);
            }

            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void AudioViewScaleOneKeepsSharedFontsAndOwnsTheTitle()
    {
        AudioView view = new();
        try
        {
            Font title = ControlFont(Field<Label>(view, "_title"));
            Font details = ControlFont(Field<Label>(view, "_details"));
            Font source = ControlFont(Field<Label>(view, "_source"));
            Font status = ControlFont(Field<Label>(view, "_status"));
            Font play = ControlFont(Field<Button>(view, "_play"));
            Font export = ControlFont(Field<Button>(view, "_export"));

            view.SetDpiScale(1f);

            Assert.Same(title, ControlFont(Field<Label>(view, "_title")));
            Assert.False(FontTestSupport.IsSharedOrSystem(title));
            Assert.Same(details, ControlFont(Field<Label>(view, "_details")));
            Assert.Same(source, ControlFont(Field<Label>(view, "_source")));
            Assert.Same(status, ControlFont(Field<Label>(view, "_status")));
            Assert.Same(export, ControlFont(Field<Button>(view, "_export")));
            Assert.Same(BrowserVisual.Ui, export);
            Assert.True(FontTestSupport.IsSharedOrSystem(details));
            Assert.True(FontTestSupport.IsSharedOrSystem(source));
            Assert.True(FontTestSupport.IsSharedOrSystem(status));

            // The play button starts with BrowserVisual.Ui; scale 1 installs its distinct
            // semibold font, so that replacement becomes owned.
            Font playAtOne = ControlFont(Field<Button>(view, "_play"));
            Assert.NotSame(play, playAtOne);
            Assert.False(FontTestSupport.IsSharedOrSystem(playAtOne));

            view.Dispose();

            FontTestSupport.AssertDisposed(title);
            FontTestSupport.AssertDisposed(playAtOne);
            FontTestSupport.AssertUsable(details);
            FontTestSupport.AssertUsable(source);
            FontTestSupport.AssertUsable(status);
            FontTestSupport.AssertUsable(export);
            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void SkeletonViewDisposeReleasesConstructorFonts()
    {
        SkeletonView view = new();
        try
        {
            Font title = ControlFont(Field<Label>(view, "_title"));
            Font filter = ControlFont(Field<TextBox>(view, "_boneFilter"));
            DataGridView bones = Field<DataGridView>(view, "_bones");
            Font header = HeaderFont(bones);
            Font mono = Assert.IsType<Font>(bones.Columns[0].DefaultCellStyle.Font);

            Assert.False(FontTestSupport.IsSharedOrSystem(title));
            Assert.Same(BrowserVisual.Row, filter);
            Assert.False(FontTestSupport.IsSharedOrSystem(header));
            Assert.Same(BrowserVisual.MonoSmall, mono);

            view.Dispose();

            FontTestSupport.AssertDisposed(title);
            FontTestSupport.AssertDisposed(header);
            FontTestSupport.AssertUsable(filter);
            FontTestSupport.AssertUsable(mono);
            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void SkeletonViewSetDpiScaleReleasesThePreviousOwnedFonts()
    {
        SkeletonView view = new();
        try
        {
            DataGridView bones = Field<DataGridView>(view, "_bones");
            Font initialTitle = ControlFont(Field<Label>(view, "_title"));
            Font initialHeader = HeaderFont(bones);
            Font mono = Assert.IsType<Font>(bones.Columns[0].DefaultCellStyle.Font);

            view.SetDpiScale(1.5f);
            Font firstTitle = ControlFont(Field<Label>(view, "_title"));
            Font firstFilter = ControlFont(Field<TextBox>(view, "_boneFilter"));
            Font firstHeader = HeaderFont(bones);
            Assert.NotSame(initialTitle, firstTitle);
            Assert.NotSame(initialHeader, firstHeader);
            Assert.False(FontTestSupport.IsSharedOrSystem(firstFilter));
            FontTestSupport.AssertDisposed(initialTitle);
            FontTestSupport.AssertDisposed(initialHeader);
            Assert.Same(mono, bones.Columns[0].DefaultCellStyle.Font);

            view.SetDpiScale(2f);
            Font secondTitle = ControlFont(Field<Label>(view, "_title"));
            Font secondFilter = ControlFont(Field<TextBox>(view, "_boneFilter"));
            Font secondHeader = HeaderFont(bones);
            FontTestSupport.AssertDisposed(firstTitle);
            FontTestSupport.AssertDisposed(firstFilter);
            FontTestSupport.AssertDisposed(firstHeader);
            FontTestSupport.AssertUsable(secondTitle);
            FontTestSupport.AssertUsable(secondFilter);
            FontTestSupport.AssertUsable(secondHeader);
            AssertSharedFontsUsable();

            view.Dispose();

            FontTestSupport.AssertDisposed(secondTitle);
            FontTestSupport.AssertDisposed(secondFilter);
            FontTestSupport.AssertDisposed(secondHeader);
            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void SkeletonViewSetDpiScaleWithSameScaleKeepsInstalledFonts()
    {
        SkeletonView view = new();
        try
        {
            DataGridView bones = Field<DataGridView>(view, "_bones");
            Font title = ControlFont(Field<Label>(view, "_title"));
            Font filter = ControlFont(Field<TextBox>(view, "_boneFilter"));
            Font header = HeaderFont(bones);

            // The constructor fonts already match scale 1; replacing them with equal-value
            // instances must keep the installed instances, including the shared filter font.
            view.SetDpiScale(1f);
            Assert.Same(title, ControlFont(Field<Label>(view, "_title")));
            Assert.Same(filter, ControlFont(Field<TextBox>(view, "_boneFilter")));
            Assert.Same(header, HeaderFont(bones));
            Assert.Same(BrowserVisual.Row, filter);

            view.SetDpiScale(1f);
            Assert.Same(title, ControlFont(Field<Label>(view, "_title")));
            Assert.Same(filter, ControlFont(Field<TextBox>(view, "_boneFilter")));
            Assert.Same(header, HeaderFont(bones));
            FontTestSupport.AssertUsable(title);
            FontTestSupport.AssertUsable(header);
            AssertSharedFontsUsable();

            view.Dispose();

            FontTestSupport.AssertDisposed(title);
            FontTestSupport.AssertDisposed(header);
            FontTestSupport.AssertUsable(filter);
            AssertSharedFontsUsable();
        }
        finally
        {
            if (!view.IsDisposed)
            {
                view.Dispose();
            }
        }
    }

    [Fact]
    public void BrowserFormUsesSharedUiAndArrowFonts()
    {
        using OwnerSynchronizationContext owner = new();
        BrowserForm form = new(initialProfile: null, autoLoad: false, saveSettings: false);
        try
        {
            Assert.Same(BrowserVisual.Ui, form.Font);
            Button back = Field<Button>(form, "_back");
            Button forward = Field<Button>(form, "_forward");
            Assert.Same(BrowserVisual.Arrow, back.Font);
            Assert.Same(BrowserVisual.Arrow, forward.Font);
        }
        finally
        {
            form.Dispose();
        }

        FontTestSupport.AssertUsable(BrowserVisual.Ui);
        FontTestSupport.AssertUsable(BrowserVisual.Arrow);
    }

    private static Font[] AudioFonts(AudioView view) =>
    [
        ControlFont(Field<Label>(view, "_title")),
        ControlFont(Field<Label>(view, "_details")),
        ControlFont(Field<Label>(view, "_source")),
        ControlFont(Field<Label>(view, "_status")),
        ControlFont(Field<Button>(view, "_play")),
        ControlFont(Field<Button>(view, "_export")),
    ];

    private static void AssertSharedFontsUsable()
    {
        foreach (Font shared in FontTestSupport.SharedFonts)
        {
            FontTestSupport.AssertUsable(shared);
        }
    }

    private static Font HeaderFont(DataGridView bones) =>
        bones.ColumnHeadersDefaultCellStyle.Font
        ?? throw new InvalidOperationException("bone header font was not configured.");

    private static Font ControlFont(Control control) =>
        control.Font ?? throw new InvalidOperationException("control font was not available.");

    private static AssetEntry Entry() => new(
        @"C:\game\DATAS\A.DPC",
        @"C:\game\DATAS\A.DPC",
        false,
        new DpcEntry(1, AssetClass.Skin, 0, 0, 0, 0, 0, 0, 0),
        null,
        null);

    private static T Field<T>(object target, string name)
    {
        FieldInfo info = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{name} not found.");
        object? value = info.GetValue(target);
        return value is T typed
            ? typed
            : throw new InvalidOperationException($"{name} was not a {typeof(T).Name}.");
    }
}
