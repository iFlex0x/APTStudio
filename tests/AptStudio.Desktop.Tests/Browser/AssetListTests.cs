// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Reflection;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class AssetListTests
{
    [Fact]
    public void AssetListNeverDisposesTheProviderBitmap()
    {
        using Bitmap providerBitmap = new(32, 32);
        using AssetList list = new() { Size = new Size(500, 240) };
        list.ThumbnailProvider = _ => providerBitmap;
        list.SetRows([Row("a"), Row("b")], null);
        using Bitmap surface = new(500, 240);
        using Graphics graphics = Graphics.FromImage(surface);
        PaintEventArgs args = new(graphics, new Rectangle(0, 0, 500, 240));
        MethodInfo paint = typeof(AssetList).GetMethod(
            "OnPaint", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("OnPaint not found.");

        paint.Invoke(list, [args]);

        ThumbnailTestSupport.AssertUsable(providerBitmap);
        list.Dispose();
        ThumbnailTestSupport.AssertUsable(providerBitmap);
    }

    [Fact]
    public void ArrowKeysMoveSelectionAndEnterRaisesOpen()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b"), Row("c")], null);
        list.SelectedIndex = 0;
        int opened = 0;
        list.OpenRequested += (_, _) => opened++;

        list.MoveSelection(1);
        Assert.Equal(1, list.SelectedIndex);

        list.ActivateSelected();
        Assert.Equal(1, opened);
    }

    [Fact]
    public void SetRowsKeepsSelectedKeyWhenPresent()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b")], null);
        list.SelectedIndex = 1;

        list.SetRows([Row("a"), Row("b"), Row("c")], "b");

        Assert.Equal(1, list.SelectedIndex);
        Assert.Equal("b", list.SelectedRow?.Key);
    }

    [Fact]
    public void MultiSelectKeepsKeysAcrossSetRows()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b"), Row("c")], "a", ["a", "c"]);

        Assert.Equal(new[] { "a", "c" }, list.SelectedKeys.OrderBy(key => key).ToArray());
        Assert.Equal("a", list.SelectedRow?.Key);

        list.SetRows([Row("c"), Row("a"), Row("b")], "a", ["a", "c"]);

        Assert.Equal(new[] { "a", "c" }, list.SelectedKeys.OrderBy(key => key).ToArray());
        Assert.Equal("a", list.SelectedRow?.Key);
        Assert.Equal(1, list.SelectedIndex);
    }

    [Fact]
    public void SortPreservesLiveSelectedKeys()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b"), Row("c")], "a", ["a", "c"]);

        list.SetRows([Row("c"), Row("b"), Row("a")], "a", list.SelectedKeys);

        Assert.Equal(new[] { "a", "c" }, list.SelectedKeys.OrderBy(key => key).ToArray());
        Assert.Equal("a", list.SelectedRow?.Key);
    }

    [Fact]
    public void SelectAllKeepsPreviewOwner()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b"), Row("c")], "b");

        list.SelectAll();

        Assert.Equal(3, list.SelectedKeys.Count);
        Assert.Equal("b", list.SelectedRow?.Key);
        Assert.Equal("b", list.CurrentKey);
    }

    [Fact]
    public void SelectedIndexUpdatesCurrentKey()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b"), Row("c")], null);

        list.SelectedIndex = 2;

        Assert.Equal("c", list.CurrentKey);
    }

    [Fact]
    public void TogglingCurrentSelectionOffAdvancesToARemainingSelectedRow()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b"), Row("c")], "b", ["b", "c"]);

        list.ToggleSelection(1);

        Assert.Equal(["c"], list.SelectedKeys.OrderBy(key => key).ToArray());
        Assert.Equal(["c"], list.SelectedRows.Select(row => row.Key).ToArray());
        Assert.Equal(2, list.SelectedIndex);
        Assert.Equal("c", list.SelectedRow?.Key);
        Assert.Equal("c", list.CurrentKey);
    }

    [Fact]
    public void TogglingCurrentSelectionOffAtTheEndAdvancesToAPreviousRow()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b"), Row("c")], "c", ["a", "c"]);

        list.ToggleSelection(2);

        Assert.Equal(["a"], list.SelectedKeys.OrderBy(key => key).ToArray());
        Assert.Equal(0, list.SelectedIndex);
        Assert.Equal("a", list.SelectedRow?.Key);
        Assert.Equal("a", list.CurrentKey);
    }

    [Fact]
    public void TogglingCurrentSelectionOffKeepsTheAdvancedFocusVisible()
    {
        using AssetList list = new() { Size = new Size(500, 240) };
        List<AssetRow> rows = [.. Enumerable.Range(0, 100).Select(index => Row($"row-{index}"))];
        list.SetRows(rows, "row-0", ["row-0", "row-50"]);
        Assert.Equal(0, list.TopIndex);

        list.ToggleSelection(0);

        Assert.Equal(50, list.SelectedIndex);
        Assert.True(list.TopIndex > 0);
    }

    [Fact]
    public void ShiftRangeAfterRemovingCurrentSelectionUsesTheAdvancedAnchor()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b"), Row("c"), Row("d")], "b", ["b", "c", "d"]);

        list.ToggleSelection(1);
        list.MoveSelection(1, extend: true);

        Assert.Equal(["c", "d"], list.SelectedKeys.OrderBy(key => key).ToArray());
    }

    [Fact]
    public void SpaceTogglesCurrentSelectionThroughTheKeyboardPath()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b")], "b", ["a", "b"]);

        InvokeKeyDown(list, Keys.Space);

        Assert.Equal(["a"], list.SelectedKeys.OrderBy(key => key).ToArray());
        Assert.Equal(0, list.SelectedIndex);
        Assert.Equal("a", list.CurrentKey);
    }

    [Fact]
    public void TogglingNonCurrentSelectionOffKeepsCurrentAndPaintsTheRowUnselected()
    {
        using AssetList list = new() { Size = new Size(500, 240) };
        list.SetRows([Row("a"), Row("b")], "b", ["a", "b"]);

        list.ToggleSelection(0);

        Assert.Equal(["b"], list.SelectedKeys.OrderBy(key => key).ToArray());
        Assert.Equal(["b"], list.SelectedRows.Select(row => row.Key).ToArray());
        Assert.Equal(1, list.SelectedIndex);
        Assert.Equal("b", list.SelectedRow?.Key);
        Assert.Equal("b", list.CurrentKey);
        Assert.Equal(Theme.Background, PaintPixel(list, 300, 10));
        Assert.Equal(Theme.Selection, PaintPixel(list, 300, list.RowHeight + 10));
    }

    [Fact]
    public void TogglingTheOnlySelectedRowClearsSelectionAndPaint()
    {
        using AssetList list = new() { Size = new Size(500, 240) };
        list.SetRows([Row("a"), Row("b")], "a");

        list.ToggleSelection(0);

        Assert.Empty(list.SelectedKeys);
        Assert.Empty(list.SelectedRows);
        Assert.Equal(-1, list.SelectedIndex);
        Assert.Null(list.SelectedRow);
        Assert.Null(list.CurrentKey);
        Assert.Equal(Theme.Background, PaintPixel(list, 300, 10));
    }

    [Fact]
    public void PaintSelectionDoesNotPromoteAnUnselectedFocusRow()
    {
        using AssetList list = new() { Size = new Size(500, 240) };
        list.SetRows([Row("a"), Row("b")], "a", ["a"]);
        SetPrivateField(list, "_selectedIndex", 1);

        Assert.Equal(Theme.Selection, PaintPixel(list, 300, 10));
        Assert.Equal(Theme.Background, PaintPixel(list, 300, list.RowHeight + 10));
    }

    [Fact]
    public void ClearingSelectionLeavesNoRowSelected()
    {
        using AssetList list = new();
        list.SetRows([Row("a"), Row("b")], null);
        list.SelectedIndex = 1;

        list.SelectedIndex = -1;

        Assert.Equal(-1, list.SelectedIndex);
        Assert.Null(list.SelectedRow);
        Assert.Null(list.CurrentKey);
        Assert.Empty(list.SelectedKeys);
    }

    [Fact]
    public void TopIndexScrollsWithoutNativeAutoScroll()
    {
        using AssetList list = new();
        List<AssetRow> rows = new();
        for (int index = 0; index < 100; index++)
        {
            rows.Add(Row($"row-{index}"));
        }

        list.SetRows(rows, null);
        list.TopIndex = 10;

        Assert.Equal(10, list.TopIndex);
        Assert.Equal("row-10", list.Rows[list.TopIndex].Key);
    }

    [Fact]
    public void ArrowKeysStayWithTheListInsteadOfMovingFocus()
    {
        using Form form = new() { Width = 600, Height = 320, ShowInTaskbar = false };
        using AssetList list = new() { Size = new Size(500, 240) };
        using Button next = new() { Left = 510, Text = "Next" };
        form.Controls.AddRange([list, next]);
        list.SetRows([Row("a"), Row("b"), Row("c")], null);
        list.SelectedIndex = 0;
        form.Show();
        Application.DoEvents();

        Assert.True(list.Focus());
        PostedInput.Key(list, Keys.Down);
        Application.DoEvents();

        Assert.Equal(1, list.SelectedIndex);
        Assert.Same(list, form.ActiveControl);
    }

    [Fact]
    public void ArrowModifiersAreTreatedAsInputKeys()
    {
        using AssetList list = new();

        Assert.True(IsInputKey(list, Keys.Down));
        Assert.True(IsInputKey(list, Keys.Up));
        Assert.True(IsInputKey(list, Keys.Down | Keys.Shift));
        Assert.False(IsInputKey(list, Keys.Tab));
        Assert.False(IsInputKey(list, Keys.Escape));
    }

    [Fact]
    public void ScrollBarTrackClickReachesTheEndOfALargeList()
    {
        using AssetList list = LargeList();
        list.SelectedIndex = 5;

        InvokeMouse(list, "OnMouseDown", 496, 696);

        Assert.Equal(235_394, list.TopIndex);
        Assert.Equal(5, list.SelectedIndex);
    }

    [Fact]
    public void ScrollBarThumbDragUsesSignedLongArithmetic()
    {
        using AssetList list = LargeList();
        list.SelectedIndex = 5;
        list.ScrollOffset = 7_061_840;

        InvokeMouse(list, "OnMouseDown", 496, 680);
        InvokeMouse(list, "OnMouseMove", 496, 280);

        Assert.Equal(2_858_364, list.ScrollOffset);
        Assert.Equal(5, list.SelectedIndex);
        InvokeMouse(list, "OnMouseUp", 496, 280);

        list.TopIndex = 0;
        InvokeMouse(list, "OnMouseDown", 496, 10);
        InvokeMouse(list, "OnMouseMove", 496, 410);

        Assert.Equal(4_203_476, list.ScrollOffset);
        Assert.Equal(5, list.SelectedIndex);
        InvokeMouse(list, "OnMouseUp", 496, 410);
    }

    [Fact]
    public void CaptureLossStopsScrollbarDragging()
    {
        using Form form = new() { Width = 600, Height = 760, ShowInTaskbar = false };
        using AssetList list = LargeList();
        using Button next = new() { Left = 510, Text = "Next" };
        form.Controls.AddRange([list, next]);
        form.Show();
        Application.DoEvents();

        InvokeMouse(list, "OnMouseDown", 496, 680);
        InvokeMouse(list, "OnMouseMove", 496, 600);
        int moved = list.ScrollOffset;
        Assert.NotEqual(0, moved);

        next.Capture = true;
        Application.DoEvents();
        InvokeMouse(list, "OnMouseMove", 496, 100);

        Assert.Equal(moved, list.ScrollOffset);

        next.Capture = false;
        int before = list.ScrollOffset;
        InvokeMouse(list, "OnMouseDown", 496, 300);
        InvokeMouse(list, "OnMouseMove", 496, 320);

        Assert.NotEqual(before, list.ScrollOffset);
        InvokeMouse(list, "OnMouseUp", 496, 320);
    }

    [Fact]
    public void AssetListRaisesVisibleRowsOncePerViewportChangeAndOnRefresh()
    {
        using AssetList list = new() { Size = new Size(500, 240) };
        List<IReadOnlyList<AssetRow>> raised = new();
        list.VisibleRowsChanged += rows => raised.Add(rows);
        List<AssetRow> rows = new();
        for (int index = 0; index < 10; index++)
        {
            rows.Add(Row($"row-{index}"));
        }

        list.SetRows(rows, null);

        Paint(list);
        Assert.Single(raised);
        Assert.Equal(
            ["row-0", "row-1", "row-2", "row-3", "row-4"],
            raised[0].Select(row => row.Key).ToArray());

        Paint(list);
        Assert.Single(raised);

        list.ScrollOffset = list.RowHeight;
        Paint(list);
        Assert.Equal(2, raised.Count);
        Assert.Equal("row-1", raised[1][0].Key);

        list.RefreshVisibleRows();
        Paint(list);
        Assert.Equal(3, raised.Count);
        Assert.Equal(
            raised[1].Select(row => row.Key).ToArray(),
            raised[2].Select(row => row.Key).ToArray());

        Paint(list);
        Assert.Equal(3, raised.Count);
    }

    private static AssetList LargeList()
    {
        AssetList list = new() { Size = new Size(500, 700) };
        list.SetRowHeight(30);
        list.SetRows(
            [.. Enumerable.Range(0, 235_418).Select(index => Row($"row-{index}"))],
            null);
        return list;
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

    private static Color PaintPixel(AssetList list, int x, int y)
    {
        using Bitmap surface = new(500, 240);
        using Graphics graphics = Graphics.FromImage(surface);
        PaintEventArgs args = new(graphics, new Rectangle(0, 0, 500, 240));
        MethodInfo paint = typeof(AssetList).GetMethod(
            "OnPaint", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("OnPaint not found.");
        paint.Invoke(list, [args]);
        return surface.GetPixel(x, y);
    }

    private static bool IsInputKey(Control control, Keys key)
    {
        MethodInfo info = typeof(Control).GetMethod(
            "IsInputKey", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("IsInputKey not found.");
        return (bool)info.Invoke(control, [key])!;
    }

    private static void InvokeKeyDown(Control control, Keys key)
    {
        MethodInfo info = typeof(AssetList).GetMethod(
            "OnKeyDown", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("OnKeyDown not found.");
        info.Invoke(control, [new KeyEventArgs(key)]);
    }

    private static void SetPrivateField(object target, string name, object? value)
    {
        FieldInfo field = target.GetType().GetField(
            name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"No field '{name}'.");
        field.SetValue(target, value);
    }

    private static void InvokeMouse(Control control, string method, int x, int y)
    {
        MethodInfo info = typeof(Control).GetMethod(
            method, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{method} not found.");
        info.Invoke(control, [new MouseEventArgs(MouseButtons.Left, 1, x, y, 0)]);
    }

    private static AssetRow Row(string key) => new(key, [key], key);
}
