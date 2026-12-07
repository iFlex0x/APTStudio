// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class ExplorerAppearance
{
    private sealed class StripTextRenderer(ExplorerAppearance colors) : ToolStripSystemRenderer
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            Color ink = e.Item.Enabled && !e.Item.Pressed ? colors.Ink : colors.Muted;
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, ink, e.TextFormat);
        }
    }

    private readonly bool _dark;

    internal ExplorerAppearance(bool dark)
    {
        _dark = dark;
        Theme.Use(dark);
        Chrome = Theme.Surface;
        Content = Theme.Background;
        Ink = Theme.Text;
        Muted = Theme.Muted;
    }

    internal Color Chrome { get; }
    internal Color Content { get; }
    internal Color Ink { get; }
    internal Color Muted { get; }
    internal static Color Canvas => Theme.Background;

    internal void Apply(Control control)
    {
        control.BackColor = control is ListView or TreeView or TextBox or ComboBox or TabPage
            ? Content : Chrome;
        control.ForeColor = Ink;
        if (_dark && control is ToolStrip strip)
        {
            strip.Renderer = new StripTextRenderer(this);
        }
    }

    internal void ApplyMenu(ToolStripDropDownItem menu)
    {
        Apply(menu.DropDown);
        foreach (ToolStripDropDownItem child in menu.DropDownItems.OfType<ToolStripDropDownItem>())
        {
            if (child.HasDropDownItems)
            {
                ApplyMenu(child);
            }
        }
    }

    internal ToolStrip Bar(params ToolStripItem[] items)
    {
        ToolStrip bar = new(items)
        {
            Dock = DockStyle.Top,
            GripStyle = ToolStripGripStyle.Hidden,
            Padding = new Padding(6, 0, 6, 0),
        };
        foreach (ToolStripItem item in items)
        {
            item.Margin = new Padding(1, 2, 1, 2);
            if (item is ToolStripButton or ToolStripDropDownButton)
            {
                item.Padding = new Padding(3, 0, 3, 0);
            }
        }

        Apply(bar);
        return bar;
    }

    internal ListView List(string name, params (string Name, int Width)[] columns) =>
        List<ListView>(name, columns);

    internal T List<T>(string name, params (string Name, int Width)[] columns)
        where T : ListView, new()
    {
        T list = new()
        {
            View = View.Details,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            AccessibleName = name,
        };
        Apply(list);
        foreach ((string label, int width) in columns)
        {
            list.Columns.Add(label, width);
        }

        return list;
    }

    internal static ToolStripButton Command(string title, Action action)
    {
        ToolStripButton button = new(title);
        button.Click += (_, _) => action();
        return button;
    }
}
