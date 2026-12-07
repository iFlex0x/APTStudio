// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop;

/// <summary>
/// Process presentation palette shared by the explorer and its renderers.
/// <see cref="ExplorerAppearance"/> is the switch: constructing it selects the palette before
/// any control that reads these colors is built.
/// </summary>
internal static class Theme
{
    private sealed record Palette(
        Color Background,
        Color Surface,
        Color Text,
        Color Muted,
        Color Accent,
        Color Border,
        Color GridHeader,
        Color GridAlt,
        Color Selection,
        Color SelectionInactive,
        Color SelectionText,
        Color CheckerLight,
        Color CheckerDark,
        Color Error);

    private static readonly Palette Dark = new(
        Color.FromArgb(30, 30, 30),
        Color.FromArgb(37, 37, 38),
        Color.FromArgb(230, 230, 230),
        Color.FromArgb(150, 150, 150),
        Color.FromArgb(79, 195, 247),
        Color.FromArgb(60, 60, 60),
        Color.FromArgb(45, 45, 48),
        Color.FromArgb(34, 34, 34),
        Color.FromArgb(9, 71, 113),
        Color.FromArgb(55, 55, 61),
        Color.White,
        Color.FromArgb(56, 56, 56),
        Color.FromArgb(42, 42, 42),
        Color.FromArgb(224, 108, 117));

    private static readonly Palette Light = new(
        SystemColors.Window,
        SystemColors.Control,
        SystemColors.WindowText,
        SystemColors.GrayText,
        Color.FromArgb(0, 120, 180),
        SystemColors.ControlDark,
        SystemColors.Control,
        Color.FromArgb(248, 248, 248),
        SystemColors.Highlight,
        SystemColors.InactiveBorder,
        SystemColors.HighlightText,
        Color.FromArgb(224, 224, 224),
        Color.FromArgb(196, 196, 196),
        Color.FromArgb(176, 0, 32));

    private static Palette _current = Dark;

    public static Color Background => _current.Background;
    public static Color Surface => _current.Surface;
    public static Color Text => _current.Text;
    public static Color Muted => _current.Muted;
    public static Color Accent => _current.Accent;
    public static Color Border => _current.Border;
    public static Color GridHeader => _current.GridHeader;
    public static Color GridAlt => _current.GridAlt;
    public static Color Selection => _current.Selection;
    public static Color SelectionInactive => _current.SelectionInactive;
    public static Color SelectionText => _current.SelectionText;
    public static Color CheckerLight => _current.CheckerLight;
    public static Color CheckerDark => _current.CheckerDark;
    public static Color Error => _current.Error;

    public static Icon AppIcon { get; } = LoadAppIcon();

    internal static void Use(bool dark)
    {
        _current = dark ? Dark : Light;
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            return Icon.ExtractAssociatedIcon(Application.ExecutablePath)
                ?? SystemIcons.Application;
        }
        catch (ArgumentException)
        {
            return SystemIcons.Application;
        }
    }
}
