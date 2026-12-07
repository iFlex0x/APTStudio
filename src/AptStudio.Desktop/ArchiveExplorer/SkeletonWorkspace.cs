// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Links;
using AptStudio.Core.Skeletons;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class SkeletonWorkspace : UserControl
{
    private readonly ResearchAssets _assets;
    private readonly PreviewPipeline _preview;
    private readonly SkeletonEntry _entry;
    private readonly CancellationToken _lifetime;
    private readonly SkeletonView _view = new() { Dock = DockStyle.Fill };
    private readonly ListView _uses;
    private readonly Action<ResearchTarget> _openTarget;
    private Task? _usesTask;

    internal SkeletonWorkspace(
        ExplorerAppearance appearance,
        ResearchAssets assets,
        PreviewPipeline preview,
        SkeletonEntry entry,
        CancellationToken lifetime,
        Action<ResearchTarget> open)
    {
        _assets = assets;
        _preview = preview;
        _entry = entry;
        _lifetime = lifetime;
        Dock = DockStyle.Fill;
        appearance.Apply(_view);
        Controls.Add(_view);
        _view.UsedByRequested += (_, _) =>
            _ = AsyncFaults.Observe(ShowUsesAsync(), "skeleton use selection");
        HandleCreated += (_, _) => _view.SetDpiScale(DeviceDpi / 96f);
        DpiChangedAfterParent += (_, _) => _view.SetDpiScale(DeviceDpi / 96f);

        _uses = appearance.List("Skeleton users", ("Skin", 155), ("Archive", 135), ("Offset", 96),
            ("Binding", 74));
        _uses.ItemActivate += (_, _) => OpenUse();
        ToolStrip commands = appearance.Bar(
            ExplorerAppearance.Command("Open skin", OpenUse));
        Uses = new TabPage("Used by skins");
        Uses.Controls.AddRange([_uses, commands]);
        _openTarget = open;
    }

    internal TabPage Uses { get; }
    internal event Action? UsesRequested;

    internal async Task LoadAsync()
    {
        _view.SetMessage($"Skeleton 0x{_entry.NameHash:X16}", "Reading skeleton…");
        try
        {
            PreviewLoad<SkeletonPreviewData> loaded =
                await _preview.LoadSkeletonAsync(_entry);
            if (_lifetime.IsCancellationRequested || IsDisposed)
            {
                return;
            }

            if (!loaded.IsCurrent || loaded.Value is not { } skeleton)
            {
                _view.SetMessage(
                    $"Skeleton 0x{_entry.NameHash:X16}",
                    loaded.Error?.Message ?? "Skeleton preview unavailable.");
                return;
            }

            SkeletonData data = skeleton.Data;
            _view.SetSkeleton(
                $"Skeleton 0x{data.Head.NameHash:X16}",
                $"{Path.GetFileName(_entry.ArchivePath)} · 0x{_entry.Offset:X} · " +
                $"{data.Bones.Count:N0} bones",
                data);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (ResearchAssets.ReadFault(error))
        {
            if (!IsDisposed && !_lifetime.IsCancellationRequested)
            {
                _view.SetMessage($"Skeleton 0x{_entry.NameHash:X16}", error.Message);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!IsDisposed && !_lifetime.IsCancellationRequested)
            {
                _view.SetMessage(
                    $"Skeleton 0x{_entry.NameHash:X16}",
                    $"Unexpected preview failure: {error.Message}");
            }

            AsyncFaults.Report(error, "skeleton preview load");
        }
    }

    private Task LoadUsesAsync() => _usesTask ??= LoadUsesCoreAsync();

    internal Task EnsureUsesAsync() => LoadUsesAsync();

    private async Task LoadUsesCoreAsync()
    {
        SkinSkeletonIndex? index = await _assets.LoadSkinSkeletonsAsync();
        if (IsDisposed || _lifetime.IsCancellationRequested)
        {
            return;
        }

        if (_assets.SkinSkeletonsError is { } error)
        {
            _view.SetUsedBy(-1);
            _uses.Items.Add(new ListViewItem(["", error, "", ""]));
            return;
        }

        if (index is null)
        {
            _view.SetUsedBy(-1);
            _uses.Items.Add(new ListViewItem(
                ["", "Skin-skeleton index unavailable.", "", ""]));
            return;
        }

        IReadOnlyList<SkinSkeletonUse> uses = _assets.SkeletonUsedBy(_entry.NameHash);
        _view.SetUsedBy(uses.Count);
        foreach (SkinSkeletonUse use in uses)
        {
            _uses.Items.Add(new ListViewItem(
                [$"0x{use.NameHash:X16}", use.ArchiveName, $"0x{use.Row.Row.BodyOffset:X}",
                    use.HasSkeleton ? $"0x{use.SkeletonRoot:X16}" : "none"])
            {
                Tag = use,
            });
        }
        if (ResearchAssets.CatalogDiagnostic("skin-skeleton index", index.Failures) is { } issue)
        {
            _uses.Items.Add(new ListViewItem(["", issue, "", ""]));
            Uses.Text = "Used by (partial)";
        }
    }

    private async Task ShowUsesAsync()
    {
        await LoadUsesAsync();
        if (!IsDisposed)
        {
            UsesRequested?.Invoke();
            _uses.Focus();
        }
    }

    private void OpenUse()
    {
        if (_uses.SelectedItems.Count > 0
            && _uses.SelectedItems[0].Tag is SkinSkeletonUse use)
        {
            _openTarget(new ResearchTarget(new ResearchAsset(use.Row)));
        }
    }
}
