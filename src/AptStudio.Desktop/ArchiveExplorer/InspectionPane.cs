// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Links;
using AptStudio.Core.Materials;
using AptStudio.Core.Skeletons;
using AptStudio.Desktop;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class InspectionPane : UserControl
{
    private readonly ExplorerAppearance _appearance;
    private readonly Func<bool>? _exportAuthority;
    private readonly SplitContainer _split;
    private readonly Panel _canvas = new() { Dock = DockStyle.Fill, BackColor = ExplorerAppearance.Canvas };
    private readonly ToolStripLabel _title = new();
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly ListView _properties;
    private readonly TabPage _detailsPage = new("Properties") { Name = "Properties" };
    private CancellationTokenSource? _selection;
    private ResearchTarget? _target;
    private ResearchAssets? _assets;
    private PreviewPipeline? _preview;
    private MaterialWorkspace? _material;
    private ModelWorkspace? _model;
    private AudioWorkspace? _audio;
    private WorkspaceNavigationState _state = new();
    private bool _collapsed;
    private bool _deferred;
    private ResearchAssets? _pendingAssets;
    private ResearchTarget? _pendingTarget;
    private WorkspaceNavigationState? _pendingState;

    internal InspectionPane(
        ExplorerAppearance appearance,
        Action? detach,
        Func<bool>? exportAuthority = null)
    {
        _appearance = appearance;
        _exportAuthority = exportAuthority;
        Dock = DockStyle.Fill;
        ToolStrip top = appearance.Bar(_title);
        if (detach is not null)
        {
            ToolStripButton button = ExplorerAppearance.Command("Open in window", detach);
            button.Alignment = ToolStripItemAlignment.Right;
            top.Items.Add(button);
        }

        _split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2,
            Size = new Size(490, 760), SplitterDistance = 513, SplitterWidth = 4,
            Panel1MinSize = 120, Panel2MinSize = 102, BackColor = appearance.Chrome,
        };
        _properties = appearance.List("Properties", ("Property", 122), ("Value", 400));
        _detailsPage.Controls.Add(_properties);
        appearance.Apply(_detailsPage);
        _tabs.TabPages.Add(_detailsPage);
        _split.Panel1.Controls.Add(_canvas);
        _split.Panel2.Controls.Add(_tabs);
        Controls.AddRange([_split, top]);
        ShowSelection(null, null);
    }

    internal event Action<ResearchTarget>? Navigate;
    internal event Action<ResearchTarget, Func<bool>>? ExportRequested;
    internal event Action<string>? Status;

    internal void PlayAudio() => _audio?.Play();

    internal bool PropertiesVisible => !_collapsed;

    internal void ToggleProperties()
    {
        _collapsed = !_collapsed;
        _split.Panel2Collapsed = _collapsed;
    }

    internal void ShowProperties()
    {
        _collapsed = false;
        _split.Panel2Collapsed = false;
    }

    /// <summary>
    /// The owning form can collapse the whole preview pane. Selections still update the
    /// command target, but no canvas, workspace or dependent index is built until the
    /// pane is visible again.
    /// </summary>
    internal void SetPreviewDeferred(bool deferred)
    {
        if (_deferred == deferred)
        {
            return;
        }

        _deferred = deferred;
        if (deferred)
        {
            _pendingAssets = _assets;
            _pendingTarget = _target;
            _pendingState = CaptureState();
            ReleaseWorkspaces();
            _title.Text = "Preview";
            _canvas.Controls.Add(new Label
            {
                Text = "The preview pane is collapsed.",
                Dock = DockStyle.Fill,
                ForeColor = Theme.Muted,
                TextAlign = ContentAlignment.MiddleCenter,
            });
            return;
        }

        ResearchAssets? assets = _pendingAssets;
        ResearchTarget? target = _pendingTarget;
        WorkspaceNavigationState? state = _pendingState;
        _pendingAssets = null;
        _pendingTarget = null;
        _pendingState = null;
        // Force a full presentation rebuild; the deferred path may have left the
        // "collapsed" label in place with identical target/assets/state.
        _selection?.Cancel();
        _selection?.Dispose();
        _selection = null;
        _target = null;
        ShowSelection(assets, target, state);
    }

    internal void ShowSelection(
        ResearchAssets? assets,
        ResearchTarget? target,
        WorkspaceNavigationState? state = null)
    {
        state ??= new WorkspaceNavigationState();
        WorkspaceNavigationState active = CaptureState();
        if (_selection is not null && Equals(target, _target) && assets == _assets
            && state == active)
        {
            return;
        }

        if (_deferred)
        {
            _pendingAssets = assets;
            _pendingTarget = target;
            _pendingState = state;
            if (!ReferenceEquals(assets, _assets))
            {
                if (_preview is { } previous)
                {
                    _assets?.ReleasePreview(previous);
                    _preview = null;
                }

                // Do not create the new preview until the pane is visible again.
                _assets = null;
            }

            ReleaseWorkspaces();
            _target = target;
            _state = state;
            _title.Text = "Preview";
            _canvas.Controls.Add(new Label
            {
                Text = "The preview pane is collapsed.",
                Dock = DockStyle.Fill,
                ForeColor = Theme.Muted,
                TextAlign = ContentAlignment.MiddleCenter,
            });
            return;
        }

        ReleaseWorkspaces();
        CancellationToken token = _selection!.Token;
        _target = target;
        _state = state;
        if (!ReferenceEquals(assets, _assets) || (_preview is null && assets is not null))
        {
            if (_preview is { } previous)
            {
                _assets?.ReleasePreview(previous);
            }

            _assets = assets;
            _preview = assets?.CreatePreview();
        }
        if (target is null || assets is null)
        {
            _title.Text = "Preview";
            _canvas.Controls.Add(new Label
            {
                Text = "Select an asset to preview it.", Dock = DockStyle.Fill,
                ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter,
            });
            return;
        }

        ResearchAsset row = target.Asset;
        _title.Text = $"{row.Type}   {row.HashText}";
        Add("Hash", row.HashText);
        Add(row.Audio is null ? "Index archive" : "Soundbank", row.Archive);
        Add("Body archive", Path.GetFileName(row.Body));
        Add("Body offset", $"0x{row.Offset:X}");
        if (row.Entry is { } entry)
        {
            Add("Class", entry.ClassName);
            if (entry.BodyError is { } error)
            {
                Add("Read error", error);
            }
        }

        switch (row.Type)
        {
            case AssetTypes.Texture:
                TextureCanvas texture = new(_appearance, token);
                _canvas.Controls.Add(texture);
                texture.ExportRequested += () => ExportRequested?.Invoke(
                    target,
                    () => !IsDisposed
                        && !_selection.IsCancellationRequested
                        && ReferenceEquals(_assets, assets)
                        && Equals(_target, target)
                        && (_exportAuthority?.Invoke() ?? true));
                texture.Select(row.Texture, row.Status == "Unavailable" ? "Body unavailable. See Properties."
                    : "This texture codec or surface layout cannot be previewed.");
                if (row.Entry?.Bitmap is { } head)
                {
                    Add("Dimensions", $"{head.Width:N0} × {head.Height:N0}");
                    Add("Format", head.Format.DisplayName);
                    Add("Mip levels", $"{head.MipCount:N0}");
                    Add("Storage", $"{head.Storage} · {head.StoredSize:N0} bytes");
                }

                AddTextureUses(assets, row, token);
                break;
            case AssetTypes.Mesh:
            case AssetTypes.Skin:
                ModelWorkspace model = new(
                    _appearance, assets, _preview!, target, state, token, Add,
                    child => Navigate?.Invoke(child));
                _model = model;
                _canvas.Controls.Add(model);
                model.ExportRequested += () => ExportRequested?.Invoke(target,
                    () => !IsDisposed && !token.IsCancellationRequested
                        && ReferenceEquals(_assets, assets) && Equals(_target, target)
                        && (_exportAuthority?.Invoke() ?? true));
                Attach(model.Detail);
                if (model.UsedBy is { } uses)
                {
                    Attach(uses);
                    model.UsesRequested += () => SelectTab(uses);
                    LoadOnTabActivation(
                        uses,
                        () => _ = AsyncFaults.Observe(
                            model.EnsureUsesAsync(),
                            "mesh used-by load"));
                }

                model.PoseRequested += root =>
                {
                    if (row.Entry is { } skin)
                    {
                        PoseWindow.Open(_appearance, FindForm(), assets, skin, root);
                    }
                };
                model.SkeletonRequested += root =>
                    _ = AsyncFaults.Observe(
                        NavigateToSkeletonAsync(assets, root, token),
                        "skeleton navigation");
                if (row.Type == AssetTypes.Skin)
                {
                    SelectTab(model.Detail);
                }

                _ = AsyncFaults.Observe(model.LoadAsync(), "model preview load");
                break;
            case AssetTypes.Material:
                MaterialWorkspace material = new(
                    _appearance, assets, row.Material!, state, token, Add,
                    child => Navigate?.Invoke(child));
                material.ExportRequested += texture =>
                    ExportRequested?.Invoke(
                        new ResearchTarget(new ResearchAsset(texture)),
                        () => !IsDisposed
                            && !_selection!.IsCancellationRequested
                            && ReferenceEquals(_assets, assets)
                            && Equals(_target, target)
                            && ReferenceEquals(_material, material)
                            && material.IsExportCurrent(texture)
                            && (_exportAuthority?.Invoke() ?? true));
                _material = material;
                _canvas.Controls.Add(material);
                Attach(material.Slots);
                SelectTab(material.Slots);
                _ = AsyncFaults.Observe(material.LoadAsync(), "material preview load");
                break;
            case AssetTypes.Audio:
                _audio = new AudioWorkspace(_appearance, assets, row.Audio!, token);
                _canvas.Controls.Add(_audio);
                if (row.Audio is { } sound)
                {
                    Add("Bank", $"0x{sound.BankId:X8}");
                    Add("Media ID", sound.IdText);
                    Add("Codec", sound.Info.Codec);
                    Add("Channels", $"{sound.Info.Channels}");
                    Add("Sample rate", $"{sound.Info.SampleRate:N0} Hz");
                    Add("Duration", $"{sound.DurationSeconds:0.###} s");
                    Add("Samples", $"{sound.Info.SampleCount:N0}");
                    Add("Language", sound.Language);
                    Add("Bytes", $"{sound.Size:N0}");
                }

                break;
            case AssetTypes.Skeleton:
                SkeletonWorkspace skeleton = new(
                    _appearance, assets, _preview!, row.Skeleton!, token,
                    child => Navigate?.Invoke(child));
                _canvas.Controls.Add(skeleton);
                Attach(skeleton.Uses);
                skeleton.UsesRequested += () => SelectTab(skeleton.Uses);
                LoadOnTabActivation(
                    skeleton.Uses,
                    () => _ = AsyncFaults.Observe(
                        skeleton.EnsureUsesAsync(),
                        "skeleton use index"));
                _ = AsyncFaults.Observe(skeleton.LoadAsync(), "skeleton preview load");
                break;
            case AssetTypes.Animation:
                AnimationWorkspace animation = new(_appearance, assets, row.Entry!);
                _canvas.Controls.Add(animation);
                Attach(animation.Diagnostics);
                break;
        }

        if (state.InspectorTab is { } tab && _tabs.TabPages.Cast<TabPage>()
            .FirstOrDefault(page => page.Name == tab) is { } selectedTab)
        {
            SelectTab(selectedTab);
        }

        void Attach(TabPage page)
        {
            page.Name = page.Text;
            _appearance.Apply(page);
            _tabs.TabPages.Add(page);
        }

        void Add(string property, string value) => _properties.Items.Add(new ListViewItem([property, value]));
    }

    private void SelectTab(TabPage page)
    {
        if (ReferenceEquals(_tabs.SelectedTab, page))
        {
            return;
        }

        WithoutTabFocus(() => _tabs.SelectedTab = page);
    }

    private void WithoutTabFocus(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        // Programmatic tab selection steals focus from search unless the tabs are disabled.
        // Leave them enabled when the inspector already owns focus.
        bool disabled = _tabs.Enabled && !_tabs.ContainsFocus;
        if (disabled)
        {
            _tabs.Enabled = false;
        }

        try
        {
            action();
        }
        finally
        {
            if (disabled)
            {
                _tabs.Enabled = true;
            }
        }
    }

    private void ReleaseWorkspaces()
    {
        _selection?.Cancel();
        _preview?.PauseMesh();
        _preview?.PauseSkin();
        _preview?.PauseSkeleton();
        _selection?.Dispose();
        _selection = new CancellationTokenSource();
        _material = null;
        _model = null;
        _audio = null;
        while (_canvas.Controls.Count > 0)
        {
            _canvas.Controls[0].Dispose();
        }

        WithoutTabFocus(() =>
        {
            while (_tabs.TabPages.Count > 1)
            {
                _tabs.TabPages[1].Dispose();
            }
        });
        _properties.Items.Clear();
    }

    private void LoadOnTabActivation(TabPage page, Action load)
    {
        void OnSelected(object? sender, EventArgs args)
        {
            if (!ReferenceEquals(_tabs.SelectedTab, page))
            {
                return;
            }

            _tabs.SelectedIndexChanged -= OnSelected;
            load();
        }

        _tabs.SelectedIndexChanged += OnSelected;
        page.Disposed += (_, _) => _tabs.SelectedIndexChanged -= OnSelected;
        if (ReferenceEquals(_tabs.SelectedTab, page))
        {
            _tabs.SelectedIndexChanged -= OnSelected;
            load();
        }
    }

    private void AddTextureUses(ResearchAssets assets, ResearchAsset row, CancellationToken token)
    {
        TabPage page = new("Used by") { Name = "Used by" };
        ListView list = _appearance.List("Texture users", ("Material", 155), ("Archive", 135),
            ("Slots", 74));
        ToolStrip commands = _appearance.Bar(ExplorerAppearance.Command("Open material", () =>
        {
            if (list.SelectedItems.Count > 0 && list.SelectedItems[0].Tag is MaterialEntry material)
            {
                Navigate?.Invoke(new ResearchTarget(new ResearchAsset(null, material)));
            }
        }));
        list.ItemActivate += (_, _) =>
        {
            if (list.SelectedItems.Count > 0 && list.SelectedItems[0].Tag is MaterialEntry material)
            {
                Navigate?.Invoke(new ResearchTarget(new ResearchAsset(null, material)));
            }
        };
        page.Controls.AddRange([list, commands]);
        _appearance.Apply(page);
        _tabs.TabPages.Add(page);
        // Selecting a texture does not imply opening its reverse-dependency tab. The
        // first material catalog load can scan every archive, so start it on activation.
        LoadOnTabActivation(
            page,
            () => _ = AsyncFaults.Observe(
                LoadTextureUsesAsync(assets, row.Hash, page, list, token),
                "texture use index"));
    }

    private static async Task LoadTextureUsesAsync(
        ResearchAssets assets,
        ulong hash,
        TabPage page,
        ListView list,
        CancellationToken token)
    {
        try
        {
            MaterialTextureIndex? index = await assets.LoadTextureUsesAsync();
            if (token.IsCancellationRequested || page.IsDisposed)
            {
                return;
            }

            if (assets.TextureUsesError is { } error)
            {
                page.Text = "Used by (unavailable)";
                list.Items.Add(new ListViewItem(["", error, ""]));
                return;
            }

            if (index is null)
            {
                page.Text = "Used by (unavailable)";
                list.Items.Add(new ListViewItem(
                    ["", "Material index unavailable.", ""]));
                return;
            }

            IReadOnlyList<MaterialTextureUse> uses = assets.TextureUsedBy(hash);
            foreach (MaterialTextureUse use in uses)
            {
                list.Items.Add(new ListViewItem(
                    [$"0x{use.NameHash:X16}", use.ArchiveName,
                        string.Join(", ", use.Slots.Select(slot => slot.ToString()))])
                {
                    Tag = use.Material,
                });
            }

            string? issue = ResearchAssets.CatalogDiagnostic("material catalog", assets.Materials?.Failures);
            string? indexIssue = ResearchAssets.CatalogDiagnostic("texture use index", index.Failures);
            if (issue is not null)
            {
                list.Items.Add(new ListViewItem(["", issue, ""]));
            }
            if (indexIssue is not null)
            {
                list.Items.Add(new ListViewItem(["", indexIssue, ""]));
            }

            page.Text = issue is null && indexIssue is null
                ? $"Used by ({uses.Count:N0})"
                : $"Used by ({uses.Count:N0}, partial)";
        }
        catch (Exception error) when (ResearchAssets.ReadFault(error))
        {
            if (!token.IsCancellationRequested && !page.IsDisposed)
            {
                page.Text = "Used by (unavailable)";
                list.Items.Add(new ListViewItem(["", error.Message, ""]));
            }
        }
    }

    private async Task NavigateToSkeletonAsync(
        ResearchAssets assets,
        ulong root,
        CancellationToken token)
    {
        SkeletonBodyResolution? resolution;
        try
        {
            resolution = await assets.ResolveSkeletonAsync(root, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (ResearchAssets.ReadFault(error))
        {
            if (!token.IsCancellationRequested && !IsDisposed)
            {
                Status?.Invoke(
                    $"Skeleton 0x{root:X16} could not be resolved: {error.Message}");
            }

            return;
        }

        if (token.IsCancellationRequested || IsDisposed)
        {
            return;
        }

        if (resolution is null)
        {
            Status?.Invoke("The skeleton catalog is unavailable.");
            return;
        }

        if (!resolution.IsResolved || resolution.Entry is not { } entry)
        {
            Status?.Invoke(SkeletonResolutionMessage(root, resolution));
            return;
        }

        Navigate?.Invoke(new ResearchTarget(new ResearchAsset(null, null, null, entry)));
    }

    private static string SkeletonResolutionMessage(
        ulong root,
        SkeletonBodyResolution resolution)
    {
        if (resolution.Kind == BodyOccurrenceKind.Missing)
        {
            return SkinSkeletonText.Missing(root);
        }

        string reason = resolution.Kind switch
        {
            BodyOccurrenceKind.Ambiguous => "is ambiguous",
            BodyOccurrenceKind.Unavailable => "has no readable occurrence",
            _ => "could not be selected",
        };
        string diagnostics = string.Join(" ", resolution.Diagnostics);
        return diagnostics.Length == 0
            ? $"Skeleton 0x{root:X16} {reason}."
            : $"Skeleton 0x{root:X16} {reason}. {diagnostics}";
    }

    internal WorkspaceNavigationState CaptureState() =>
        _deferred && _pendingState is { } pending ? pending
            : (_material?.CaptureState() ?? _model?.CaptureState() ?? _state)
                with { InspectorTab = _tabs.SelectedTab?.Name };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_selection is not null)
            {
                _selection.Cancel();
                _selection.Dispose();
                _selection = null;
            }

            if (_preview is { } preview)
            {
                _assets?.ReleasePreview(preview);
                _preview = null;
            }
        }

        base.Dispose(disposing);
    }
}


