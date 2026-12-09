// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Audio;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;
using AptStudio.Desktop;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class ArchiveExplorerForm : Form, IMessageFilter
{
    private readonly ExplorerAppearance _appearance;
    private readonly ArchiveNavigation _archives;
    private readonly AssetTable _table;
    private readonly InspectionPane _inspection;
    private readonly SplitContainer _sourceSplit;
    private readonly SplitContainer _workSplit;
    private readonly GameSessionLoader _loader;
    private readonly Action<string> _saveLastGameRoot;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TextureExportController _textureExport;
    private readonly AudioExportController _audioExport;
    private readonly ModelExportController _modelExport;
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 160 };
    private readonly BrowseHistory _history = new();
    private readonly ToolStripTextBox _search = new()
    {
        Alignment = ToolStripItemAlignment.Right, AutoSize = false, Width = 230, AccessibleName = "Search assets",
    };
    private readonly ToolStripStatusLabel _status = new("Open a Resonance game folder to begin.")
    {
        Spring = true, TextAlign = ContentAlignment.MiddleLeft,
    };
    private readonly ToolStripStatusLabel _gameState = new();
    private readonly ToolStripDropDownButton _typeMenu = new();
    private readonly ToolStripDropDownButton _viewMenu = new();
    private readonly Dictionary<AssetTypes, ToolStripMenuItem> _types = [];
    private readonly Dictionary<AssetDisplay, ToolStripMenuItem> _views = [];
    private readonly ToolStripDropDownButton _filterButton = new("Filter");
    private readonly ToolStripButton _back;
    private readonly ToolStripButton _forward;
    private readonly ToolStrip _address;
    private ResearchAssets? _assets;
    private GameSession? _session;
    private ResearchTarget? _selection;
    private BrowseLocation? _pendingLocation;
    private string? _scope;
    private string _query = "";
    private AssetTypes _filter = AssetTypes.All;
    private TextureFilter _textureFilter = TextureFilter.All;
    private AssetDisplay _display;
    private readonly ExplorerResultAuthority _authority = new();
    private bool _binding;
    private bool _closing;
    private bool _indexRefreshPending;
    private Task? _materialCodeLoad;
    private Task? _materialTextureLoad;
    private int _queryInFlight;
    private int _rowSelectionRevision;
    private (string Root, string? Scope, bool Back, bool Forward)? _breadcrumbState;
    private string _resultsStatus = "";

    internal ArchiveExplorerForm(ExplorerAppearance appearance, string? game)
        : this(appearance, game, loader: null, saveLastGameRoot: null)
    {
    }

    internal ArchiveExplorerForm(
        ExplorerAppearance appearance,
        string? game,
        GameSessionLoader? loader,
        Action<string>? saveLastGameRoot)
    {
        _appearance = appearance;
        _loader = loader ?? new GameSessionLoader();
        _saveLastGameRoot = saveLastGameRoot ?? Settings.SaveLastGameRoot;
        _textureExport = new TextureExportController(() => _session, _lifetime.Token);
        _textureExport.Status += text =>
        {
            if (!_closing && !IsDisposed)
            {
                _status.Text = text;
            }
        };
        _audioExport = new AudioExportController(() => _session, _lifetime.Token);
        _audioExport.Status += text =>
        {
            if (!_closing && !IsDisposed)
            {
                _status.Text = text;
            }
        };
        _modelExport = new ModelExportController(
            () => _loader.IsLoading ? null : _session, _lifetime.Token, appearance);
        _modelExport.Status += text =>
        {
            if (!_closing && !IsDisposed)
            {
                _status.Text = text;
            }
        };
        _modelExport.Finished += RefreshVisibleIndexes;
        Text = "APTStudio";
        Icon = Theme.AppIcon;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1440, 860);
        MinimumSize = new Size(990, 610);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        appearance.Apply(this);
        _archives = new ArchiveNavigation(appearance);
        _table = new AssetTable(appearance);
        _inspection = new InspectionPane(
            appearance, OpenDetached, () => _authority.HasCurrentPublishedResults);
        _workSplit = new SplitContainer
        {
            Dock = DockStyle.Fill, Size = new Size(1240, 815),
            SplitterDistance = 714, SplitterWidth = 4, BackColor = appearance.Chrome,
            Panel1MinSize = 380, Panel2MinSize = 310,
        };
        Panel browser = new() { Dock = DockStyle.Fill };
        BuildTypeMenu();
        BuildDisplayMenu();
        ToolStrip browsing = appearance.Bar(new ToolStripLabel("Type"), _typeMenu,
            new ToolStripSeparator(), _viewMenu, _filterButton);
        browser.Controls.AddRange([_table, browsing]);
        _workSplit.Panel1.Controls.Add(browser);
        _workSplit.Panel2.Controls.Add(_inspection);
        _sourceSplit = new SplitContainer
        {
            Dock = DockStyle.Fill, Size = new Size(1440, 815), FixedPanel = FixedPanel.Panel1,
            SplitterDistance = 191, SplitterWidth = 4, BackColor = appearance.Chrome,
            Panel1MinSize = 140, Panel2MinSize = 700,
        };
        _sourceSplit.Panel1.Controls.Add(_archives.Control);
        _sourceSplit.Panel2.Controls.Add(_workSplit);
        _back = ExplorerAppearance.Command("‹ Back", Back);
        _forward = ExplorerAppearance.Command("Forward ›", Forward);
        _search.TextBox.PlaceholderText = "Hash, archive or material code";
        appearance.Apply(_search.TextBox);
        _address = appearance.Bar(_back, _forward, new ToolStripSeparator(),
            ExplorerAppearance.Command("Resonance", () => Scope(null)), _search);
        StatusStrip status = new() { ShowItemToolTips = true };
        appearance.Apply(status);
        status.Items.AddRange([_status, _gameState]);
        MenuStrip menu = BuildMenu();
        Controls.AddRange([_sourceSplit, status, _address, menu]);
        MainMenuStrip = menu;
        SetBreadcrumb();
        UpdateMenu();

        _archives.Changed += Scope;
        _table.SelectionChanged += asset =>
        {
            if (!_binding && _authority.HasCurrentPublishedResults)
            {
                ApplySelection(asset is { } row ? new ResearchTarget(row) : null, null);
            }
        };
        _table.DetachRequested += OpenDetached;
        _table.ActivateRequested += () =>
        {
            if (_selection?.Asset.Type == AssetTypes.Audio && _authority.HasCurrentPublishedResults)
            {
                _workSplit.Panel2Collapsed = false;
                _inspection.SetPreviewDeferred(false);
                _inspection.PlayAudio();
            }
            else
            {
                OpenDetached();
            }
        };
        _table.SelectionSetChanged += () =>
        {
            _rowSelectionRevision++;
            _modelExport.CancelIfStale();
            UpdateSelectionStatus();
        };
        _table.ArchiveRequested += Scope;
        _table.CopyRequested += asset => CopyText(asset.HashText);
        _table.ExportRequested += rows =>
            _ = AsyncFaults.Observe(ExportRowsAsync(rows, selectedRows: true), "asset export");
        _table.Status += text => _status.Text = text;
        _inspection.Navigate += Follow;
        _inspection.Status += text => _status.Text = text;
        _inspection.ExportRequested += (target, isCurrent) =>
        {
            if (target.Asset.Type is AssetTypes.Mesh or AssetTypes.Skin
                && target.Asset.Entry is { } model && _assets is { } assets)
            {
                ResultAuthoritySnapshot authority = _authority.Capture();
                _ = AsyncFaults.Observe(
                    _modelExport.ExportAsync(this, assets, [model],
                        () => isCurrent() && _authority.IsCurrent(authority)),
                    "model export");
            }
            else if (target.Asset.Entry is { } entry)
            {
                _ = AsyncFaults.Observe(
                    _textureExport.ExportSingleAsync(this, entry, isCurrent),
                    "texture export");
            }
        };
        _table.ViewChanged += () =>
        {
            _authority.ViewChanged();
            _modelExport.CancelIfStale();
        };
        _search.TextChanged += (_, _) =>
        {
            if (!_binding)
            {
                InvalidateView();
                _debounce.Stop();
                _debounce.Start();
            }
        };
        _search.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                await CommitSearchAsync();
            }
        };
        _filterButton.DropDownOpening += (_, _) =>
        {
            try
            {
                BuildFilterMenu();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _status.Text = $"Filter menu: {error.Message}";
            }
        };
        _debounce.Tick += (_, _) => _ = CommitSearchAsync();
        Shown += async (_, _) =>
        {
            if (game is not null)
            {
                await OpenAsync(game);
            }
        };
    }

    private MenuStrip BuildMenu()
    {
        MenuStrip menu = new();
        _appearance.Apply(menu);
        ToolStripMenuItem file = new("&File");
        file.DropDownItems.Add(new ToolStripMenuItem("&Open game folder…", null, async (_, _) => await PickGameAsync())
        {
            ShortcutKeys = Keys.Control | Keys.O,
        });
        file.DropDownItems.Add(new ToolStripMenuItem(
            "&Rescan game", null, async (_, _) => await RescanAsync())
        {
            ShortcutKeyDisplayString = "F5",
        });
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("E&xit", null, (_, _) => Close());
        ToolStripMenuItem edit = new("&Edit");
        edit.DropDownItems.Add(new ToolStripMenuItem("&Find asset", null, (_, _) =>
        {
            _search.Focus();
            _search.SelectAll();
        }) { ShortcutKeys = Keys.Control | Keys.F });
        edit.DropDownItems.Add(new ToolStripMenuItem("&Back", null, (_, _) => Back())
        {
            ShortcutKeys = Keys.Alt | Keys.Left,
        });
        edit.DropDownItems.Add(new ToolStripMenuItem("&Forward", null, (_, _) => Forward())
        {
            ShortcutKeys = Keys.Alt | Keys.Right,
        });
        edit.DropDownItems.Add(new ToolStripMenuItem("&Copy hash or ID", null, (_, _) => CopySelectedHash())
        {
            ShortcutKeys = Keys.Control | Keys.Shift | Keys.C,
        });
        ToolStripMenuItem view = new("&View");
        ToolStripMenuItem sources = new("Archive tree", null, (_, _) =>
            _sourceSplit.Panel1Collapsed = !_sourceSplit.Panel1Collapsed) { ShortcutKeys = Keys.Control | Keys.B };
        ToolStripMenuItem properties = new("Properties and dependencies", null, (_, _) =>
        {
            bool paneVisible = !_workSplit.Panel2Collapsed;
            _workSplit.Panel2Collapsed = false;
            if (!paneVisible)
            {
                // Resume the deferred preview before revealing the inner properties
                // panel; otherwise the pane is visible but still shows its collapsed
                // placeholder.
                _inspection.SetPreviewDeferred(false);
            }

            // When the whole preview was hidden the command must reveal properties, not
            // blindly toggle an inner panel the user could not see. When the pane was
            // already visible it remains an explicit toggle.
            if (paneVisible)
            {
                _inspection.ToggleProperties();
            }
            else
            {
                _inspection.ShowProperties();
            }
        }) { ShortcutKeys = Keys.Control | Keys.I };
        ToolStripMenuItem preview = new("Preview pane", null, (_, _) =>
        {
            _workSplit.Panel2Collapsed = !_workSplit.Panel2Collapsed;
            _inspection.SetPreviewDeferred(_workSplit.Panel2Collapsed);
            _modelExport.CancelIfStale();
        });
        ToolStripMenuItem detach = new("Open preview in window", null, (_, _) => OpenDetached());
        view.DropDownItems.AddRange([sources, properties, preview, new ToolStripSeparator(), detach]);
        view.DropDownOpening += (_, _) =>
        {
            sources.Checked = !_sourceSplit.Panel1Collapsed;
            properties.Checked = !_workSplit.Panel2Collapsed && _inspection.PropertiesVisible;
            preview.Checked = !_workSplit.Panel2Collapsed;
            detach.Enabled = _authority.HasCurrentPublishedResults && _selection is not null;
        };
        ToolStripMenuItem export = new("&Export");
        ToolStripMenuItem current = new("Current asset…", null, async (_, _) =>
        {
            if (_selection is { } target)
            {
                await ExportRowsAsync([target.Asset]);
            }
        })
        {
            ShortcutKeyDisplayString = "Ctrl+E",
        };
        ToolStripMenuItem selected = new("Selected assets…", null, async (_, _) =>
        {
            await ExportRowsAsync(_table.SelectedRows, selectedRows: true);
        }) { ShortcutKeyDisplayString = "Ctrl+Shift+E" };
        ToolStripMenuItem cancel = new("Cancel running export", null, (_, _) =>
        {
            _textureExport.CancelBatch();
            _audioExport.CancelBatch();
            _modelExport.Cancel();
        })
        {
            ShortcutKeyDisplayString = "Esc",
        };
        export.DropDownItems.AddRange(
            [current, selected, new ToolStripSeparator(), cancel]);
        export.DropDownOpening += (_, _) =>
        {
            bool busy = _textureExport.IsBatchRunning || _audioExport.IsBatchRunning || _modelExport.IsBusy;
            ResearchAsset? selectedAsset = _selection?.Asset;
            current.Text = selectedAsset?.Type switch
            {
                AssetTypes.Texture => "Current texture as PNG…",
                AssetTypes.Audio => "Current audio as Ogg…",
                AssetTypes.Mesh => "Current standalone mesh as GLB…",
                AssetTypes.Skin => "Current complete skin as GLB…",
                _ => "Current asset…",
            };
            current.Enabled = !busy && _authority.HasCurrentPublishedResults
                && selectedAsset is { } asset && asset.Type switch
            {
                AssetTypes.Texture => asset.Texture is not null,
                AssetTypes.Audio => true,
                AssetTypes.Mesh or AssetTypes.Skin => asset.BodyAvailable,
                _ => false,
            };
            selected.Enabled = !busy && _authority.HasCurrentPublishedResults && AssetTable.CanExport(_table.SelectedRows);
            cancel.Enabled = busy;
        };
        ToolStripMenuItem tools = new("&Tools");
        tools.DropDownItems.Add(new ToolStripMenuItem(
            "&Rescan game", null, async (_, _) => await RescanAsync())
        {
            ShortcutKeyDisplayString = "F5",
        });
        menu.Items.AddRange([file, edit, view, export, tools]);
        foreach (ToolStripDropDownItem item in menu.Items.OfType<ToolStripDropDownItem>())
        {
            _appearance.ApplyMenu(item);
        }

        return menu;
    }

    private void BuildTypeMenu()
    {
        AddType(AssetTypes.All, "All types");
        _typeMenu.DropDownItems.Add(new ToolStripSeparator());
        AddType(AssetTypes.Texture, "Textures");
        AddType(AssetTypes.Mesh, "Meshes");
        AddType(AssetTypes.Skin, "Skins");
        AddType(AssetTypes.Material, "Materials");
        AddType(AssetTypes.Animation, "Animations");
        AddType(AssetTypes.Skeleton, "Skeletons");
        AddType(AssetTypes.Audio, "Audio");
        _appearance.ApplyMenu(_typeMenu);

        void AddType(AssetTypes type, string label)
        {
            ToolStripMenuItem item = new(label, null, (_, _) =>
            {
                bool extend = (Control.ModifierKeys & Keys.Control) != 0;
                AssetTypes next;
                if (type == AssetTypes.All || !extend || _filter == AssetTypes.All)
                {
                    next = type;
                }
                else
                {
                    next = _filter ^ type;
                }

                next = next == 0 ? AssetTypes.All : next;
                if (_filter != next)
                {
                    BrowseLocation here = Here();
                    string? path = !next.HasFlag(AssetTypes.Audio) && IsSoundbankScope(here.Archive)
                        ? null : here.Archive;
                    Navigate(here with { Types = next, Archive = path });
                }
            });
            _types.Add(type, item);
            _typeMenu.DropDownItems.Add(item);
        }
    }

    private void BuildDisplayMenu()
    {
        AddView(AssetDisplay.Details, "Details");
        AddView(AssetDisplay.InlineThumbnails, "Details with thumbnails");
        AddView(AssetDisplay.Gallery, "Texture gallery");
        _appearance.ApplyMenu(_viewMenu);

        void AddView(AssetDisplay display, string label)
        {
            ToolStripMenuItem item = new(label, null, (_, _) =>
            {
                if (display == _display || !IsDisplaySupported(display))
                {
                    return;
                }

                BrowseLocation here = Here();
                if (_authority.HasCurrentPublishedResults)
                {
                    if (_assets is not null)
                    {
                        _history.Push(here);
                    }

                    ChangeDisplay(display);
                    SetBreadcrumb();
                }
                else
                {
                    Navigate(here with { Display = display });
                }
            });
            _views.Add(display, item);
            _viewMenu.DropDownItems.Add(item);
        }
    }

    private void BuildFilterMenu()
    {
        while (_filterButton.DropDownItems.Count > 0)
        {
            _filterButton.DropDownItems[0].Dispose();
        }

        if (_assets is not { } assets)
        {
            return;
        }

        string? scope = _scope;
        TextureFacets facets = assets.GetTextureFacets(scope);
        if (facets.Count == 0)
        {
            _filterButton.DropDownItems.Add(new ToolStripMenuItem("No textures in scope") { Enabled = false });
            return;
        }

        ToolStripMenuItem format = new("Format");
        Add(format.DropDownItems, "All formats", _textureFilter.Codec is null,
            _textureFilter with { Codec = null });
        foreach (TextureCodec codec in new[]
        {
            TextureCodec.Bc1, TextureCodec.Bc3, TextureCodec.Bc4, TextureCodec.Bc5,
            TextureCodec.Bc6H, TextureCodec.Bc7, TextureCodec.R16Unorm, TextureCodec.Unknown,
        })
        {
            if (!facets.Codecs.Contains(codec))
            {
                continue;
            }

            string label = codec switch
            {
                TextureCodec.Bc1 => "BC1",
                TextureCodec.Bc3 => "BC3",
                TextureCodec.Bc4 => "BC4",
                TextureCodec.Bc5 => "BC5",
                TextureCodec.Bc6H => "BC6H",
                TextureCodec.Bc7 => "BC7",
                TextureCodec.R16Unorm => "R16",
                _ => "Other formats",
            };
            Add(format.DropDownItems, label, _textureFilter.Codec == codec,
                _textureFilter with { Codec = codec });
        }

        ToolStripMenuItem size = new("Size");
        Add(size.DropDownItems, "All sizes", _textureFilter.Width is null,
            _textureFilter with { Width = null, Height = null });
        foreach (TextureFacetSize group in facets.Sizes)
        {
            Add(size.DropDownItems, $"{group.Width} × {group.Height}",
                _textureFilter.Width == group.Width && _textureFilter.Height == group.Height,
                _textureFilter with { Width = group.Width, Height = group.Height });
        }

        ToolStripMenuItem mips = new("Mips");
        Add(mips.DropDownItems, "All mips", _textureFilter.MipCount is null,
            _textureFilter with { MipCount = null });
        foreach (TextureFacetMip group in facets.Mips)
        {
            Add(mips.DropDownItems, $"{group.MipCount} mips", _textureFilter.MipCount == group.MipCount,
                _textureFilter with { MipCount = group.MipCount });
        }

        _filterButton.DropDownItems.Add(format);
        _filterButton.DropDownItems.Add(size);
        _filterButton.DropDownItems.Add(mips);
        Add(_filterButton.DropDownItems, "Previewable only", _textureFilter.PreviewableOnly,
            _textureFilter with { PreviewableOnly = !_textureFilter.PreviewableOnly });
        _filterButton.DropDownItems.Add(new ToolStripSeparator());
        ToolStripMenuItem clear = new("Clear filters") { Enabled = !_textureFilter.IsAll };
        clear.Click += (_, _) => ApplyFilter(TextureFilter.All);
        _filterButton.DropDownItems.Add(clear);
        _appearance.ApplyMenu(_filterButton);

        void Add(ToolStripItemCollection items, string text, bool check, TextureFilter next)
        {
            ToolStripMenuItem item = new(text) { Checked = check };
            item.Click += (_, _) => ApplyFilter(next);
            items.Add(item);
        }
    }

    private void ApplyFilter(TextureFilter filter)
    {
        _filterButton.HideDropDown();
        if (_textureFilter != filter)
        {
            Navigate(Here() with { Filter = filter });
        }
    }

    private bool IsDisplaySupported(AssetDisplay display) => display switch
    {
        AssetDisplay.Gallery => _filter == AssetTypes.Texture,
        AssetDisplay.InlineThumbnails =>
            _filter is AssetTypes.Texture or AssetTypes.Mesh or AssetTypes.Skin
                or AssetTypes.Material,
        _ => true,
    };

    private void ChangeDisplay(AssetDisplay display)
    {
        if (!IsDisplaySupported(display))
        {
            display = AssetDisplay.Details;
        }

        if (_display != display)
        {
            _display = display;
            _authority.ViewChanged();
            _modelExport.CancelIfStale();
        }

        _table.SetDisplay(display, 128);
        UpdateMenu();
    }

    private void UpdateMenu()
    {
        int selectedTypes = 0;
        foreach ((AssetTypes type, ToolStripMenuItem item) in _types)
        {
            item.Checked = type == _filter || _filter != AssetTypes.All && _filter.HasFlag(type);
            if (type != AssetTypes.All && item.Checked)
            {
                selectedTypes++;
            }
        }

        _typeMenu.Text = _types.TryGetValue(_filter, out ToolStripMenuItem? itemType)
            ? itemType.Text : $"{selectedTypes} types";
        foreach ((AssetDisplay display, ToolStripMenuItem item) in _views)
        {
            item.Checked = display == _display;
        }

        bool texturesOnly = _filter == AssetTypes.Texture;
        _views[AssetDisplay.Gallery].Enabled = texturesOnly;
        _views[AssetDisplay.InlineThumbnails].Enabled =
            _filter is AssetTypes.Texture or AssetTypes.Mesh or AssetTypes.Skin
                or AssetTypes.Material;
        _viewMenu.Text = _views[_display].Text;
        _filterButton.Visible = _filter.HasFlag(AssetTypes.Texture) && _filter != AssetTypes.All;
        _filterButton.Text = _textureFilter.IsAll ? "Filter" : "Filter (active)";
    }

    private void SetBreadcrumb()
    {
        // A search against the same scope must not rebuild the address strip.
        var state = (_assets?.Game.Profile.Root ?? "", _scope,
            _history.CanGoBack, _history.CanGoForward);
        if (_breadcrumbState == state)
        {
            return;
        }

        _breadcrumbState = state;
        // Keep the hosted edit control attached while replacing the scope crumbs.
        int firstCrumb = _address.Items.IndexOf(_search) + 1;
        while (_address.Items.Count > firstCrumb)
        {
            _address.Items[^1].Dispose();
        }

        _back.Enabled = _history.CanGoBack;
        _forward.Enabled = _history.CanGoForward;
        if (_scope is not { } scope || _assets is not { } assets)
        {
            _address.Items.Add(new ToolStripLabel("›  All archives"));
            return;
        }

        string current = assets.Game.Profile.Root;
        foreach (string segment in Path.GetRelativePath(current, scope).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            string target = current;
            _address.Items.Add(new ToolStripLabel("›"));
            _address.Items.Add(ExplorerAppearance.Command(segment, () => Scope(target)));
        }
    }

    private async Task PickGameAsync()
    {
        using FolderBrowserDialog picker = new()
        {
            Description = "Choose the folder containing Resonance.exe.", UseDescriptionForTitle = true,
            InitialDirectory = _assets?.Game.Profile.Root ?? "",
        };
        if (picker.ShowDialog(this) == DialogResult.OK)
        {
            await OpenAsync(picker.SelectedPath);
        }
    }

    internal Task OpenGameAsync(string root) => OpenAsync(root);

    internal Task QueryForTestAsync(string query)
    {
        _binding = true;
        try
        {
            _search.Text = query;
        }
        finally
        {
            _binding = false;
        }

        return CommitSearchAsync();
    }

    internal ResearchAssets? AssetsForTest => _assets;

    internal ResearchAsset? SelectedAsset => _selection?.Asset;

    internal GameSession? SessionForTest => _session;

    internal int RowCount => _table.RowCount;

    internal string StatusText => _status.Text ?? "";

    private async Task RescanAsync()
    {
        if (_assets is { } assets)
        {
            await OpenAsync(assets.Game.Profile.Root);
        }
    }

    private async Task OpenAsync(string root)
    {
        try
        {
            await OpenCoreAsync(root);
        }
        catch (OperationCanceledException) when (_closing)
        {
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closing && !IsDisposed)
            {
                _status.Text = error.Message;
            }
        }
    }

    private async Task OpenCoreAsync(string root)
    {
        if (!GameProfile.TryDetect(root, out GameProfile? profile, out string? error) || profile is null)
        {
            _status.Text = error;
            return;
        }

        int generation = 0;
        Progress<CatalogProgress> progress = new(item =>
        {
            if (!_closing && _loader.IsLoadActive(generation))
            {
                _status.Text = $"Reading archive {item.Index:N0}/{item.Total:N0} · {Path.GetFileName(item.ArchivePath)}";
            }
        });
        GameSessionLoad load = _loader.StartLoad(profile, progress);
        _modelExport.Cancel();
        generation = load.Generation;
        GameSessionLoadResult outcome = await load.Completion;
        if (_closing || !_loader.IsCurrent(generation))
        {
            return;
        }

        if (outcome.Session is not { } game)
        {
            _status.Text = outcome.Error ?? "Game catalog unavailable.";
            return;
        }

        await _modelExport.PendingMove;
        if (_closing || !_loader.IsCurrent(generation))
        {
            return;
        }

        if (!_loader.Publish(generation, game))
        {
            _status.Text = "Game catalog unavailable.";
            return;
        }

        bool applied = false;
        string? previousRoot = _assets?.Game.Profile.Root;
        bool rootChanged = !string.Equals(previousRoot, profile.Root, StringComparison.Ordinal);
        try
        {
            foreach (Form child in OwnedForms)
            {
                child.Close();
            }

            ApplySelection(null, null);
            _assets?.Dispose();
            _assets = new ResearchAssets(game);
            _session = game;
            _saveLastGameRoot(profile.Root);
            _history.Clear();
            _pendingLocation = null;
            _indexRefreshPending = false;
            _textureFilter = TextureFilter.All;
            if (rootChanged)
            {
                // A different game must not inherit the previous game's query, type or
                // display mode. Rescan of the same root deliberately preserves them.
                _binding = true;
                try
                {
                    _search.Text = "";
                    _query = "";
                    _filter = AssetTypes.All;
                }
                finally
                {
                    _binding = false;
                }

                _display = AssetDisplay.Details;
                _table.SetDisplay(AssetDisplay.Details, 128);
            }

            InvalidateView();
            _table.ResetThumbnails(game.MeshBodies, _assets.RenderMaterialThumbnail);
            _scope = null;
            _archives.SetArchives(profile.Root, game.Catalog.Archives, _scope);
            string version = profile.Build.DisplayVersion ?? "unknown";
            string build = profile.Build.Status switch
            {
                GameBuildStatus.Supported => $"Resonance {version}",
                GameBuildStatus.Unsupported =>
                    $"Resonance {version} · unsupported build (advisory)",
                _ => $"Resonance {version} · build not recognized (advisory)",
            };
            _gameState.Text = $"{build}   |   Read-only";
            SetBreadcrumb();
            UpdateMenu();
            applied = true;
        }
        catch (Exception fault)
        {
            // The published candidate becomes current before the UI apply starts. A failure here
            // must fail closed: detach the half-applied view, dispose the candidate and retired
            // sessions through the loader, and leave no partial session visible. Cleanup faults
            // are diagnostics; they must not skip FailApply or the presentation reset.
            Exception? cleanupFault = null;
            _selection = null;
            _scope = null;
            _history.Clear();
            InvalidateView();
            try
            {
                _assets?.Dispose();
            }
            catch (Exception cleanupError)
            {
                cleanupFault = CombineCleanup(cleanupFault, cleanupError);
            }
            finally
            {
                _assets = null;
                _session = null;
            }

            try
            {
                _loader.FailApply(generation, out Exception? loaderCleanup);
                cleanupFault = CombineCleanup(cleanupFault, loaderCleanup);
            }
            catch (Exception cleanupError)
            {
                cleanupFault = CombineCleanup(cleanupFault, cleanupError);
            }

            try
            {
                ResetPresentation(fault);
            }
            catch (Exception resetError)
            {
                cleanupFault = CombineCleanup(cleanupFault, resetError);
                if (!_closing && !IsDisposed)
                {
                    _status.Text = fault.Message;
                }
            }

            if (cleanupFault is not null)
            {
                _ = AsyncFaults.Observe(Task.FromException(cleanupFault), "session apply cleanup");
            }

            return;
        }
        finally
        {
            if (applied)
            {
                _loader.EndApply(generation);
            }
        }

        ResearchAssets opened = _assets!;
        Task firstQuery = QueryAsync(null);
        _ = AsyncFaults.Observe(WarmIndexesAsync(opened), "archive discovery");
        await firstQuery;
    }

    private static Exception? CombineCleanup(Exception? first, Exception? second) =>
        (first, second) switch
        {
            (null, null) => null,
            ({ } only, null) => only,
            (null, { } only) => only,
            ({ } left, { } right) => new AggregateException(left, right),
        };

    private void ResetPresentation(Exception error)
    {
        InvalidateView();
        TryCleanup(
            () => ApplySelection(null, null), "session apply reset");
        _history.Clear();
        _scope = null;
        _filter = AssetTypes.All;
        _query = "";
        _pendingLocation = null;
        _display = AssetDisplay.Details;
        TryCleanup(
            () =>
            {
                _binding = true;
                try
                {
                    _search.Text = "";
                    _textureFilter = TextureFilter.All;
                }
                finally
                {
                    _binding = false;
                }
            },
            "session apply reset");
        TryCleanup(
            () => _table.SetDisplay(AssetDisplay.Details, 128),
            "session apply reset");
        TryCleanup(
            () => _table.SetRows([], null, "Game catalog unavailable.", AssetTypes.All),
            "session apply reset");
        TryCleanup(
            () => _archives.SetArchives("", [], null),
            "session apply reset");
        TryCleanup(
            () =>
            {
                _gameState.Text = "";
                UpdateMenu();
            },
            "session apply reset");
        TryCleanup(SetBreadcrumb, "session apply reset");
        _status.Text = error.Message;
    }

    private void InvalidateView()
    {
        _authority.ViewChanged();
        _authority.BeginRequest();
        _modelExport.CancelIfStale();
    }

    private async Task QueryAsync(
        ResearchTarget? preferred,
        WorkspaceNavigationState? state = null,
        bool exact = false,
        int? scroll = null,
        IReadOnlySet<ResearchAsset>? selection = null)
    {
        if (_assets is null || _closing)
        {
            return;
        }

        _indexRefreshPending = false;
        BrowseLocation? pending = _pendingLocation;
        int version = _queryInFlight = _authority.BeginRequest();
        _modelExport.CancelIfStale();
        try
        {
            await QueryCoreAsync(version, preferred, state, exact, scroll, selection);
        }
        catch (OperationCanceledException) when (_closing)
        {
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closing && !IsDisposed)
            {
                _status.Text = error.Message;
            }
        }
        finally
        {
            if (_queryInFlight == version)
            {
                _queryInFlight = 0;
                if (ReferenceEquals(pending, _pendingLocation))
                {
                    _pendingLocation = null;
                }

                if (_indexRefreshPending)
                {
                    RefreshVisibleIndexes();
                }
            }
        }
    }

    private async Task QueryCoreAsync(
        int version,
        ResearchTarget? preferred,
        WorkspaceNavigationState? requestedState,
        bool exact,
        int? scroll,
        IReadOnlySet<ResearchAsset>? selection)
    {
        _debounce.Stop();
        if (_assets is not { } assets || _closing)
        {
            return;
        }

        AssetTypes types = _filter;
        string query = _query;
        bool materialSearch = IncludesMaterialSearch(types, query);
        bool materialModels = materialSearch && (types & (AssetTypes.Mesh | AssetTypes.Skin)) != 0;
        bool materialTextures = materialSearch && (types & (AssetTypes.Material | AssetTypes.Texture)) != 0;
        string? path = _scope;
        TextureFilter filter = _textureFilter;
        try
        {
            AssetTypes index = types is AssetTypes.Material or AssetTypes.Audio or AssetTypes.Skeleton
                ? types : 0;
            if (index != 0)
            {
                string scanning = index switch
                {
                    AssetTypes.Material => "Indexing materials…",
                    AssetTypes.Audio => "Scanning soundbanks…",
                    AssetTypes.Skeleton => "Indexing skeletons…",
                    _ => "Indexing assets…",
                };
                // A warm index is not a reason to tear down the table and the preview.
                // Only the first load shows the scanning state and clears stale rows.
                if (!assets.IsPrepared(index))
                {
                    if (!Current())
                    {
                        return;
                    }

                    _status.Text = scanning;
                    _binding = true;
                    try
                    {
                        _table.SetRows([], null, scanning, types);
                    }
                    finally
                    {
                        _binding = false;
                    }

                    ApplySelection(null, null);
                    Progress<CatalogProgress> reading = new(item =>
                    {
                        if (!_closing && Current())
                        {
                            _status.Text = $"{scanning} {item.Index:N0}/{item.Total:N0} · " +
                                Path.GetFileName(item.ArchivePath);
                        }
                    });
                    await assets.PrepareAsync(index, reading);
                    if (!Current())
                    {
                        return;
                    }
                }
                else
                {
                    await assets.PrepareAsync(index);
                    if (!Current())
                    {
                        return;
                    }
                }
            }

            if (UpdateArchives(assets))
            {
                path = _scope;
                SetBreadcrumb();
            }
        }
        catch (Exception fault) when (ResearchAssets.ReadFault(fault))
        {
            if (Current())
            {
                _status.Text = fault.Message;
            }

            return;
        }

        if (!Current())
        {
            return;
        }

        if (materialTextures)
        {
            ObserveMaterialSearch(assets, assets.LoadTextureUsesAsync(), ref _materialTextureLoad);
        }

        if (materialModels)
        {
            ObserveMaterialSearch(assets, assets.LoadMaterialCodesAsync(), ref _materialCodeLoad);
        }

        ResearchAsset[] rows = await Task.Run(() => assets.Find(path, query, types, filter));
        if (!Current())
        {
            return;
        }

        ResearchAsset? targetRow = null;
        if (preferred is { } wanted)
        {
            int found = Array.FindIndex(rows, row => row.Identity == wanted.Asset.Identity);
            if (found >= 0)
            {
                targetRow = rows[found];
            }
        }

        _binding = true;
        try
        {
            _table.SetRows(rows, targetRow, "No matching assets.", types, selection, requirePreferred: exact);
            if (_table.Display != _display)
            {
                _table.SetDisplay(_display, 128);
            }

            if (scroll is { } position)
            {
                _table.RestoreScroll(position);
            }
        }
        finally
        {
            _binding = false;
        }

        ResearchTarget? selectedTarget = null;
        WorkspaceNavigationState? selectedState = null;
        if (_table.Selected is { } selected)
        {
            if (preferred is { } requested && targetRow == selected)
            {
                selectedTarget = requested with { Asset = selected };
                selectedState = requestedState;
            }
            else if (_selection is { } existing && existing.Asset == selected)
            {
                selectedTarget = existing;
                selectedState = _inspection.CaptureState();
            }
            else
            {
                selectedTarget = new ResearchTarget(selected);
            }
        }

        ApplySelection(selectedTarget, selectedState);
        _authority.Publish(version);
        string status = $"{rows.Length:N0} {(rows.Length == 1 ? "asset" : "assets")}   |   " +
            (path is null ? "All archives" : Path.GetFileName(path));
        if (exact && preferred is not null && targetRow is null)
        {
            status += "   |   The requested asset occurrence is no longer in this view.";
        }
        IEnumerable<string> diagnostics = assets.BrowseDiagnostics(types);
        if (materialSearch)
        {
            status += (materialModels && _materialCodeLoad?.IsCompleted == false
                || materialTextures && _materialTextureLoad?.IsCompleted == false)
                ? "   |   Indexing material relationships…"
                : "   |   Search includes material code references";
            if (assets.MaterialSearchError(materialModels) is { } materialError)
            {
                diagnostics = diagnostics.Append(materialError);
            }
        }
        _resultsStatus = string.Join("   |   ", diagnostics.Prepend(status).Distinct(StringComparer.Ordinal));
        UpdateSelectionStatus();

        bool Current() =>
            !_closing && _authority.IsRequestCurrent(version) && ReferenceEquals(_assets, assets);
    }

    private static bool IncludesMaterialSearch(AssetTypes types, string query) =>
        (types & (AssetTypes.Material | AssetTypes.Texture | AssetTypes.Mesh | AssetTypes.Skin)) != 0
        && AssetSearchQuery.Parse(query).CanMatchMaterialCode;

    private void ObserveMaterialSearch(ResearchAssets assets, Task load, ref Task? observed)
    {
        if (!ReferenceEquals(load, observed))
        {
            observed = load;
            if (!load.IsCompleted)
            {
                _ = AsyncFaults.Observe(RefreshMaterialSearchAsync(assets, load), "material code search");
            }
        }
    }

    private async Task RefreshMaterialSearchAsync(ResearchAssets assets, Task load)
    {
        await load;
        if (!_closing && ReferenceEquals(_assets, assets) && IncludesMaterialSearch(_filter, _query))
        {
            _indexRefreshPending = true;
            RefreshVisibleIndexes();
        }
    }

    private async Task WarmIndexesAsync(ResearchAssets assets)
    {
        await assets.DiscoverAudioAsync();
        if (!Current())
        {
            return;
        }

        UpdateArchives(assets);
        await Task.WhenAll(
            RefreshAsync(assets.LoadAudioAsync(), AssetTypes.Audio),
            RefreshAsync(assets.LoadMaterialsAsync(), AssetTypes.Material),
            RefreshAsync(assets.LoadSkeletonsAsync(), AssetTypes.Skeleton));

        async Task RefreshAsync<T>(Task<T?> load, AssetTypes type) where T : class
        {
            await load;
            if (Current() && _filter != type && _filter.HasFlag(type))
            {
                _indexRefreshPending = true;
                RefreshVisibleIndexes();
            }
        }

        bool Current() => !_closing && ReferenceEquals(assets, _assets);
    }

    private void RefreshVisibleIndexes()
    {
        if (!_indexRefreshPending || _queryInFlight != 0 || _pendingLocation is not null
            || _debounce.Enabled || _closing || _modelExport.IsBusy)
        {
            return;
        }

        _indexRefreshPending = false;
        BrowseLocation here = Here();
        _ = QueryAsync(here.Target, here.State, exact: here.Target is not null, scroll: here.Scroll,
            selection: _table.SelectedRows.ToHashSet());
    }

    private void UpdateSelectionStatus()
    {
        if (!_binding && _authority.HasCurrentPublishedResults)
        {
            _status.Text = _table.SelectionCount > 1
                ? $"{_resultsStatus}   |   {_table.SelectionCount:N0} selected"
                : _resultsStatus;
            _status.ToolTipText = _status.Text;
        }
    }

    private bool UpdateArchives(ResearchAssets assets)
    {
        IEnumerable<string> extra = assets.AudioPacks.Concat(
            assets.Audio?.Archives.Select(archive => archive.Path) ?? []);
        string? previous = _scope;
        IEnumerable<string> available = assets.Game.Catalog.Archives
            .Select(archive => archive.Path)
            .Concat(extra);
        if (_scope is { } scope && !available.Any(path => ArchiveScope.Contains(path, scope)))
        {
            _scope = null;
        }

        _archives.SetArchives(
            assets.Game.Profile.Root,
            assets.Game.Catalog.Archives,
            extra,
            _scope);
        return !string.Equals(previous, _scope, StringComparison.Ordinal);
    }

    private void ApplySelection(
        ResearchTarget? target,
        WorkspaceNavigationState? state)
    {
        _selection = target;
        _modelExport.CancelIfStale();
        _inspection.ShowSelection(_assets, target, state);
    }

    private void Scope(string? path)
    {
        if (string.Equals(path, _scope, StringComparison.Ordinal))
        {
            return;
        }

        BrowseLocation here = Here();
        AssetTypes types = IsSoundbankScope(path) && !here.Types.HasFlag(AssetTypes.Audio)
            ? AssetTypes.Audio : here.Types;
        Navigate(here with { Archive = path, Types = types });
    }

    private bool IsSoundbankScope(string? path) =>
        path is not null && _assets is { } assets
        && ArchiveScope.Contains(path, Path.Combine(assets.Game.Profile.Root, "SOUNDBANKS"));

    internal void Follow(ResearchTarget target)
    {
        BrowseLocation here = Here();
        if (here.Types == target.Asset.Type && here.Query.Length == 0 && here.Filter.IsAll
            && here.Archive == target.Asset.Path && Equals(here.Target, target))
        {
            return;
        }

        AssetDisplay display = _display;
        if (display == AssetDisplay.Gallery && target.Asset.Type != AssetTypes.Texture)
        {
            display = AssetDisplay.Details;
        }
        else if (display == AssetDisplay.InlineThumbnails
            && target.Asset.Type is not (AssetTypes.Texture or AssetTypes.Mesh or AssetTypes.Skin
                or AssetTypes.Material))
        {
            display = AssetDisplay.Details;
        }

        Navigate(new BrowseLocation(
            target.Asset.Path, target.Asset.Type, "", display,
            TextureFilter.All, target, new WorkspaceNavigationState()), exact: true);
    }

    private BrowseLocation Here() => _pendingLocation ?? new(
        _scope, _filter, _query, _display, _textureFilter, _selection,
        _inspection.CaptureState(), _table.ScrollPosition);

    private void Back()
    {
        if (_history.TryBack(Here(), out BrowseLocation? previous))
        {
            _ = GoAsync(previous);
        }
    }

    private void Forward()
    {
        if (_history.TryForward(Here(), out BrowseLocation? next))
        {
            _ = GoAsync(next);
        }
    }

    private void Navigate(BrowseLocation location, bool exact = false)
    {
        if (_assets is not null)
        {
            _history.Push(Here());
        }

        _ = GoAsync(location with { Exact = exact, Scroll = null });
    }

    private Task CommitSearchAsync()
    {
        _debounce.Stop();
        BrowseLocation here = Here();
        string text = _search.Text;
        if (text == here.Query)
        {
            return _pendingLocation is null
                ? QueryAsync(here.Target, here.State, scroll: here.Scroll)
                : Task.CompletedTask;
        }

        if (_assets is not null)
        {
            _history.Push(here);
        }

        return GoAsync(here with { Query = text, Scroll = null, Exact = false });
    }

    private async Task GoAsync(BrowseLocation location)
    {
        _debounce.Stop();
        _scope = location.Archive;
        _filter = location.Types;
        _textureFilter = location.Filter;
        _query = location.Query;
        _display = IsDisplaySupported(location.Display) ? location.Display : AssetDisplay.Details;
        BrowseLocation pending = location with { Display = _display };
        _pendingLocation = pending;
        _binding = true;
        try
        {
            if (_search.Text != location.Query)
            {
                _search.Text = location.Query;
            }
        }
        finally
        {
            _binding = false;
        }

        InvalidateView();
        int request = _authority.Request;
        _archives.Select(_scope);
        SetBreadcrumb();
        UpdateMenu();

        // A reference can originate inside the inspector's native ListView
        // activation handler. Let it finish before disposing that inspector.
        await Task.Yield();
        if (!_closing && _authority.IsRequestCurrent(request) && ReferenceEquals(pending, _pendingLocation))
        {
            ApplySelection(null, null);
            await QueryAsync(location.Target, location.State, location.Exact, location.Scroll);
        }
    }

    private async Task ExportRowsAsync(IReadOnlyList<ResearchAsset> rows, bool selectedRows = false)
    {
        try
        {
            await ExportRowsCoreAsync(rows, selectedRows);
        }
        catch (OperationCanceledException) when (_closing || _lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closing && !IsDisposed)
            {
                _status.Text = $"Export failed: {error.Message}";
            }

            AsyncFaults.Report(error, "asset export");
        }
    }

    private async Task ExportRowsCoreAsync(IReadOnlyList<ResearchAsset> rows, bool selectedRows)
    {
        ResultAuthoritySnapshot authority = _authority.Capture();
        AssetEntry[] models = rows
            .Where(row => row.Type is AssetTypes.Mesh or AssetTypes.Skin)
            .Select(row => row.Entry)
            .OfType<AssetEntry>()
            .ToArray();
        if (models.Length > 0)
        {
            if (models.Length != rows.Count)
            {
                _status.Text = "Select only mesh and skin rows for GLB export.";
            }
            else if (_assets is { } assets)
            {
                int selectionRevision = _rowSelectionRevision;
                await _modelExport.ExportAsync(this, assets, models, () =>
                    !_closing && _authority.IsCurrent(authority)
                    && (selectedRows ? _rowSelectionRevision == selectionRevision : _selection?.Asset == rows[0]));
            }

            return;
        }

        AssetEntry[] textures = rows
            .Where(row => row.Type == AssetTypes.Texture)
            .Select(row => row.Entry)
            .OfType<AssetEntry>()
            .ToArray();
        AudioEntry[] audio = rows
            .Where(row => row.Type == AssetTypes.Audio)
            .Select(row => row.Audio)
            .OfType<AudioEntry>()
            .ToArray();
        GameSession? session = _session;
        if (textures.Length == 0 && audio.Length == 0)
        {
            _status.Text = "Select textures, audio, or models to export.";
        }
        else if (textures.Length > 0 && audio.Length > 0)
        {
            _status.Text = "Select textures or audio, not both.";
        }
        else if (textures.Length == 1)
        {
            ResearchAsset expected = rows.First(row => row.Entry == textures[0]);
            Func<bool> current = () =>
                !_closing && _authority.IsCurrent(authority)
                && ReferenceEquals(session, _session)
                && _selection?.Asset == expected;
            await _textureExport.ExportSingleAsync(this, textures[0], current);
        }
        else if (textures.Length > 1)
        {
            Func<bool> current = () =>
                !_closing && _authority.IsCurrent(authority)
                && ReferenceEquals(session, _session)
                && TextureExportSelection.SameMultiset(
                    textures,
                    _table.SelectedRows
                        .Where(row => row.Type == AssetTypes.Texture)
                        .Select(row => row.Entry)
                        .OfType<AssetEntry>());
            await _textureExport.ExportBatchAsync(this, textures, current);
        }
        else if (audio.Length == 1)
        {
            ResearchAsset expected = rows.First(row => row.Audio == audio[0]);
            Func<bool> current = () =>
                !_closing && _authority.IsCurrent(authority)
                && session is not null && ReferenceEquals(session, _session)
                && _selection?.Asset == expected;
            await _audioExport.ExportSingleAsync(this, audio[0], current);
        }
        else if (audio.Length > 1)
        {
            Func<bool> current = () =>
                !_closing && _authority.IsCurrent(authority)
                && session is not null && ReferenceEquals(session, _session)
                && ExportSelection.SameMultiset(
                    audio,
                    _table.SelectedRows
                        .Where(row => row.Type == AssetTypes.Audio)
                        .Select(row => row.Audio)
                        .OfType<AudioEntry>());
            await _audioExport.ExportBatchAsync(this, audio, current);
        }
    }

    private void CopySelectedHash()
    {
        if (_selection is { } target)
        {
            CopyText(target.Asset.HashText);
        }
    }

    private void CopyText(string text)
    {
        _status.Text = ClipboardText.TrySet(text)
            ? $"Copied {text}"
            : "The clipboard is busy.";
    }

    private void OpenDetached()
    {
        if (!_authority.HasCurrentPublishedResults || _selection is not { } target || _assets is not { } assets)
        {
            return;
        }

        Form window = new()
        {
            Text = $"{target.Asset.Type} preview · {target.Asset.HashText}", Icon = Icon,
            Size = new Size(1080, 830), MinimumSize = new Size(520, 390),
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
            KeyPreview = true,
        };
        _appearance.Apply(window);
        InspectionPane child = new(_appearance, null, null);
        ToolStripStatusLabel windowStatus = new("Ready");
        StatusStrip status = new();
        _appearance.Apply(status);
        status.Items.Add(windowStatus);
        window.Controls.AddRange([child, status]);
        bool closed = false;
        window.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && _modelExport.IsBusy)
            {
                e.SuppressKeyPress = true;
                _modelExport.Cancel();
            }
        };
        // Own the detached pane's commands instead of leaving its enabled controls dead.
        // The export uses this pane's exact occurrence and its own selection predicate;
        // it must never fall back to the main window's current selection.
        void ShowStatus(string text)
        {
            if (!window.IsDisposed)
            {
                windowStatus.Text = text;
            }
        }

        child.Navigate += Follow;
        child.ExportRequested += (detachedTarget, isCurrent) =>
        {
            if (window.IsDisposed || detachedTarget.Asset.Entry is not { } entry)
            {
                return;
            }

            Func<bool> current = () =>
                !closed && !window.IsDisposed && ReferenceEquals(_assets, assets) && isCurrent();
            if (detachedTarget.Asset.Type is AssetTypes.Mesh or AssetTypes.Skin)
            {
                _ = AsyncFaults.Observe(
                    _modelExport.ExportAsync(window, assets, [entry], current, ShowStatus),
                    "detached model export");
                return;
            }

            if (_textureExport.IsBusy)
            {
                ShowStatus("A texture export is already running.");
                return;
            }

            _ = AsyncFaults.Observe(
                _textureExport.ExportSingleAsync(window, entry, current, ShowStatus),
                "detached texture export");
        };
        child.Status += ShowStatus;
        window.FormClosed += (_, _) =>
        {
            closed = true;
            child.Status -= ShowStatus;
            _modelExport.CancelIfStale();
        };
        window.Shown += (_, _) => child.ShowSelection(assets, target);
        window.Show(this);
    }

    protected override void OnShown(EventArgs e)
    {
        (int sidebar, int inspector) = Settings.LoadBrowserLayout();
        int maximumSidebar = Math.Max(_sourceSplit.Panel1MinSize,
            _sourceSplit.Width - _sourceSplit.Panel2MinSize - _sourceSplit.SplitterWidth);
        _sourceSplit.SplitterDistance = Math.Clamp(sidebar, _sourceSplit.Panel1MinSize, maximumSidebar);
        int maximumPreview = Math.Max(_workSplit.Panel1MinSize,
            _workSplit.Width - _workSplit.Panel2MinSize - _workSplit.SplitterWidth);
        _workSplit.SplitterDistance = Math.Clamp(
            _workSplit.Width - inspector - _workSplit.SplitterWidth,
            _workSplit.Panel1MinSize,
            maximumPreview);
        base.OnShown(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closing && e.CloseReason != CloseReason.WindowsShutDown)
        {
            int inspector = _workSplit.Panel2Collapsed
                ? Settings.LoadBrowserLayout().Inspector
                : Math.Max(0,
                    _workSplit.Width - _workSplit.SplitterDistance - _workSplit.SplitterWidth);
            Settings.SaveBrowserLayout(_sourceSplit.SplitterDistance, inspector);
        }

        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        switch (keys)
        {
            case Keys.Control | Keys.F:
                _search.Focus();
                _search.SelectAll();
                return true;
            case Keys.Control | Keys.E:
                if (_selection is { } selected)
                {
                    _ = ExportRowsAsync([selected.Asset]);
                }

                return true;
            case Keys.Control | Keys.Shift | Keys.E:
                _ = ExportRowsAsync(_table.SelectedRows, selectedRows: true);
                return true;
            case Keys.F5:
                _ = RescanAsync();
                return true;
            case Keys.Alt | Keys.Left:
                Back();
                return true;
            case Keys.Alt | Keys.Right:
                Forward();
                return true;
            case Keys.Escape when _textureExport.IsBatchRunning || _audioExport.IsBatchRunning || _modelExport.IsBusy:
                _textureExport.CancelBatch();
                _audioExport.CancelBatch();
                _modelExport.Cancel();
                return true;
            default:
                return base.ProcessCmdKey(ref message, keys);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closing)
        {
            _closing = true;
            TryCleanup(_modelExport.Cancel);
            TryCleanup(_lifetime.Cancel);
            TryCleanup(_debounce.Dispose);
            TryCleanup(_textureExport.Dispose);
            TryCleanup(_audioExport.Dispose);
            TryCleanup(_modelExport.Dispose);
            TryCleanup(() => _inspection.ShowSelection(null, null));
            TryCleanup(() => _assets?.Dispose());
            TryCleanup(_loader.Dispose);
            TryCleanup(_lifetime.Dispose);
        }

        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Application.AddMessageFilter(this);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        Application.RemoveMessageFilter(this);
        base.OnHandleDestroyed(e);
    }

    bool IMessageFilter.PreFilterMessage(ref Message message)
    {
        const int xButtonUp = 0x020C;
        if (message.Msg != xButtonUp || Control.FromChildHandle(message.HWnd)?.FindForm() != this)
        {
            return false;
        }

        switch ((message.WParam.ToInt64() >> 16) & 0xffff)
        {
            case 1:
                Back();
                return true;
            case 2:
                Forward();
                return true;
            default:
                return false;
        }
    }

    private static void TryCleanup(Action cleanup, string operation = "archive explorer shutdown")
    {
        try
        {
            cleanup();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _ = AsyncFaults.Observe(Task.FromException(error), operation);
        }
    }
}



