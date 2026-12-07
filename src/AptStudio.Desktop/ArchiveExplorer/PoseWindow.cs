// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal static class PoseWindow
{
    internal static void Open(
        ExplorerAppearance appearance,
        Form? owner,
        ResearchAssets assets,
        AssetEntry skin,
        ulong skeletonRoot)
    {
        Form window = new()
        {
            Text = $"Pose 0x{skin.NameHash:X16} · skeleton 0x{skeletonRoot:X16}",
            Icon = Theme.AppIcon,
            Size = new Size(1240, 900),
            MinimumSize = new Size(760, 560),
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
        };
        appearance.Apply(window);
        PoseView view = new(
            assets.Game.Profile,
            assets.Game.Assets,
            skin,
            skeletonRoot,
            showAnimation: false,
            session: assets.Game)
        {
            Dock = DockStyle.Fill,
        };
        window.Controls.Add(view);
        window.Shown += (_, _) =>
        {
            view.SetDpiScale(window.DeviceDpi / 96f);
            _ = AsyncFaults.Observe(view.LoadAsync(), "pose preview load");
        };
        window.DpiChanged += (_, _) => view.SetDpiScale(window.DeviceDpi / 96f);
        window.Show(owner);
    }
}
