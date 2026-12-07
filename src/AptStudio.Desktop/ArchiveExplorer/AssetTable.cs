// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal enum AssetDisplay
{
    Details,
    InlineThumbnails,
    Gallery,
}

internal sealed class AssetTable : UserControl
{
    private const int AutomaticRecoveryBudget = 1;

    private enum ThumbnailFamily
    {
        Texture,
        Model,
        Material,
    }

    private sealed class NativeAssetList : ListView
    {
        internal void ResetImageMetrics() => RecreateHandle();
    }

    private sealed record Column(
        string Header,
        int Width,
        Func<ResearchAsset, string> Text,
        Func<ResearchAsset, IComparable> Key,
        HorizontalAlignment Align = HorizontalAlignment.Left);

    private readonly ExplorerAppearance _appearance;
    private readonly NativeAssetList _table;
    private readonly AssetGalleryView _gallery;
    private readonly Label _empty = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
    };
    private readonly Dictionary<TextureEntry, int> _imagesByTexture = new();
    private readonly Dictionary<AssetEntry, int> _imagesByModel = new();
    private readonly Dictionary<MaterialEntry, int> _imagesByMaterial = new();
    private readonly Func<TextureEntry, Bitmap?> _decodeThumbnail;
    private MeshBodyResolver _assetsForThumbnails = MeshBodyResolver.Empty;
    private readonly ContextMenuStrip _actions;
    private readonly ToolStripMenuItem _exportSelected;
    private AssetTypes _filter = AssetTypes.Texture;
    private ResearchAsset[] _rows = [];
    private Column[] _columns = [];
    private ThumbnailCache? _cache;
    private ModelThumbnailCache? _models;
    private MaterialThumbnailCache? _materialThumbnails;
    private ImageList? _images;
    private int _top = -1;
    private int _end = -1;
    private int _sort = -1;
    private bool _descending;
    private bool _binding;
    private bool _scheduled;
    private bool _hintRefreshScheduled;
    private AssetDisplay _display;
    private ThumbnailFault? _textureFault;
    private ThumbnailFault? _modelFault;
    private ThumbnailFault? _materialFault;
    private int _textureRecoveryGeneration = -1;
    private int _modelRecoveryGeneration = -1;
    private int _materialRecoveryGeneration = -1;
    private int _textureRecoveryAttempts;
    private int _modelRecoveryAttempts;
    private int _materialRecoveryAttempts;
    private bool _textureRecoveryPending;
    private bool _modelRecoveryPending;
    private bool _materialRecoveryPending;
    private ThumbnailFault? _textureRecoveryFault;
    private ThumbnailFault? _modelRecoveryFault;
    private ThumbnailFault? _materialRecoveryFault;

    internal AssetTable(ExplorerAppearance appearance)
        : this(appearance, decodeThumbnail: null)
    {
    }

    internal AssetTable(
        ExplorerAppearance appearance,
        Func<TextureEntry, Bitmap?>? decodeThumbnail)
    {
        _appearance = appearance;
        _decodeThumbnail = decodeThumbnail ?? ReadThumb;
        Dock = DockStyle.Fill;
        _table = appearance.List<NativeAssetList>("Asset list");
        _table.HeaderStyle = ColumnHeaderStyle.Clickable;
        _table.VirtualMode = true;
        _table.ShowItemToolTips = true;
        _table.RetrieveVirtualItem += (_, e) =>
        {
            if (e.ItemIndex < 0 || e.ItemIndex >= _rows.Length)
            {
                e.Item = new ListViewItem("");
                return;
            }

            ResearchAsset row = _rows[e.ItemIndex];
            e.Item = new ListViewItem(
                _columns.Select(column => column.Text(row)).ToArray(),
                ImageIndex(row))
            {
                ToolTipText = ThumbnailHint(row),
            };
        };
        _table.CacheVirtualItems += (_, _) => ScheduleInline();
        _table.Resize += (_, _) => ScheduleInline();
        _table.SelectedIndexChanged += (_, _) => PublishTableSelection();
        _table.VirtualItemsSelectionRangeChanged += (_, _) => PublishTableSelection();
        _table.ColumnClick += (_, e) =>
        {
            _descending = _sort == e.Column && !_descending;
            _sort = e.Column;
            ApplySort();
            ViewChanged?.Invoke();
        };
        _table.ItemActivate += (_, _) => ActivateRequested?.Invoke();

        _gallery = new AssetGalleryView(appearance, 128)
        {
            Dock = DockStyle.Fill,
            Visible = false,
        };
        _gallery.SelectionChanged += asset =>
        {
            if (!_binding)
            {
                Select(asset);
                SelectionSetChanged?.Invoke();
            }
        };
        _gallery.OpenRequested += () => ActivateRequested?.Invoke();
        _gallery.Status += text => Status?.Invoke(text);

        _actions = new ContextMenuStrip();
        appearance.Apply(_actions);
        _actions.Items.Add("Open preview in window", null, (_, _) => DetachRequested?.Invoke());
        _exportSelected = new ToolStripMenuItem(
            "Export selected…", null, (_, _) => ExportRequested?.Invoke(SelectedRows));
        _actions.Items.Add(_exportSelected);
        _actions.Items.Add("Copy asset hash", null, (_, _) =>
        {
            if (Selected is { } asset)
            {
                CopyRequested?.Invoke(asset);
            }
        });
        _actions.Items.Add("Go to archive", null, (_, _) =>
        {
            if (Selected is { } asset)
            {
                ArchiveRequested?.Invoke(asset.Path);
            }
        });
        _actions.Opening += (_, e) =>
        {
            e.Cancel = Selected is null;
            _exportSelected.Enabled = CanExport(SelectedRows);
        };
        _table.ContextMenuStrip = _gallery.ContextMenuStrip = _actions;

        _empty.BackColor = appearance.Content;
        _empty.ForeColor = appearance.Muted;
        Controls.AddRange([_empty, _gallery, _table]);
        SetRows([], null, "Open a game to browse its archive catalog.", AssetTypes.All);
    }

    internal ResearchAsset? Selected { get; private set; }

    internal int RowCount => _rows.Length;

    internal AssetDisplay Display => _display;
    internal event Action? ViewChanged;
    internal event Action<ResearchAsset?>? SelectionChanged;
    internal event Action? SelectionSetChanged;
    internal event Action? ActivateRequested;
    internal event Action? DetachRequested;
    internal event Action<string>? ArchiveRequested;
    internal event Action<ResearchAsset>? CopyRequested;
    internal event Action<IReadOnlyList<ResearchAsset>>? ExportRequested;
    internal event Action<string>? Status;

    internal ResearchAsset[] SelectedRows =>
        _display == AssetDisplay.Gallery
            ? _gallery.SelectedRows
            : _table.SelectedIndices.Cast<int>()
                .Where(index => index >= 0 && index < _rows.Length)
                .Select(index => _rows[index])
                .ToArray();

    internal int SelectionCount => _display == AssetDisplay.Gallery
        ? _gallery.SelectionCount : _table.SelectedIndices.Count;

    internal int ScrollPosition => _display == AssetDisplay.Gallery
        ? _gallery.ScrollPosition
        : _table.IsHandleCreated && _rows.Length > 0 ? _table.TopItem?.Index ?? 0 : 0;

    internal void RestoreScroll(int position)
    {
        if (_display == AssetDisplay.Gallery)
        {
            _gallery.ScrollTo(position);
        }
        else if (_table.IsHandleCreated && _rows.Length > 0)
        {
            _table.TopItem = _table.Items[Math.Clamp(position, 0, _rows.Length - 1)];
            ScheduleInline();
        }
    }

    internal int RetainedThumbnailCount =>
        _imagesByTexture.Count + _imagesByModel.Count + _imagesByMaterial.Count;

    internal MaterialThumbnailCache? MaterialThumbnailsForTest => _materialThumbnails;

    internal int MaterialVisibleCountForTest =>
        _materialThumbnails?.VisibleCountForTest ?? 0;

    internal void SetRows(
        ResearchAsset[] rows,
        ResearchAsset? preferred,
        string empty,
        AssetTypes filter,
        IReadOnlySet<ResearchAsset>? selection = null,
        bool requirePreferred = false)
    {
        bool changed = filter != _filter || !ReferenceEquals(rows, _rows);
        _filter = filter;
        if (changed || _columns.Length == 0)
        {
            ConfigureColumns();
        }

        if (changed)
        {
            _materialThumbnails?.ClearVisible();
            ResetImages();
        }

        _table.MultiSelect = _display != AssetDisplay.Gallery
            && filter is AssetTypes.Texture or AssetTypes.Audio;

        _binding = true;
        _rows = rows;
        ApplySortCore();
        ResearchAsset? target = preferred is { } value && Array.IndexOf(_rows, value) >= 0
            ? value
            : !requirePreferred && _rows.Length > 0 ? _rows[0] : null;
        _empty.Text = empty;
        _empty.Visible = _rows.Length == 0;
        _table.Visible = !_empty.Visible && _display != AssetDisplay.Gallery;
        _gallery.Visible = !_empty.Visible && _display == AssetDisplay.Gallery;
        _table.VirtualListSize = _rows.Length;
        _table.SelectedIndices.Clear();
        if (selection is { Count: > 1 } && _table.MultiSelect)
        {
            for (int index = 0; index < _rows.Length; index++)
            {
                if (selection.Contains(_rows[index]))
                {
                    _table.SelectedIndices.Add(index);
                }
            }
        }

        if (target is { } selected)
        {
            int index = Array.IndexOf(_rows, selected);
            _table.SelectedIndices.Add(index);
            if (_table.Visible && _table.IsHandleCreated)
            {
                _table.Items[index].Focused = true;
                _table.EnsureVisible(index);
            }
        }

        _top = _end = -1;
        if (_display == AssetDisplay.Gallery)
        {
            _gallery.SetRows(_rows, target, selection);
        }

        _binding = false;
        Select(target);
        if (_display != AssetDisplay.Gallery)
        {
            _cache?.ClearVisible();
            ScheduleInline();
        }
    }

    internal void SetDisplay(AssetDisplay display, int tileSize)
    {
        if (display == AssetDisplay.Gallery && _filter != AssetTypes.Texture)
        {
            display = AssetDisplay.Details;
        }
        else if (display == AssetDisplay.InlineThumbnails
            && _filter is not (AssetTypes.Texture or AssetTypes.Mesh or AssetTypes.Skin
                or AssetTypes.Material))
        {
            display = AssetDisplay.Details;
        }

        ResearchAsset? selected = Selected;
        HashSet<ResearchAsset> selection = SelectedRows.ToHashSet();
        int? scroll = _display != AssetDisplay.Gallery && display != AssetDisplay.Gallery
            ? ScrollPosition : null;
        bool clearInline = _display == AssetDisplay.InlineThumbnails;
        _display = display;
        if (display != AssetDisplay.InlineThumbnails)
        {
            _materialThumbnails?.ClearVisible();
        }

        _appearance.Apply(this);
        _table.MultiSelect = display != AssetDisplay.Gallery
            && _filter is AssetTypes.Texture or AssetTypes.Audio;
        _binding = true;
        ResetImages();
        if (clearInline && _table.IsHandleCreated)
        {
            _table.ResetImageMetrics();
        }

        _binding = false;
        _gallery.SetTileSize(tileSize);
        SetRows(_rows, selected, _empty.Text, _filter, selection, requirePreferred: selected is null);
        if (scroll is { } position)
        {
            RestoreScroll(position);
        }
    }

    internal void ResetThumbnails(
        MeshBodyResolver? meshBodies = null,
        Func<MaterialEntry, Action<string>, Bitmap?>? materialThumbnail = null)
    {
        ResetRecoveryState();
        _cache?.Reset();
        _assetsForThumbnails = meshBodies ?? MeshBodyResolver.Empty;
        if (_models is not null)
        {
            _models.SetCatalog(_assetsForThumbnails);
        }

        MaterialThumbnailCache? previous = _materialThumbnails;
        _materialThumbnails = null;
        previous?.Dispose();
        _materialThumbnails = materialThumbnail is null
            ? null
            : CreateMaterialCache(materialThumbnail);
        _gallery.Redraw();
        _top = _end = -1;
        ResetImages();
        ScheduleInline();
    }

    internal void FocusRows()
    {
        if (_display == AssetDisplay.Gallery)
        {
            _gallery.Focus();
        }
        else
        {
            _table.Focus();
        }
    }

    private void ConfigureColumns()
    {
        _columns = _filter switch
        {
            AssetTypes.Texture =>
            [
                new("Hash", 157, row => row.HashText, row => row.Hash),
                new("Archive", 135, row => row.Archive, row => row.Archive),
                new("Size", 108, row => row.Entry?.Bitmap is { } b ? $"{b.Width} × {b.Height}" : "—",
                    row => row.Entry?.Bitmap is { } b ? (long)b.Width * b.Height : 0),
                new("Format", 66, row => row.Entry?.Bitmap?.Format.DisplayName ?? "—",
                    row => row.Entry?.Bitmap?.Format.DisplayName ?? ""),
                new("Mips", 52, row => row.Entry?.Bitmap?.MipCount.ToString() ?? "—",
                    row => row.Entry?.Bitmap?.MipCount ?? 0, HorizontalAlignment.Right),
                new("Status", 90, row => row.Status, row => row.Status),
            ],
            AssetTypes.Material =>
            [
                new("Hash", 165, row => row.HashText, row => row.Hash),
                new("Archive", 145, row => row.Archive, row => row.Archive),
                new("Offset", 102, row => $"0x{row.Offset:X}", row => row.Offset),
                new("Bytes", 80, row => row.Material is { } m ? $"{m.TotalSize:N0}" : "—",
                    row => row.Material?.TotalSize ?? 0, HorizontalAlignment.Right),
                new("Status", 90, row => row.Status, row => row.Status),
            ],
            AssetTypes.Mesh or AssetTypes.Skin or AssetTypes.Animation =>
            [
                new("Hash", 165, row => row.HashText, row => row.Hash),
                new("Archive", 145, row => row.Archive, row => row.Archive),
                new("Offset", 102, row => $"0x{row.Offset:X}", row => row.Offset),
                new("Bytes", 80, row => row.Entry is { } e ? $"{e.Row.CompressedSize:N0}" : "—",
                    row => row.Entry?.Row.CompressedSize ?? 0, HorizontalAlignment.Right),
                new("Status", 90, row => row.Status, row => row.Status),
            ],
            AssetTypes.Skeleton =>
            [
                new("Hash", 165, row => row.HashText, row => row.Hash),
                new("Archive", 165, row => row.Archive, row => row.Archive),
                new("Offset", 102, row => $"0x{row.Offset:X}", row => row.Offset),
                new("Status", 90, row => row.Status, row => row.Status),
            ],
            AssetTypes.Audio =>
            [
                new("ID", 96, row => row.HashText, row => row.Hash),
                new("Pack", 138, row => row.Archive, row => row.Archive),
                new("Name", 190, row => row.Audio?.Name ?? "—", row => row.Audio?.Name ?? ""),
                new("Length", 74, row => $"{row.Audio?.DurationSeconds ?? 0:0.###} s",
                    row => row.Audio?.DurationSeconds ?? 0, HorizontalAlignment.Right),
                new("Channels", 64, row => row.Audio?.Info.Channels.ToString() ?? "—",
                    row => row.Audio?.Info.Channels ?? 0, HorizontalAlignment.Right),
                new("Rate", 72, row => row.Audio is { } a ? $"{a.Info.SampleRate:N0}" : "—",
                    row => row.Audio?.Info.SampleRate ?? 0, HorizontalAlignment.Right),
                new("Language", 72, row => row.Audio?.Language ?? "", row => row.Audio?.Language ?? ""),
                new("Bank", 86, row => row.Audio is { } b ? $"0x{b.BankId:X8}" : "—",
                    row => row.Audio?.BankId ?? 0),
            ],
            _ =>
            [
                new("Hash", 155, row => row.HashText, row => row.Hash),
                new("Type", 78, row => row.TypeName, row => row.TypeName),
                new("Archive", 125, row => row.Archive, row => row.Archive),
                new("Offset", 95, row => $"0x{row.Offset:X}", row => row.Offset),
                new("Details", 210, row => row.Summary, row => row.Summary),
                new("Status", 88, row => row.Status, row => row.Status),
            ],
        };
        _table.Columns.Clear();
        foreach (Column column in _columns)
        {
            _table.Columns.Add(new ColumnHeader
            {
                Text = column.Header,
                Width = column.Width,
                TextAlign = column.Align,
            });
        }
    }

    private void ApplySort()
    {
        _rows = SortRows(_rows);
        SetRows(_rows, Selected, _empty.Text, _filter);
    }

    private void ApplySortCore() => _rows = SortRows(_rows);

    private ResearchAsset[] SortRows(ResearchAsset[] rows)
    {
        if (_sort < 0 || _sort >= _columns.Length)
        {
            return rows;
        }

        Func<ResearchAsset, IComparable> key = _columns[_sort].Key;
        return (_descending ? rows.OrderByDescending(key) : rows.OrderBy(key)).ToArray();
    }

    private void Select(ResearchAsset? row)
    {
        if (Selected != row)
        {
            Selected = row;
            SelectionChanged?.Invoke(row);
        }
    }

    private void PublishTableSelection()
    {
        if (_binding || _display == AssetDisplay.Gallery)
        {
            return;
        }

        if (_table.SelectedIndices.Count == 0)
        {
            Select(null);
        }
        else
        {
            int focused = _table.FocusedItem?.Index ?? -1;
            int index = focused >= 0 && _table.SelectedIndices.Contains(focused)
                ? focused : _table.SelectedIndices[0];
            if (index < _rows.Length)
            {
                Select(_rows[index]);
            }
        }

        SelectionSetChanged?.Invoke();
    }

    private void ScheduleInline()
    {
        if (_display != AssetDisplay.InlineThumbnails || !_table.IsHandleCreated || !_table.Visible || _scheduled)
        {
            return;
        }

        _scheduled = true;
        _table.BeginInvoke(() =>
        {
            _scheduled = false;
            if (IsDisposed || _display != AssetDisplay.InlineThumbnails || _rows.Length == 0)
            {
                return;
            }

            int top = Math.Max(0, _table.TopItem?.Index ?? 0);
            int end = Math.Min(_rows.Length,
                top + Math.Clamp(_table.ClientSize.Height / LogicalToDeviceUnits(27) + 4, 1, 64));
            if (top == _top && end == _end)
            {
                return;
            }

            _top = top;
            _end = end;
            SetVisibleImages();
        });
    }

    private void ResetImages()
    {
        _table.SmallImageList = null;
        _images?.Dispose();
        _images = null;
        _imagesByTexture.Clear();
        _imagesByModel.Clear();
        _imagesByMaterial.Clear();
        if (_display != AssetDisplay.InlineThumbnails)
        {
            return;
        }

        _images = new ImageList
        {
            ColorDepth = ColorDepth.Depth32Bit,
            ImageSize = new Size(LogicalToDeviceUnits(38), LogicalToDeviceUnits(26)),
        };
        _ = _images.Handle;
        using Bitmap blank = new(_images.ImageSize.Width, _images.ImageSize.Height);
        _images.Images.Add(blank);
        _table.SmallImageList = _images;
    }

    private int ImageIndex(ResearchAsset row)
    {
        if (_display != AssetDisplay.InlineThumbnails)
        {
            return -1;
        }

        if (row.Texture is { } texture)
        {
            return _imagesByTexture.GetValueOrDefault(texture);
        }

        if (row.Entry is { ClassHash: AssetClass.Mesh or AssetClass.Skin } entry)
        {
            return _imagesByModel.GetValueOrDefault(entry);
        }

        return row.Material is { } material
            ? _imagesByMaterial.GetValueOrDefault(material)
            : -1;
    }

    private void SetVisibleImages()
    {
        if (_display != AssetDisplay.InlineThumbnails || _top < 0 || _end <= _top)
        {
            return;
        }

        if (_textureFault is not null && TryAutomaticRecovery(ThumbnailFamily.Texture))
        {
            // The Recovered event owns the user-visible status; this path only makes
            // sure a worker that exited between visible passes is retried within budget.
            _textureFault = null;
        }

        ResearchAsset[] visibleRows = _rows[_top.._end];
        _cache ??= CreateCache();
        _cache.SetVisible(
            visibleRows.Select(row => row.Texture).OfType<TextureEntry>().ToArray());
        AssetEntry[] models = visibleRows
            .Where(row => row.Type is AssetTypes.Mesh or AssetTypes.Skin)
            .Select(row => row.Entry)
            .OfType<AssetEntry>()
            .Where(entry => entry.BodyAvailable)
            .ToArray();
        if (models.Length > 0)
        {
            if (_modelFault is not null && TryAutomaticRecovery(ThumbnailFamily.Model))
            {
                _modelFault = null;
            }

            _models ??= CreateModelCache();
            _models.SetVisible(models, ModelThumbnailKind);
        }

        MaterialEntry[] materials = visibleRows
            .Select(row => row.Material)
            .OfType<MaterialEntry>()
            .ToArray();
        if (materials.Length > 0 && _materialThumbnails is { } materialCache)
        {
            if (_materialFault is not null && TryAutomaticRecovery(ThumbnailFamily.Material))
            {
                _materialFault = null;
            }

            materialCache.SetVisible(materials);
        }

        PublishInline();
    }

    private ThumbnailKind ModelThumbnailKind =>
        _filter == AssetTypes.Skin ? ThumbnailKind.Skin : ThumbnailKind.Mesh;

    private bool CanAutoRecover(ThumbnailFamily family) =>
        Attempts(family) < AutomaticRecoveryBudget;

    private bool TryAutomaticRecovery(ThumbnailFamily family)
    {
        if (!CanAutoRecover(family))
        {
            return false;
        }

        bool recovered = family switch
        {
            ThumbnailFamily.Model => _models?.TryRecover() == true,
            ThumbnailFamily.Material => _materialThumbnails?.TryRecover() == true,
            _ => _cache?.TryRecover() == true,
        };
        if (!recovered)
        {
            return false;
        }

        switch (family)
        {
            case ThumbnailFamily.Model:
                _modelRecoveryAttempts++;
                break;
            case ThumbnailFamily.Material:
                _materialRecoveryAttempts++;
                break;
            default:
                _textureRecoveryAttempts++;
                break;
        }

        return true;
    }

    private int Attempts(ThumbnailFamily family) => family switch
    {
        ThumbnailFamily.Model => _modelRecoveryAttempts,
        ThumbnailFamily.Material => _materialRecoveryAttempts,
        _ => _textureRecoveryAttempts,
    };

    private void ResetRecoveryState()
    {
        _textureFault = null;
        _modelFault = null;
        _materialFault = null;
        _textureRecoveryGeneration = -1;
        _modelRecoveryGeneration = -1;
        _materialRecoveryGeneration = -1;
        _textureRecoveryAttempts = 0;
        _modelRecoveryAttempts = 0;
        _materialRecoveryAttempts = 0;
        _textureRecoveryPending = false;
        _modelRecoveryPending = false;
        _materialRecoveryPending = false;
        _textureRecoveryFault = null;
        _modelRecoveryFault = null;
        _materialRecoveryFault = null;
    }

    private ThumbnailCache CreateCache()
    {
        ThumbnailCache cache = new(_decodeThumbnail);
        cache.ThumbnailReady += (_, _) => PublishInline();
        cache.Faulted += (_, fault) =>
        {
            if (IsDisposed || ReferenceEquals(_textureFault, fault))
            {
                return;
            }

            if (fault.Generation != _textureRecoveryGeneration)
            {
                _textureRecoveryGeneration = fault.Generation;
                _textureRecoveryAttempts = 0;
            }

            _textureFault = fault;
            if (!CanAutoRecover(ThumbnailFamily.Texture))
            {
                Status?.Invoke(
                    $"{fault.Message} Automatic recovery is exhausted; rescan the game to retry.");
                return;
            }

            Status?.Invoke($"{fault.Message} Thumbnails will retry after the worker exits.");
            if (!_textureRecoveryPending
                || !ReferenceEquals(_textureRecoveryFault, fault))
            {
                _textureRecoveryPending = true;
                _textureRecoveryFault = fault;
                _ = RecoverThumbnailsAsync(cache.WorkerCompletion, ThumbnailFamily.Texture, fault);
            }
        };
        cache.Recovered += (_, _) =>
        {
            _textureFault = null;
            _textureRecoveryPending = false;
            _textureRecoveryFault = null;
            Status?.Invoke("Texture thumbnails recovered.");
            _top = _end = -1;
            ScheduleInline();
        };
        return cache;
    }

    private ModelThumbnailCache CreateModelCache()
    {
        ModelThumbnailCache cache = new();
        cache.SetCatalog(_assetsForThumbnails);
        cache.ThumbnailReady += (_, _) => PublishInline();
        cache.DiagnosticsChanged += (_, _) => ScheduleHintRefresh();
        cache.Faulted += (_, fault) =>
        {
            if (IsDisposed || ReferenceEquals(_modelFault, fault))
            {
                return;
            }

            if (fault.Generation != _modelRecoveryGeneration)
            {
                _modelRecoveryGeneration = fault.Generation;
                _modelRecoveryAttempts = 0;
            }

            _modelFault = fault;
            if (!CanAutoRecover(ThumbnailFamily.Model))
            {
                Status?.Invoke(
                    $"{fault.Message} Automatic recovery is exhausted; rescan the game to retry.");
                return;
            }

            Status?.Invoke($"{fault.Message} Thumbnails will retry after the worker exits.");
            if (!_modelRecoveryPending
                || !ReferenceEquals(_modelRecoveryFault, fault))
            {
                _modelRecoveryPending = true;
                _modelRecoveryFault = fault;
                _ = RecoverThumbnailsAsync(cache.WorkerCompletion, ThumbnailFamily.Model, fault);
            }
        };
        cache.Recovered += (_, _) =>
        {
            _modelFault = null;
            _modelRecoveryPending = false;
            _modelRecoveryFault = null;
            Status?.Invoke("Model thumbnails recovered.");
            _top = _end = -1;
            ScheduleInline();
        };
        return cache;
    }

    private MaterialThumbnailCache CreateMaterialCache(
        Func<MaterialEntry, Action<string>, Bitmap?> render)
    {
        MaterialThumbnailCache cache = new(render);
        cache.ThumbnailReady += (_, _) =>
        {
            if (IsCurrentMaterialCache(cache))
            {
                PublishInline();
            }
        };
        cache.DiagnosticsChanged += (_, _) =>
        {
            if (IsCurrentMaterialCache(cache))
            {
                ScheduleHintRefresh();
            }
        };
        cache.Faulted += (_, fault) =>
        {
            if (!IsCurrentMaterialCache(cache) || ReferenceEquals(_materialFault, fault))
            {
                return;
            }

            if (fault.Generation != _materialRecoveryGeneration)
            {
                _materialRecoveryGeneration = fault.Generation;
                _materialRecoveryAttempts = 0;
            }

            _materialFault = fault;
            if (!CanAutoRecover(ThumbnailFamily.Material))
            {
                Status?.Invoke(
                    $"{fault.Message} Automatic recovery is exhausted; rescan the game to retry.");
                return;
            }

            Status?.Invoke($"{fault.Message} Thumbnails will retry after the worker exits.");
            if (!_materialRecoveryPending
                || !ReferenceEquals(_materialRecoveryFault, fault))
            {
                _materialRecoveryPending = true;
                _materialRecoveryFault = fault;
                _ = RecoverThumbnailsAsync(cache.WorkerCompletion, ThumbnailFamily.Material, fault);
            }
        };
        cache.Recovered += (_, _) =>
        {
            if (!IsCurrentMaterialCache(cache))
            {
                return;
            }

            _materialFault = null;
            _materialRecoveryPending = false;
            _materialRecoveryFault = null;
            Status?.Invoke("Material thumbnails recovered.");
            _top = _end = -1;
            ScheduleInline();
        };
        return cache;
    }

    private bool IsCurrentMaterialCache(MaterialThumbnailCache cache) =>
        !IsDisposed && ReferenceEquals(_materialThumbnails, cache);

    // One recovery attempt when the faulted worker exits. Waiting on the completion does
    // not block the UI thread and does not join a worker blocked in a non-cooperative
    // decode; a later visible pass also calls TryRecover, which is cheap and owner-thread
    // affine.
    private async Task RecoverThumbnailsAsync(
        Task workerCompletion,
        ThumbnailFamily family,
        ThumbnailFault fault)
    {
        await workerCompletion.ConfigureAwait(false);
        RequestRecovery(family, fault);
    }

    private void RequestRecovery(ThumbnailFamily family, ThumbnailFault fault)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                // Pending state and fault ownership are owner-thread affine. A
                // continuation for an older fault must not recover or clear a
                // newer fault that replaced it while the worker was exiting.
                if (!ReferenceEquals(PendingFault(family), fault))
                {
                    return;
                }

                SetPending(family, pending: false, fault: null);
                if (IsDisposed
                    || !ReferenceEquals(CurrentFault(family), fault)
                    || !TryAutomaticRecovery(family))
                {
                    return;
                }

                SetFault(family, null);
                _top = _end = -1;
                ScheduleInline();
            });
        }
        catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException)
        {
            // The owner handle can disappear while the recovery continuation is queued.
        }
    }

    private ThumbnailFault? CurrentFault(ThumbnailFamily family) => family switch
    {
        ThumbnailFamily.Model => _modelFault,
        ThumbnailFamily.Material => _materialFault,
        _ => _textureFault,
    };

    private void SetFault(ThumbnailFamily family, ThumbnailFault? fault)
    {
        switch (family)
        {
            case ThumbnailFamily.Model:
                _modelFault = fault;
                break;
            case ThumbnailFamily.Material:
                _materialFault = fault;
                break;
            default:
                _textureFault = fault;
                break;
        }
    }

    private ThumbnailFault? PendingFault(ThumbnailFamily family) => family switch
    {
        ThumbnailFamily.Model => _modelRecoveryFault,
        ThumbnailFamily.Material => _materialRecoveryFault,
        _ => _textureRecoveryFault,
    };

    private void SetPending(ThumbnailFamily family, bool pending, ThumbnailFault? fault)
    {
        switch (family)
        {
            case ThumbnailFamily.Model:
                _modelRecoveryPending = pending;
                _modelRecoveryFault = fault;
                break;
            case ThumbnailFamily.Material:
                _materialRecoveryPending = pending;
                _materialRecoveryFault = fault;
                break;
            default:
                _textureRecoveryPending = pending;
                _textureRecoveryFault = fault;
                break;
        }
    }

    private void ScheduleHintRefresh()
    {
        if (_hintRefreshScheduled || IsDisposed || !_table.IsHandleCreated)
        {
            return;
        }

        _hintRefreshScheduled = true;
        _table.BeginInvoke(() =>
        {
            _hintRefreshScheduled = false;
            if (!IsDisposed)
            {
                PublishInline();
            }
        });
    }

    private string ThumbnailHint(ResearchAsset row)
    {
        if (_display != AssetDisplay.InlineThumbnails)
        {
            return string.Empty;
        }

        if (row.Entry is { ClassHash: AssetClass.Mesh or AssetClass.Skin } entry
            && _models is { } models)
        {
            return FormatThumbnailHint(models.GetDiagnostics(entry, ModelThumbnailKind));
        }

        return row.Material is { } material && _materialThumbnails is { } materials
            ? FormatThumbnailHint(materials.GetDiagnostics(material))
            : string.Empty;
    }

    internal static string FormatThumbnailHint(IReadOnlyList<string> diagnostics) =>
        diagnostics.Count == 0
            ? string.Empty
            : "Thumbnail: " + string.Join(" ", diagnostics.Take(4));

    /// <summary>
    /// Export is defined for one kind of occurrence at a time. Unsupported, mixed and
    /// empty selections stay disabled instead of invoking a silent no-op command.
    /// </summary>
    internal static bool CanExport(IReadOnlyList<ResearchAsset> rows)
    {
        if (rows.Count == 0)
        {
            return false;
        }

        AssetTypes type = rows[0].Type;
        if (type is not (AssetTypes.Texture or AssetTypes.Audio)
            || rows.Any(row => row.Type != type))
        {
            return false;
        }

        return type != AssetTypes.Texture || rows.Any(row => row.Texture is not null);
    }

    private void PublishInline()
    {
        if (IsDisposed
            || _display != AssetDisplay.InlineThumbnails || _top < 0 || _end <= _top
            || _images is not { } images || _cache is not { } cache)
        {
            return;
        }

        // Presentation copies are bounded to a multiple of the visible window. The
        // thumbnail producer has its own cache bound; without this trim the list's
        // ImageList retained every tile a long scroll had ever shown.
        int visible = Math.Max(1, _end - _top);
        int limit = Math.Max(96, visible * 4);
        if (RetainedThumbnailCount > limit)
        {
            ResetImages();
            if (_images is not { } rebuilt)
            {
                return;
            }

            images = rebuilt;
        }

        for (int index = _top; index < _end; index++)
        {
            ResearchAsset row = _rows[index];
            if (row.Texture is { } texture)
            {
                ThumbnailImages.TryAdd(
                    images, _imagesByTexture, texture,
                    cache.GetCached(texture), cache.Placeholder);
                continue;
            }

            if (row.Material is { } material && _materialThumbnails is { } materials)
            {
                ThumbnailImages.TryAdd(
                    images, _imagesByMaterial, material,
                    materials.GetCached(material), materials.Placeholder);
                continue;
            }

            if (_models is not { } models
                || row.Entry is not { ClassHash: AssetClass.Mesh or AssetClass.Skin } entry)
            {
                continue;
            }

            ThumbnailImages.TryAdd(
                images, _imagesByModel, entry,
                models.GetCached(entry, ModelThumbnailKind), models.Placeholder);
        }

        if (_end <= _table.VirtualListSize)
        {
            _table.RedrawItems(_top, _end - 1, invalidateOnly: true);
        }
    }

    private static Bitmap ReadThumb(TextureEntry texture) =>
        TextureThumbnails.Produce(texture, 128, 96);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cache?.Dispose();
            _models?.Dispose();
            MaterialThumbnailCache? material = _materialThumbnails;
            _materialThumbnails = null;
            material?.Dispose();
            _images?.Dispose();
            _actions.Dispose();
        }

        base.Dispose(disposing);
    }
}

