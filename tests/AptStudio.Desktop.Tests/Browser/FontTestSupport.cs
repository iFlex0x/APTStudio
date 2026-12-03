// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

internal static class FontTestSupport
{
    public static readonly Font[] SharedFonts = typeof(BrowserVisual)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(Font))
        .Select(field => field.GetValue(null) as Font
            ?? throw new InvalidOperationException($"{field.Name} was not a font."))
        .ToArray();

    public static bool IsSharedOrSystem(Font font) =>
        ReferenceEquals(font, Control.DefaultFont)
        || SharedFonts.Any(shared => ReferenceEquals(shared, font));

    // GDI+ nulls the managed font's native pointer during Dispose even when the underlying
    // GDI object deletion fails. ToHfont therefore proves managed disposal only; actual GDI
    // handle counts, DPI and paint remain a manual Windows gate.
    public static void AssertUsable(Font font)
    {
        IntPtr handle = font.ToHfont();
        Assert.NotEqual(IntPtr.Zero, handle);
        Assert.True(DeleteObject(handle), "created font handle could not be deleted");
    }

    public static void AssertDisposed(Font font) =>
        Assert.Throws<ArgumentException>(() => font.ToHfont());

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
