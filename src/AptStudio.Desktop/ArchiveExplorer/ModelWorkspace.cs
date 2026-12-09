// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Links;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;
using AptStudio.Desktop;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class ModelWorkspace : UserControl
{
    private const string PreviewLimitation =
        "inspection render; stored normals where present, slot 0 RGB only; "
        + "alpha, blend and decal layers are not applied";
    private readonly ResearchAssets _assets;
    private readonly ResearchTarget _target;
    private readonly WorkspaceNavigationState _initialState;
    private readonly CancellationToken _lifetime;
    private readonly Action<string, string> _property;
    private readonly Action<ResearchTarget> _open;
    private readonly PreviewPipeline _pipeline;
    private readonly ListView _links;
    private readonly ListView? _usedBy;
    private readonly MeshView? _mesh;
    private readonly SkinCompositeView? _skin;
    private readonly ToolStripButton? _wireframe;
    private readonly ToolStripButton? _pose;
    private readonly ToolStripButton? _skeleton;
    private readonly ToolStripButton? _openSkins;
    private readonly Label _message = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        BackColor = ExplorerAppearance.Canvas, ForeColor = Theme.Muted,
    };
    private readonly ToolStripLabel _state = new();
    private readonly bool _isSkin;
    private ulong _skeletonRoot;
    private Task? _usesTask;

    internal ModelWorkspace(
        ExplorerAppearance appearance, ResearchAssets assets, PreviewPipeline pipeline,
        ResearchTarget target, WorkspaceNavigationState? state, CancellationToken lifetime,
        Action<string, string> property, Action<ResearchTarget> open)
    {
        _assets = assets;
        _target = target;
        _initialState = state ?? new WorkspaceNavigationState();
        _lifetime = lifetime;
        _property = property;
        _open = open;
        _pipeline = pipeline;
        _isSkin = target.Asset.Type == AssetTypes.Skin;
        ToolStripButton export = ExplorerAppearance.Command(
            _isSkin ? "Export whole skin…" : "Export mesh…", () => ExportRequested?.Invoke());
        export.Enabled = target.Asset.BodyAvailable;
        Dock = DockStyle.Fill;
        if (_isSkin)
        {
            _skin = new SkinCompositeView { Dock = DockStyle.Fill, Visible = false };
            if (_initialState.MeshCamera is { } camera)
            {
                _skin.SetCamera(camera);
            }
            _links = appearance.List("Skin parts", ("Part", 43), ("Mesh name", 149), ("Vertices", 59),
                ("Material name", 149), ("Source", 110));
            _links.SelectedIndexChanged += (_, _) =>
                _skin.Select(_links.SelectedIndices.Count > 0 ? _links.SelectedIndices[0] : -1);
            _pose = ExplorerAppearance.Command("Pose", () => OpenPose());
            _pose.Enabled = false;
            _skeleton = ExplorerAppearance.Command("Open skeleton", () => OpenSkeleton());
            _skeleton.Enabled = false;
            ToolStrip bar = appearance.Bar(ExplorerAppearance.Command("Whole skin", () =>
            {
                _links.SelectedIndices.Clear();
                _skin.Select(-1);
            }), ExplorerAppearance.Command("Frame", _skin.Frame),
                new ToolStripSeparator(), export, _pose, _skeleton, new ToolStripSeparator(), _state);
            Controls.AddRange([_message, _skin, bar]);
            Detail = new TabPage("Parts");
        }
        else
        {
            _mesh = new MeshView
            {
                Dock = DockStyle.Fill, BackColor = ExplorerAppearance.Canvas, AccessibleName = "Textured mesh preview", Visible = false,
            };
            _links = appearance.List("Model dependencies", ("Dependency", 130), ("Hash", 148),
                ("Archive", 116), ("Body offset", 97));
            _wireframe = new ToolStripButton("Wireframe") { CheckOnClick = true };
            _wireframe.CheckedChanged += (_, _) =>
                _mesh.SetWireframe(_wireframe.Checked);
            _openSkins = ExplorerAppearance.Command("Used by skins", () => UsesRequested?.Invoke());
            _openSkins.Enabled = false;
            ToolStrip bar = appearance.Bar(ExplorerAppearance.Command("Frame", _mesh.Fit), _wireframe,
                new ToolStripSeparator(), export, _openSkins, new ToolStripSeparator(), _state);
            Controls.AddRange([_message, _mesh, bar]);
            Detail = new TabPage("Dependencies");
            _usedBy = appearance.List("Skinned by", ("Skin", 155), ("Archive", 135), ("Offset", 96));
            _usedBy.ItemActivate += (_, _) => OpenUsedBy();
            ToolStrip usedByCommands = appearance.Bar(
                ExplorerAppearance.Command("Open skin", OpenUsedBy));
            UsedBy = new TabPage("Used by skins");
            UsedBy.Controls.AddRange([_usedBy, usedByCommands]);
        }

        ToolStrip commands = appearance.Bar(ExplorerAppearance.Command(
            _isSkin ? "Open selected mesh" : "Open selected asset", OpenSelected));
        Detail.Controls.AddRange([_links, commands]);
        _links.ItemActivate += (_, _) => OpenSelected();
    }

    internal TabPage Detail { get; }
    internal TabPage? UsedBy { get; }
    internal event Action<ulong>? PoseRequested;
    internal event Action<ulong>? SkeletonRequested;
    internal event Action? UsesRequested;
    internal event Action? ExportRequested;

    internal async Task LoadAsync()
    {
        if (_target.Asset.Entry is not { BodyAvailable: true } entry)
        {
            _message.Text = "Body unavailable. See Properties.";
            return;
        }

        _message.Text = _isSkin ? "Loading skin parts…" : "Loading mesh…";
        try
        {
            if (_isSkin)
            {
                await LoadSkinAsync(entry);
            }
            else
            {
                await LoadMeshAsync(entry);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded or externally canceled loads are not presentation failures.
        }
        catch (Exception error) when (ResearchAssets.ReadFault(error))
        {
            if (Current)
            {
                _message.Text = error.Message;
                _state.Text = "Preview unavailable";
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Unexpected failures keep the workspace truthful instead of leaving a
            // "Loading…/Resolving textures…" label behind after the task ends.
            if (Current)
            {
                _message.Text = $"Unexpected preview failure: {error.Message}";
                _message.Visible = true;
                _state.Text = "Preview failed";
            }

            AsyncFaults.Report(error, _isSkin ? "skin preview load" : "mesh preview load");
        }
    }

    private bool Current => !IsDisposed && !_lifetime.IsCancellationRequested;

    private async Task LoadMeshAsync(AssetEntry entry)
    {
        string key = _target.Owner is { } owner ? $"{owner.Key}:{_target.Part}" : "direct";
        PreviewLoad<MeshPreviewData> loaded = await _pipeline.LoadMeshAsync(entry, key);
        if (!Current)
        {
            return;
        }

        if (!loaded.IsCurrent || loaded.Value is not { } mesh)
        {
            _message.Text = loaded.Error?.Message ?? "Mesh preview unavailable.";
            return;
        }

        MeshSurface surface = mesh.Surface;
        _property("Vertices", $"{surface.Geometry.Positions.Length:N0}");
        _property("Triangles", $"{surface.Geometry.Indices.Length / 3:N0}");
        _property("Draws", $"{surface.Draws.Count:N0}");
        _property("Material names", $"{surface.MaterialNames.Count:N0}");
        if (surface.Geometry.Indices.IsEmpty)
        {
            _message.Text = "This mesh has no triangles to preview.";
            return;
        }

        _mesh!.SetMesh(surface.Geometry);
        if (_initialState.MeshCamera is { } camera)
        {
            _mesh.SetCamera(camera);
        }

        if (_initialState.MeshWireframe && _wireframe is not null)
        {
            _wireframe.Checked = true;
        }

        _mesh.Visible = true;
        _message.Visible = false;
        _state.Text = "Resolving material bindings…";
        PreviewTextureOutcome outcome = await _pipeline.ResolveMeshTexturesAsync(
            mesh, key, token => ResolveContextAsync(surface, entry, token));
        if (!Current || !outcome.IsCurrent)
        {
            return;
        }

        ModelSurfaceTextures? result = outcome.Textures?.Surfaces.FirstOrDefault();
        int textures = result?.Textures.Count(texture => texture is not null) ?? 0;
        int hidden = result?.HiddenDraws.Count ?? 0;
        int neutral = result?.NeutralDraws.Count ?? 0;
        int auxiliary = result?.AuxiliaryDraws.Count ?? 0;
        int transparent = Math.Max(0, hidden - auxiliary);
        if (result is not null && (textures > 0 || hidden > 0))
        {
            _mesh.SetSurface(new SurfaceTextureSource(
                surface, result.Textures, result.HiddenDraws));
        }

        int unresolved = Math.Max(0, surface.Draws.Count - textures - hidden);
        _state.Text = textures > 0
            ? $"{textures:N0}/{surface.Draws.Count:N0} draws textured"
                + (neutral > 0 ? $" · {neutral:N0} neutral white" : "")
                + (auxiliary > 0 ? $" · {auxiliary:N0} auxiliary hidden" : "")
                + (transparent > 0 ? $" · {transparent:N0} transparent" : "")
                + (unresolved > 0 ? $" · {unresolved:N0} unresolved" : "")
            : hidden > 0
                ? $"{hidden:N0}/{surface.Draws.Count:N0} transparent · shaded"
                : "Shaded · no verified texture";
        _property("Shading", _state.Text);
        _property("Preview shading", PreviewLimitation);
        if (result is { Diagnostics.Count: > 0 } diagnosed)
        {
            _property(
                "Texture issues",
                string.Join(" ", diagnosed.Diagnostics.Take(4)));
        }

        if (outcome.Error is { } problem)
        {
            _property("Texture read", problem.Message);
        }

        ShowMeshLinks(surface, result?.Evidence);
        if (_openSkins is not null)
        {
            _openSkins.Enabled = true;
        }
    }

    internal Task EnsureUsesAsync() =>
        _usesTask ??= _target.Asset.Entry is { } entry
            ? LoadMeshUsesAsync(entry)
            : Task.CompletedTask;

    private async Task<ModelSurfaceContext?> ResolveContextAsync(
        MeshSurface surface,
        AssetEntry entry,
        CancellationToken cancellationToken)
    {
        if (_target.Owner is { } owner)
        {
            SkinPreviewPart part = owner.Parts[_target.Part];
            return ModelPreviewSources.SkinPart(entry, surface, owner.Entry, part.Row.Index, part.Packets);
        }

        if (surface.Draws.Count <= 1)
        {
            return ModelPreviewSources.Direct(entry, surface);
        }

        if (surface.MaterialNames.Count == 0)
        {
            return null;
        }

        try
        {
            BodyOccurrenceResolution resolution = await Task.Run(
                () => _assets.Game.MeshBodies.Resolve(entry.NameHash, cancellationToken),
                cancellationToken);
            if (!resolution.IsResolved
                || !resolution.AcceptedRows.Any(row => SameOccurrence(row, entry))
                || !Current)
            {
                // Keep the surface so the dependency resolver can report the
                // exact draw/name/packet mismatch instead of hiding it behind
                // a generic shaded preview.
                return ModelPreviewSources.Direct(entry, surface);
            }

            await _assets.LoadSkinLinksAsync();
            if (!Current || cancellationToken.IsCancellationRequested
                || _assets.SkinLinks is not { } links
                || !links.ByMesh.TryGetValue(entry.NameHash, out IReadOnlyList<SkinLinkEntry>? owners)
                || owners.Count != 1)
            {
                return ModelPreviewSources.Direct(entry, surface);
            }

            SkinLinkEntry skinOwner = owners[0];
            if (!skinOwner.Row.BodyAvailable)
            {
                return ModelPreviewSources.Direct(entry, surface);
            }

            SkinPreviewData skin = await SkinPreviewReader.ReadAsync(
                skinOwner.Row,
                BrowserKeys.Skin(skinOwner.Row),
                _assets.Game.MeshBodies,
                cancellationToken);
            List<MeshOwnerCandidate> candidates = [];
            foreach (SkinPreviewPart part in skin.Parts)
            {
                if (part.Row.MeshHash != entry.NameHash || part.Mesh.Entry is not { } bound
                    || !resolution.AcceptedRows.Any(row => SameOccurrence(row, bound)))
                {
                    continue;
                }

                candidates.Add(new MeshOwnerCandidate(
                    skinOwner.Row.ArchivePath,
                    skinOwner.Row.BodyArchivePath,
                    skinOwner.Row.Row,
                    part.Row.Index,
                    part.Packets)
                {
                    Revision = skinOwner.Row.Revision,
                });
            }

            MeshOwnerCandidate? chosen = MeshOwnerPolicy.Choose(candidates);
            return chosen is null
                ? ModelPreviewSources.Direct(entry, surface)
                : ModelPreviewSources.Owned(entry, surface, chosen);
        }
        catch (Exception error) when (ResearchAssets.ReadFault(error)
            || error is AmbiguousBodyException)
        {
            return ModelPreviewSources.Direct(entry, surface);
        }
    }

    private async Task LoadMeshUsesAsync(AssetEntry entry)
    {
        await _assets.LoadSkinLinksAsync();
        if (!Current || _usedBy is null)
        {
            return;
        }

        if (_assets.SkinLinksError is { } error)
        {
            _usedBy.Items.Add(new ListViewItem(["", error, "", ""]));
            _property("Skinned by", "Unavailable");
            return;
        }

        IReadOnlyList<SkinLinkEntry> uses = _assets.MeshUsedBy(entry.NameHash);
        foreach (SkinLinkEntry use in uses)
        {
            _usedBy.Items.Add(new ListViewItem(
                [$"0x{use.NameHash:X16}", use.ArchiveName, $"0x{use.Row.Row.BodyOffset:X}"])
            {
                Tag = use,
            });
        }

        if (ResearchAssets.CatalogDiagnostic("skin link index", _assets.SkinLinks?.Failures) is { } issue)
        {
            _usedBy.Items.Add(new ListViewItem(["", issue, "", ""]));
            _property("Skinned by", $"{uses.Count:N0} (partial)");
        }
        else
        {
            _property("Skinned by", $"{uses.Count:N0}");
        }
    }

    private void ShowMeshLinks(MeshSurface surface, ModelDependencyResolution? evidence)
    {
        if (evidence is null)
        {
            foreach (ulong hash in surface.MaterialNames.Distinct())
            {
                foreach (MaterialEntry candidate in (_assets.Materials?.Entries ?? [])
                    .Where(row => row.NameHash == hash))
                {
                    AddLink("Material candidate", new ResearchAsset(null, candidate));
                }
            }

            return;
        }

        foreach (ModelDrawDependency draw in evidence.Draws)
        {
            if (draw.Material is { } material)
            {
                AddLink("Material", new ResearchAsset(null, material));
            }
            else
            {
                foreach (MaterialEntry candidate in draw.MaterialCandidates)
                {
                    AddLink("Material candidate", new ResearchAsset(null, candidate));
                }
            }

            if (draw.Texture.Selected is { } texture)
            {
                AddLink("Diffuse texture", new ResearchAsset(texture));
            }
            else
            {
                foreach (AssetEntry candidate in draw.Texture.Candidates)
                {
                    AddLink("Texture candidate", new ResearchAsset(candidate));
                }
            }
        }
    }

    private void AddLink(string role, ResearchAsset asset)
    {
        ResearchTarget target = new(asset);
        if (_links.Items.Cast<ListViewItem>().Any(item => Equals(item.Tag, target)))
        {
            return;
        }

        _links.Items.Add(new ListViewItem([role, asset.HashText, asset.Archive, $"0x{asset.Offset:X}"])
        {
            Tag = target,
        });
    }

    private async Task LoadSkinAsync(AssetEntry entry)
    {
        PreviewLoad<SkinPreviewData> loaded = await _pipeline.LoadSkinAsync(entry, _assets.Game.MeshBodies);
        if (!Current)
        {
            return;
        }

        if (!loaded.IsCurrent || loaded.Value is not { } skin)
        {
            _message.Text = loaded.Error?.Message ?? "Skin preview unavailable.";
            return;
        }

        MeshGeometry?[] parts = skin.Parts.Select(part => part.Mesh.Geometry).ToArray();
        _property("Parts", $"{parts.Length:N0}");
        _property("Skin bones", $"{skin.Skin.Bones.Length:N0}");
        _property("Skeleton", SkinSkeletonText.Text(skin.Binding, skin.BindingError));
        _skeletonRoot = skin.Binding is { HasSkeleton: true } binding ? binding.SkeletonRoot : 0;
        if (_pose is not null)
        {
            _pose.Enabled = _skeletonRoot != 0;
        }

        if (_skeleton is not null)
        {
            _skeleton.Enabled = _skeletonRoot != 0;
        }

        List<(int Index, ModelSurfaceContext Context)> contexts = [];
        for (int i = 0; i < parts.Length; i++)
        {
            SkinPreviewPart part = skin.Parts[i];
            AssetEntry? mesh = part.Mesh.Entry;
            _links.Items.Add(new ListViewItem(
                [$"{part.Row.Index}", $"0x{part.Row.MeshHash:X16}", $"{part.Row.Vertices:N0}",
                    $"0x{part.Row.MaterialHash:X16}", mesh is null ? "Unresolved" : Path.GetFileName(mesh.ArchivePath)])
            {
                Tag = mesh is null ? null : new ResearchTarget(new ResearchAsset(mesh), skin, i),
            });
            if (mesh is not null && part.Mesh.Surface is { } surface
                && ModelPreviewSources.SkinPart(mesh, surface, entry, part.Row.Index, part.Packets) is { } context)
            {
                contexts.Add((i, context));
            }
        }

        int selectedPart = _initialState.SkinPart >= 0 && _initialState.SkinPart < parts.Length
            ? _initialState.SkinPart
            : -1;
        if (skin.Diagnostics.Count > 0)
        {
            _property("Mesh issues", string.Join(" ", skin.Diagnostics.Take(4)));
        }

        if (selectedPart >= 0)
        {
            _links.Items[selectedPart].Selected = true;
            _links.EnsureVisible(selectedPart);
        }

        // Render once with the final texture set. Showing an untextured
        // composite first would make the same 74-part body render twice.
        _message.Text = "Resolving textures…";
        _state.Text = $"{parts.Length:N0} parts · resolving textures…";
        PreviewTextureOutcome result = await _pipeline.ResolveSkinTexturesAsync(skin, skin.Key,
            contexts.Select(part => part.Context).ToArray());
        if (!Current || !result.IsCurrent)
        {
            return;
        }

        if (result.Error is { } textureError)
        {
            _property("Texture read", textureError.Message);
        }

        SurfaceTextureSource?[] surfaces = new SurfaceTextureSource?[parts.Length];
        int paintedDraws = 0;
        int hiddenDraws = 0;
        int neutralDraws = 0;
        int auxiliaryDraws = 0;
        int texturedParts = 0;
        int totalDraws = 0;
        int activePart = _links.SelectedIndices.Count > 0 ? _links.SelectedIndices[0] : -1;
        if (result.Textures is { } textures)
        {
            for (int i = 0; i < contexts.Count; i++)
            {
                ModelSurfaceTextures painted = textures.Surfaces[i];
                // Hidden-only parts still need a source so the renderer can
                // suppress their draws, but they do not count as textured.
                bool paintedPart = painted.Textures.Any(texture => texture is not null);
                totalDraws += painted.Textures.Count;
                paintedDraws += painted.Textures.Count(texture => texture is not null);
                hiddenDraws += painted.HiddenDraws.Count;
                neutralDraws += painted.NeutralDraws.Count;
                auxiliaryDraws += painted.AuxiliaryDraws.Count;
                if (paintedPart)
                {
                    texturedParts++;
                }

                if (paintedPart || painted.HiddenDraws.Count > 0)
                {
                    surfaces[contexts[i].Index] = new SurfaceTextureSource(
                        contexts[i].Context.Surface, painted.Textures, painted.HiddenDraws);
                }
            }

            _skin!.SetParts(parts, activePart, surfaces, skin.Key);
            if (textures.Diagnostics.Count > 0)
            {
                _property(
                    "Texture issues",
                    string.Join(" ", textures.Diagnostics.Take(4)));
            }
        }
        else
        {
            _skin!.SetParts(parts, activePart, contentKey: skin.Key);
        }

        _skin.Visible = true;
        _message.Visible = false;
        if (result.Textures is null)
        {
            _state.Text = $"{parts.Length:N0} parts · shaded";
        }
        else
        {
            int untextured = Math.Max(0, totalDraws - paintedDraws - hiddenDraws);
            int transparentDraws = Math.Max(0, hiddenDraws - auxiliaryDraws);
            _state.Text = $"{parts.Length:N0} parts · {texturedParts:N0} textured"
                + (neutralDraws > 0 ? $" · {neutralDraws:N0} neutral white" : "")
                + (auxiliaryDraws > 0 ? $" · {auxiliaryDraws:N0} auxiliary hidden" : "")
                + (transparentDraws > 0 ? $" · {transparentDraws:N0} transparent" : "")
                + (untextured > 0 ? $" · {untextured:N0} untextured draw(s)" : "");
        }

        _property("Shading", _state.Text);
        _property("Preview shading", PreviewLimitation);
    }

    private void OpenSelected()
    {
        if (_links.SelectedItems.Count > 0 && _links.SelectedItems[0].Tag is ResearchTarget target)
        {
            _open(target);
        }
    }

    private void OpenUsedBy()
    {
        if (_usedBy is { SelectedItems.Count: > 0 } list && list.SelectedItems[0].Tag is SkinLinkEntry use)
        {
            _open(new ResearchTarget(new ResearchAsset(use.Row)));
        }
    }

    private void OpenPose()
    {
        if (_skeletonRoot != 0)
        {
            PoseRequested?.Invoke(_skeletonRoot);
        }
    }

    private void OpenSkeleton()
    {
        if (_skeletonRoot != 0)
        {
            SkeletonRequested?.Invoke(_skeletonRoot);
        }
    }

    internal WorkspaceNavigationState CaptureState() =>
        _isSkin
            ? new WorkspaceNavigationState(
                SkinPart: _links.SelectedIndices.Count > 0 ? _links.SelectedIndices[0] : -1,
                MeshCamera: _skin?.Camera)
            : new WorkspaceNavigationState(
                MeshCamera: _mesh?.Camera,
                MeshWireframe: _mesh?.Wireframe ?? false);

    private static bool SameOccurrence(AssetEntry left, AssetEntry right) =>
        AssetOccurrenceKey.TryCreate(left, out AssetOccurrenceKey first, out _)
        && AssetOccurrenceKey.TryCreate(right, out AssetOccurrenceKey second, out _)
        && first == second;
}
