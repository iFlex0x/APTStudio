// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class SkinPartViewTests
{
    [Fact]
    public void BindingStripFitsTheActionButtonsForBoundAndRootZeroSkins()
    {
        using SkinPartView view = new() { Size = new Size(960, 600) };
        view.CreateControl();

        SetSkin(
            view,
            "0x84316AA817823056",
            "HUG · 14 parts",
            "skeleton 0xC81A1F5B0C7D7DBB",
            0xC81A1F5B0C7D7DBB);

        Button open = FindButton(view, "Open Skeleton");
        Button pose = FindButton(view, "Pose skin");
        FlowLayoutPanel strip = (FlowLayoutPanel)open.Parent!;

        Assert.True(open.Enabled);
        Assert.True(pose.Enabled);
        Assert.Equal(26, open.Height);
        Assert.Equal(26, pose.Height);
        Assert.True(open.Bottom <= strip.ClientSize.Height, HeightSummary(strip, open, pose));
        Assert.True(pose.Bottom <= strip.ClientSize.Height, HeightSummary(strip, open, pose));

        SetSkin(
            view,
            "0x273234AA43A754AA1",
            "HUG · 14 parts",
            "No explicit skeleton binding",
            0);

        Assert.False(open.Enabled);
        Assert.False(pose.Enabled);
        Assert.True(open.Bottom <= strip.ClientSize.Height, HeightSummary(strip, open, pose));
    }

    [Fact]
    public void BindingStripMinimumMatchesTheUnscaledButtonFloor()
    {
        using SkinPartView view = new() { Size = new Size(960, 600) };
        view.CreateControl();
        ApplySkin(
            view,
            "0x84316AA817823056",
            "HUG · 14 parts",
            "skeleton 0xC81A1F5B0C7D7DBB",
            0xC81A1F5B0C7D7DBB);

        Button open = FindButton(view, "Open Skeleton");
        FlowLayoutPanel strip = (FlowLayoutPanel)(open.Parent
            ?? throw new InvalidOperationException("binding strip not found."));
        int expectedFloor =
            BrowserButtons.Height + strip.Padding.Vertical + open.Margin.Top;

        Assert.Equal(0, strip.MinimumSize.Width);
        Assert.Equal(expectedFloor, strip.MinimumSize.Height);
    }

    [Theory]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    public void BindingStripKeepsItsMinimumFloorOnAShownFormAtScaledSizes(float scale)
    {
        ThumbnailTestSupport.RunSta(
            () =>
            {
                using Form form = new()
                {
                    AutoScaleMode = AutoScaleMode.None,
                    StartPosition = FormStartPosition.Manual,
                    Size = new Size(960, 600),
                };
                using SkinPartView view = new() { Dock = DockStyle.Fill };
                form.Controls.Add(view);
                form.Scale(new SizeF(scale, scale));
                form.Show();
                try
                {
                    ApplySkin(
                        view,
                        "0x84316AA817823056",
                        "HUG · 14 parts",
                        "skeleton 0xC81A1F5B0C7D7DBB",
                        0xC81A1F5B0C7D7DBB);
                    ApplySkin(
                        view,
                        "0x273234AA43A754AA1",
                        "HUG · 14 parts",
                        "No explicit skeleton binding",
                        0);

                    Button open = FindButton(view, "Open Skeleton");
                    Button pose = FindButton(view, "Pose skin");
                    FlowLayoutPanel strip = (FlowLayoutPanel)(open.Parent
                        ?? throw new InvalidOperationException("binding strip not found."));
                    TableLayoutPanel layout = (TableLayoutPanel)(strip.Parent
                        ?? throw new InvalidOperationException("layout not found."));
                    int requiredHeight =
                        open.Height + strip.Padding.Vertical + open.Margin.Top;
                    Assert.Equal(0, strip.MinimumSize.Width);
                    Assert.True(
                        strip.MinimumSize.Height > 0,
                        HeightSummary(strip, open, pose));
                    Assert.True(
                        strip.MinimumSize.Height > BrowserButtons.Height,
                        $"scale {scale}: minimum did not grow with the scaled form; "
                        + HeightSummary(strip, open, pose));
                    Assert.True(
                        strip.Height >= strip.MinimumSize.Height,
                        HeightSummary(strip, open, pose));
                    Assert.True(
                        strip.MinimumSize.Height >= requiredHeight,
                        HeightSummary(strip, open, pose));
                    Assert.True(
                        strip.ClientSize.Height >= requiredHeight,
                        $"scale {scale}: strip is shorter than required {requiredHeight}; "
                        + HeightSummary(strip, open, pose));
                    Assert.True(
                        open.Bottom <= strip.ClientSize.Height,
                        HeightSummary(strip, open, pose));
                    Assert.True(
                        pose.Bottom <= strip.ClientSize.Height,
                        HeightSummary(strip, open, pose));
                    Assert.Equal(SizeType.AutoSize, layout.RowStyles[1].SizeType);
                }
                finally
                {
                    form.Close();
                }
            },
            "scaled SkinPartView layout");
    }

    private static void SetSkin(
        SkinPartView view,
        string title,
        string subtitle,
        string binding,
        ulong root)
    {
        ApplySkin(view, title, subtitle, binding, root);
        for (int pass = 0; pass < 3; pass++)
        {
            view.PerformLayout();
            foreach (Control child in view.Controls)
            {
                child.PerformLayout();
                foreach (Control nested in child.Controls)
                {
                    nested.PerformLayout();
                }
            }
        }
    }

    private static void ApplySkin(
        SkinPartView view,
        string title,
        string subtitle,
        string binding,
        ulong root)
    {
        view.SetSkin(
            title,
            subtitle,
            binding,
            root,
            Array.Empty<SkinPartDisplay>(),
            0,
            "");
    }

    private static Button FindButton(Control root, string text)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Button button && button.Text == text)
            {
                return button;
            }

            Button? nested = FindButtonOrNull(child, text);
            if (nested is not null)
            {
                return nested;
            }
        }

        throw new InvalidOperationException($"{text} not found.");
    }

    private static Button? FindButtonOrNull(Control root, string text)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Button button && button.Text == text)
            {
                return button;
            }

            Button? nested = FindButtonOrNull(child, text);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static string HeightSummary(Control strip, params Control[] buttons) =>
        $"strip {strip.ClientSize.Height}px, minimum {strip.MinimumSize.Height}px, "
        + $"padding {strip.Padding}, DPI {strip.DeviceDpi}; "
        + string.Join(", ", buttons.Select(button =>
            $"{button.Text} height {button.Height}px, margin {button.Margin}, "
            + $"bottom {button.Bottom}px"));
}
