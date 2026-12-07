// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;

namespace AptStudio.Desktop.Browser;

internal static class BrowserVisual
{
    public static Color Faint => Theme.Muted;
    public static Color BorderStrong => Theme.Border;
    public static Color SurfaceHover => Theme.Surface;
    public static Color AccentDim => Theme.Selection;
    public static Color PrimaryText => Theme.Background;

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
            using Pen border = new(BorderStrong);
            e.Graphics.DrawRectangle(
                border, 0, 0, control.ClientSize.Width - 1, control.ClientSize.Height - 1);
        };
    }

    public static string EllipsizeMiddle(string text, Font font, int maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0)
        {
            return text;
        }

        int limit = Math.Max(0, maxWidth - 4);
        if (Measure(text, font) <= limit)
        {
            return text;
        }

        const string dots = "...";
        int dotsWidth = Measure(dots, font);
        if (dotsWidth >= limit)
        {
            return dots;
        }

        int budget = limit - dotsWidth;
        int suffix = TokenSuffix(text, font, Math.Max(3, budget * 2 / 3));
        if (suffix <= 0)
        {
            suffix = LongestSuffix(text, font, Math.Max(3, budget * 2 / 3));
        }
        int prefix = 0;
        while (suffix > 3)
        {
            prefix = LongestPrefix(
                text,
                font,
                budget - Measure(text[^suffix..], font),
                text.Length - suffix);
            if (prefix >= 3)
            {
                break;
            }

            suffix--;
        }

        suffix = Math.Clamp(suffix, 3, text.Length);
        prefix = LongestPrefix(
            text,
            font,
            budget - Measure(text[^suffix..], font),
            text.Length - suffix);
        if (prefix <= 0 || prefix + suffix >= text.Length)
        {
            return dots + text[^Math.Min(suffix, text.Length)..];
        }

        return text[..prefix] + dots + text[^suffix..];
    }

    private static int Measure(string text, Font font) =>
        string.IsNullOrEmpty(text)
            ? 0
            : TextRenderer.MeasureText(
                text,
                font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;

    private static int LongestPrefix(string text, Font font, int width, int limit)
    {
        int low = 0;
        int high = Math.Clamp(limit, 0, text.Length);
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (Measure(text[..middle], font) <= width)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    private static int TokenSuffix(string text, Font font, int width)
    {
        for (int index = 1; index < text.Length - 3; index++)
        {
            if (text[index - 1] != '_' || text[index] == '_')
            {
                continue;
            }

            string suffix = text[index..];
            if (Measure(suffix, font) <= width)
            {
                return suffix.Length;
            }
        }

        return 0;
    }

    private static int LongestSuffix(string text, Font font, int width)
    {
        int low = 0;
        int high = text.Length;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (Measure(text[^middle..], font) <= width)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }
}
