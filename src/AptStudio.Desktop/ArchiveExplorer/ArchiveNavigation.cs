// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class ArchiveNavigation
{
    private readonly TreeView _tree = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, AccessibleName = "Archive tree",
    };
    private string? _root;
    private HashSet<string> _paths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TreeNode> _nodes = new(StringComparer.Ordinal);
    private bool _updating;

    internal ArchiveNavigation(ExplorerAppearance appearance)
    {
        appearance.Apply(_tree);
        _tree.AfterSelect += (_, e) =>
        {
            if (!_updating)
            {
                Changed?.Invoke(e.Node?.Tag as string);
            }
        };
    }

    internal Control Control => _tree;
    internal event Action<string?>? Changed;

    internal void SetArchives(string root, IReadOnlyList<AssetArchive> archives, string? selection) =>
        SetArchives(root, archives, [], selection);

    internal void SetArchives(
        string root,
        IReadOnlyList<AssetArchive> archives,
        IEnumerable<string> additionalPaths,
        string? selection)
    {
        string[] paths = archives
            .Select(archive => archive.Path)
            .Concat(additionalPaths)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToArray();
        if (string.Equals(_root, root, StringComparison.Ordinal)
            && _paths.SetEquals(paths))
        {
            // Same source set: keep the user's expansion and selection instead of
            // rebuilding on every debounced query.
            Select(selection);
            return;
        }

        HashSet<string> expanded = ExpandedNames();
        _root = root;
        _paths = new HashSet<string>(paths, StringComparer.Ordinal);
        _updating = true;
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        _nodes.Clear();
        if (root.Length == 0)
        {
            _tree.EndUpdate();
            _updating = false;
            return;
        }

        TreeNode game = new("Resonance") { Name = root };
        _tree.Nodes.Add(game);
        _nodes.Add(root, game);
        foreach (string source in paths)
        {
            TreeNode parent = game;
            string path = root;
            foreach (string part in Path.GetRelativePath(root, source).Split(Path.DirectorySeparatorChar))
            {
                path = Path.Combine(path, part);
                if (!_nodes.TryGetValue(path, out TreeNode? node))
                {
                    node = new TreeNode(part) { Name = path, Tag = path };
                    parent.Nodes.Add(node);
                    _nodes.Add(path, node);
                }

                parent = node;
            }
        }

        game.Expand();
        if (expanded.Count > 0)
        {
            RestoreExpanded(game, expanded);
        }

        _tree.EndUpdate();
        _updating = false;
        Select(selection);
    }

    private HashSet<string> ExpandedNames()
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        void Walk(TreeNode node)
        {
            if (node.IsExpanded)
            {
                names.Add(node.Name);
            }

            foreach (TreeNode child in node.Nodes)
            {
                Walk(child);
            }
        }

        foreach (TreeNode node in _tree.Nodes)
        {
            Walk(node);
        }

        return names;
    }

    private static void RestoreExpanded(TreeNode node, HashSet<string> expanded)
    {
        if (expanded.Contains(node.Name) && node.Nodes.Count > 0)
        {
            node.Expand();
        }

        foreach (TreeNode child in node.Nodes)
        {
            RestoreExpanded(child, expanded);
        }
    }

    internal void Select(string? path)
    {
        if (_root is null || _root.Length == 0)
        {
            return;
        }

        if (_nodes.TryGetValue(path ?? _root, out TreeNode? node))
        {
            _updating = true;
            _tree.SelectedNode = node;
            node.EnsureVisible();
            _updating = false;
        }
    }
}


