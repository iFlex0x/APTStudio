// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal readonly record struct AssetGallery(int Width, int Height, int TileWidth, int TileHeight, int Count)
{
    internal int Columns => Math.Max(1, Width / Math.Max(1, TileWidth));
    internal int TotalRows => (Count + Columns - 1) / Columns;
    internal int MaximumScroll => Math.Max(0, TotalRows * TileHeight - Height);

    internal (int First, int Last) Visible(int scroll)
    {
        if (Count == 0)
        {
            return (0, -1);
        }

        int safeScroll = Math.Clamp(scroll, 0, MaximumScroll);
        int first = Math.Min(
            Count - 1, safeScroll / TileHeight * Columns);
        int last = Math.Min(
            Count - 1, (safeScroll + Math.Max(0, Height - 1)) / TileHeight * Columns + Columns - 1);
        return (first, Math.Max(first, last));
    }

    internal int Hit(Point point, int scroll)
    {
        int column = point.X / TileWidth;
        if (point.X < 0 || point.X >= Width || column >= Columns || point.Y < 0 || scroll < 0)
        {
            return -1;
        }

        int index = (point.Y + scroll) / TileHeight * Columns + column;
        return index < Count ? index : -1;
    }

    internal Rectangle Bounds(int index, int scroll) =>
        new(index % Columns * TileWidth, index / Columns * TileHeight - scroll, TileWidth, TileHeight);
}

internal sealed class AssetGalleryView : Control
{
    private const int AutomaticRecoveryBudget = 1;

