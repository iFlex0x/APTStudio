// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class AnimationWorkspace : UserControl
{
    private readonly ExplorerAppearance _appearance;
    private readonly ExplorerAssets _assets;
    private readonly AssetEntry _clip;
    private readonly AnimationInspector _inspector;
    private bool _largeOpen;

    internal AnimationWorkspace(
        ExplorerAppearance appearance,
        ExplorerAssets assets,
        AssetEntry clip)
    {
        _appearance = appearance;
        _assets = assets;
        _clip = clip;
        Dock = DockStyle.Fill;
        _inspector = new AnimationInspector { Dock = DockStyle.Fill };
        _inspector.LargeRequested += (_, state) => OpenLarge(state);
        Controls.Add(_inspector);
        _inspector.SetClip(clip, assets.Game.Assets, assets.Game.Profile, assets.Game);
    }

    internal TabPage Diagnostics => _inspector.Diagnostics;

    private void OpenLarge(AnimationLargeState state)
    {
        if (_largeOpen)
        {
            return;
        }

        AssetEntry? skin = _assets.FindSkin(
            state.SkinHash,
            state.SkinArchivePath,
            state.SkinBodyArchivePath ?? state.SkinArchivePath,
            state.SkinBodyOffset);
        if (skin is null)
        {
            MessageBox.Show(
                FindForm(),
                "The preview skin is no longer indexed.",
                "Animation preview",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        Form window = new()
        {
            Text = $"Animation 0x{_clip.NameHash:X16}",
            Icon = Theme.AppIcon,
            Size = new Size(1180, 860),
            MinimumSize = new Size(640, 480),
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
        };
        _appearance.Apply(window);
        AnimationLargeView view = new() { Dock = DockStyle.Fill };
        window.Controls.Add(view);
        window.FormClosed += (_, _) => _largeOpen = false;
        _largeOpen = true;
        view.ShowState(_assets.Game.Profile, _assets.Game.Assets, skin, _clip, state);
        window.Show(FindForm());
    }
}
