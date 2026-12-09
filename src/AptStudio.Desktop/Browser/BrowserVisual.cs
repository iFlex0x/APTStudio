// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;

namespace AptStudio.Desktop.Browser;

internal static class BrowserVisual
{
    // Shared GDI fonts live for the process; controls must not dispose them.
    public static readonly Font Ui = new("Segoe UI", 9f);
    public static readonly Font UiSmall = new("Segoe UI", 8.25f);
    public static readonly Font Title = new("Segoe UI Semibold", 11.25f);
    public static readonly Font MonoStrong = new("Consolas", 10.5f, FontStyle.Bold);
    public static readonly Font Section = new("Segoe UI", 7.5f);
    public static readonly Font Row = new("Segoe UI", 8.5f);
    public static readonly Font RowSmall = new("Segoe UI", 7.875f);
    public static readonly Font GridHeader = new("Segoe UI Semibold", 8.5f);
    public static readonly Font MonoSmall = new("Consolas", 8.5f);

    public const int ThumbnailSize = 34;

    public static void Frame(Control control)
    {
        control.Paint += (_, e) =>
        {
            using Pen border = new(Theme.Border);
            e.Graphics.DrawRectangle(
                border, 0, 0, control.ClientSize.Width - 1, control.ClientSize.Height - 1);
        };
    }
}