    private readonly ExplorerAppearance _appearance;
    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right };
    private readonly Dictionary<TextureEntry, int> _images = new();
    private readonly SortedSet<int> _selected = [];
    private readonly Func<TextureEntry, Bitmap?> _decodeThumbnail;
    private ResearchAsset[] _rows = [];
    private ThumbnailCache? _cache;
    private ImageList? _imageList;
    private int _scrollY;
    private int _wheelRemainder;
    private int _anchor = -1;
    private int _tileSize;
    private int _lastFirst = -1;
    private int _lastLast = -2;
    private ThumbnailFault? _fault;
    private int _recoveryGeneration = -1;
    private int _recoveryAttempts;
    private bool _recoveryPending;
    private ThumbnailFault? _recoveryFault;

    internal event Action<string>? Status;
    internal int RetainedThumbnailCountForTest => _images.Count;

    internal AssetGalleryView(ExplorerAppearance appearance, int tileSize)
        : this(appearance, tileSize, decodeThumbnail: null)
    {
    }

    internal AssetGalleryView(
        ExplorerAppearance appearance,
        int tileSize,
        Func<TextureEntry, Bitmap?>? decodeThumbnail)
    {
        _appearance = appearance;
        _decodeThumbnail = decodeThumbnail ?? ReadThumb;
        _tileSize = Math.Max(80, tileSize);
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint,
            true);
        BackColor = appearance.Content;
        _scroll.Scroll += (_, e) => ScrollTo(e.NewValue);
        Controls.Add(_scroll);
    }

    internal ResearchAsset? Selected { get; private set; }
    internal int SelectionCount => _selected.Count;
    internal ResearchAsset[] SelectedRows => _selected.Select(index => _rows[index]).ToArray();
    internal int ScrollPosition => _scrollY;
    internal event Action<ResearchAsset?>? SelectionChanged;
    internal event Action? OpenRequested;
    internal int TileSize => _tileSize;
    internal int TileWidth => LogicalToDeviceUnits(_tileSize);
    internal int TileHeight => LogicalToDeviceUnits(_tileSize + 30);

    internal void SetTileSize(int size)
    {
        _tileSize = Math.Max(80, size);
        ResetImages();
        ApplyScroll();
        Invalidate();
    }

    internal void SetRows(
        ResearchAsset[] rows, ResearchAsset? preferred, IReadOnlySet<ResearchAsset>? selection = null)
    {
        bool changed = !ReferenceEquals(_rows, rows);
        _rows = rows;
        _selected.Clear();
        _anchor = preferred is { } target ? Array.IndexOf(rows, target) : -1;
        if (_anchor >= 0)
        {
            _selected.Add(_anchor);
        }

        if (selection is { Count: > 1 })
        {
            for (int index = 0; index < rows.Length; index++)
            {
                if (selection.Contains(rows[index]))
                {
                    _selected.Add(index);
                }
            }
        }

        Selected = _anchor >= 0 ? rows[_anchor] : null;
        if (changed)
        {
            _scrollY = 0;
            ResetImages();
        }

        ApplyScroll();
        if (_anchor >= 0)
        {
            EnsureVisible(_anchor);
        }

        Invalidate();
        SelectionChanged?.Invoke(Selected);
        QueueThumbnails();
    }

    internal void Redraw() => Invalidate();

    private AssetGallery Geometry => new(
        Math.Max(0, ClientSize.Width - _scroll.Width), ClientSize.Height,
        TileWidth, TileHeight, _rows.Length);

    private void ApplyScroll()
    {
        AssetGallery geometry = Geometry;
        _scroll.Visible = geometry.MaximumScroll > 0;
        int page = Math.Max(1, ClientSize.Height);
        _scroll.Maximum = geometry.MaximumScroll + page - 1;
        _scroll.LargeChange = page;
        _scroll.SmallChange = LogicalToDeviceUnits(24);
        _scroll.Value = Math.Clamp(_scrollY, 0, geometry.MaximumScroll);
        _scrollY = _scroll.Value;
    }

    private void ResetImages()
    {
        _imageList?.Dispose();
        _imageList = null;
        _images.Clear();
        _fault = null;
        _recoveryGeneration = -1;
        _recoveryAttempts = 0;
        _recoveryPending = false;
        _recoveryFault = null;
        _cache?.Reset();
        _lastFirst = -1;
        _lastLast = -2;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        AssetGallery geometry = Geometry;
        if (_rows.Length == 0)
        {
            TextRenderer.DrawText(e.Graphics, "No matching assets.", Font, ClientRectangle,
                _appearance.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        (int first, int last) = geometry.Visible(_scrollY);
        using SolidBrush selected = new(Theme.Selection);
        for (int index = first; index <= last; index++)
        {
            ResearchAsset row = _rows[index];
            Rectangle tile = Rectangle.Inflate(geometry.Bounds(index, _scrollY), -3, -3);
            bool selectedTile = _selected.Contains(index);
            if (selectedTile)
            {
                e.Graphics.FillRectangle(selected, tile);
            }

            if (row.Texture is { } texture && _images.TryGetValue(texture, out int image)
                && _imageList is { } images && image < images.Images.Count)
            {
                Rectangle target = ImageBounds(tile);
                images.Draw(e.Graphics, target.X, target.Y, target.Width, target.Height, image);
            }

            string label = row.HashText;
            TextRenderer.DrawText(
                e.Graphics, label, Font,
                new Rectangle(tile.X + 2, tile.Bottom - LogicalToDeviceUnits(23), Math.Max(0, tile.Width - 4), LogicalToDeviceUnits(22)),
                selectedTile ? Theme.SelectionText : _appearance.Ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (row == Selected && Focused)
            {
                ControlPaint.DrawFocusRectangle(
                    e.Graphics, tile, Theme.SelectionText, Theme.Selection);
            }
        }
    }

    private Rectangle ImageBounds(Rectangle tile)
    {
        int edge = Math.Max(1, tile.Width - LogicalToDeviceUnits(14));
        int imageHeight = Math.Max(1, tile.Height - LogicalToDeviceUnits(34));
        return new Rectangle(tile.X + (tile.Width - edge) / 2, tile.Y + LogicalToDeviceUnits(4),
            edge, imageHeight);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        int index = Geometry.Hit(e.Location, _scrollY);
        if (index < 0)
        {
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            Select(index, ModifierKeys);
        }
        else if (e.Button == MouseButtons.Right && !_selected.Contains(index))
        {
            Select(index, Keys.None);
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        int index = Geometry.Hit(e.Location, _scrollY);
        if (e.Button == MouseButtons.Left && index >= 0 && ModifierKeys == Keys.None)
        {
            OpenRequested?.Invoke();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int lines = SystemInformation.MouseWheelScrollLines;
        if (lines != 0)
        {
            int step = lines < 0 ? ClientSize.Height : lines * _scroll.SmallChange;
            int movement = e.Delta * step + _wheelRemainder;
            _wheelRemainder = movement % SystemInformation.MouseWheelScrollDelta;
            ScrollTo(_scrollY - movement / SystemInformation.MouseWheelScrollDelta);
        }

        base.OnMouseWheel(e);
    }

    protected override void OnResize(EventArgs e)
    {
        ApplyScroll();
        Invalidate();
        QueueThumbnails();
        base.OnResize(e);
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down ||
        base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int index = Selected is { } selected ? Array.IndexOf(_rows, selected) : -1;
        int delta = e.KeyCode switch
        {
            Keys.Left => -1,
            Keys.Right => 1,
            Keys.Up => -Geometry.Columns,
            Keys.Down => Geometry.Columns,
            _ => 0,
        };
        if (delta != 0 && _rows.Length > 0)
        {
            index = Math.Clamp(index < 0 ? 0 : index + delta, 0, _rows.Length - 1);
            Select(index, e.Modifiers);
            EnsureVisible(index);
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    private void Select(int index, Keys modifiers)
    {
        bool extend = (modifiers & Keys.Shift) != 0;
        bool toggle = (modifiers & Keys.Control) != 0;
        if (!toggle)
        {
            _selected.Clear();
        }

        if (extend && _anchor >= 0)
        {
            for (int item = Math.Min(_anchor, index); item <= Math.Max(_anchor, index); item++)
            {
                _selected.Add(item);
            }
        }
        else
        {
            _anchor = index;
            if (!toggle || !_selected.Remove(index))
            {
                _selected.Add(index);
            }
        }

        Selected = _selected.Contains(index) ? _rows[index]
            : _selected.Count > 0 ? _rows[_selected.Min] : null;
        SelectionChanged?.Invoke(Selected);
        Invalidate();
    }

    private void EnsureVisible(int index)
    {
        AssetGallery geometry = Geometry;
        Rectangle bounds = geometry.Bounds(index, 0);
        int position = Math.Min(_scrollY, bounds.Top);
        ScrollTo(Math.Max(position, bounds.Bottom - ClientSize.Height));
    }

    internal void ScrollTo(int position)
    {
        int value = Math.Clamp(position, 0, Geometry.MaximumScroll);
        if (_scrollY == value)
        {
            return;
        }

        _scrollY = _scroll.Value = value;
        Invalidate();
        QueueThumbnails();
    }

    private void QueueThumbnails()
    {
        if (_fault is not null && TryAutomaticRecovery())
        {
            _fault = null;
            _recoveryPending = false;
            _lastFirst = -1;
            _lastLast = -2;
        }

        AssetGallery geometry = Geometry;
        (int first, int last) = geometry.Visible(_scrollY);
        if (first == _lastFirst && last == _lastLast)
        {
            return;
        }

        _lastFirst = first;
        _lastLast = last;
        _cache ??= CreateCache();
        TextureEntry[] visible = _rows[Math.Max(0, first)..Math.Max(0, last + 1)]
            .Select(row => row.Texture).OfType<TextureEntry>().ToArray();
        _cache.SetVisible(visible);
        Publish();
    }

    private ThumbnailCache CreateCache()
    {
        ThumbnailCache cache = new(_decodeThumbnail);
        cache.ThumbnailReady += (_, _) => Publish();
        cache.Faulted += (_, fault) =>
        {
            if (IsDisposed || ReferenceEquals(_fault, fault))
            {
                return;
            }

            if (fault.Generation != _recoveryGeneration)
            {
                _recoveryGeneration = fault.Generation;
                _recoveryAttempts = 0;
            }

            _fault = fault;
            if (_recoveryAttempts >= AutomaticRecoveryBudget)
            {
                Status?.Invoke(
                    $"{fault.Message} Automatic recovery is exhausted; rescan the game to retry.");
                return;
            }

            Status?.Invoke($"{fault.Message} Thumbnails will retry after the worker exits.");
            if (!_recoveryPending || !ReferenceEquals(_recoveryFault, fault))
            {
                _recoveryPending = true;
                _recoveryFault = fault;
                _ = RecoverAsync(cache, fault);
            }
        };
        cache.Recovered += (_, _) =>
        {
            _fault = null;
            _recoveryPending = false;
            _recoveryFault = null;
            Status?.Invoke("Texture thumbnails recovered.");
            _lastFirst = -1;
            _lastLast = -2;
            QueueThumbnails();
        };
        return cache;
    }

    private async Task RecoverAsync(ThumbnailCache cache, ThumbnailFault fault)
    {
        await cache.WorkerCompletion.ConfigureAwait(false);
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                // The pending flag and fault ownership are owner-thread affine.
                // Ignore a continuation whose fault was superseded while the
                // worker was exiting.
                if (!ReferenceEquals(_recoveryFault, fault))
                {
                    return;
                }

                _recoveryPending = false;
                _recoveryFault = null;
                if (IsDisposed
                    || !ReferenceEquals(_fault, fault)
                    || !TryAutomaticRecovery())
                {
                    return;
                }

                _fault = null;
                _lastFirst = -1;
                _lastLast = -2;
                QueueThumbnails();
            });
        }
        catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    private bool TryAutomaticRecovery()
    {
        if (_recoveryAttempts >= AutomaticRecoveryBudget
            || _cache is not { } cache
            || !cache.TryRecover())
        {
            return false;
        }

        _recoveryAttempts++;
        return true;
    }

    private void Publish()
    {
        if (_cache is null || IsDisposed)
        {
            return;
        }

        AssetGallery geometry = Geometry;
        (int first, int last) = geometry.Visible(_scrollY);
        // Bound presentation copies by the visible window. The producer cache has its own
        // eviction; the gallery ImageList previously kept every tile ever scrolled past.
        int visible = Math.Max(1, last - first + 1);
        int limit = Math.Max(96, visible * 4);
        if (_images.Count > limit)
        {
            _imageList?.Dispose();
            _imageList = null;
            _images.Clear();
            Invalidate();
        }

        for (int index = Math.Max(0, first); index <= last; index++)
        {
            ResearchAsset row = _rows[index];
            if (row.Texture is not { } texture || _images.ContainsKey(texture))
            {
                continue;
            }

            _imageList ??= new ImageList
            {
                ColorDepth = ColorDepth.Depth32Bit,
                ImageSize = new Size(
                    Math.Max(1, TileWidth - LogicalToDeviceUnits(14)),
                    Math.Max(1, TileHeight - LogicalToDeviceUnits(34))),
            };
            _ = _imageList.Handle;
            if (ThumbnailImages.TryAdd(
                _imageList, _images, texture,
                _cache.GetCached(texture), _cache.Placeholder))
            {
                Invalidate(geometry.Bounds(index, _scrollY));
            }
        }
    }

    private static Bitmap ReadThumb(TextureEntry texture) =>
        TextureThumbnails.Produce(texture, 192, 144);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cache?.Dispose();
            _imageList?.Dispose();
        }

        base.Dispose(disposing);
    }
}
