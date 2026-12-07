// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Materials;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class MaterialWorkspace : UserControl
{
    private readonly ResearchAssets _assets;
    private readonly MaterialEntry _entry;
    private readonly CancellationToken _lifetime;
    private readonly Action<string, string> _property;
    private readonly Action<ResearchTarget> _open;
    private readonly Func<MaterialSlot, TextureOccurrence?, CancellationToken,
        Task<MaterialSlotResolution>> _resolveSlot;
    private readonly TextureCanvas _texture;
    private readonly ListView _slots;
    private readonly ToolStripComboBox _occurrences = new()
    {
        AutoSize = false,
        // Keep the occurrence selector visible beside the slot label and the
        // open-texture command in the narrow inspector pane.
        Width = 190,
        DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Texture occurrence",
    };
    private readonly ToolStripButton _openTexture;
    private readonly ToolStripLabel _slotName = new();
    private readonly Label _evidence = new()
    {
        Dock = DockStyle.Bottom, Height = 36, AutoEllipsis = true,
        Padding = new Padding(8, 0, 8, 0), TextAlign = ContentAlignment.MiddleLeft,
    };
    private readonly int _initialSlot;
    private readonly TextureOccurrence? _initialCopy;
    private AssetEntry? _selectedTexture;
    private TextureOccurrence? _userCopy;
    private IReadOnlyList<TextureOccurrence> _occurrenceCandidates = [];
    private MaterialSlot? _occurrenceSlot;
    private CancellationTokenSource? _slotRequest;
    private int _slotIndex = -1;
    private int _slotVersion;
    private bool _suppress;
    private bool _suppressOccurrence;

    internal MaterialWorkspace(
        ExplorerAppearance appearance, ResearchAssets assets, MaterialEntry entry,
        WorkspaceNavigationState? state, CancellationToken lifetime,
        Action<string, string> property, Action<ResearchTarget> open,
        Func<MaterialSlot, TextureOccurrence?, CancellationToken, Task<MaterialSlotResolution>>?
            resolveSlot = null)
    {
        _assets = assets;
        _entry = entry;
        _initialSlot = state?.MaterialSlot ?? -1;
        _initialCopy = state?.MaterialCopy;
        _lifetime = lifetime;
        _property = property;
        _open = open;
        _resolveSlot = resolveSlot ?? _assets.ResolveSlotAsync;
        Dock = DockStyle.Fill;
        appearance.Apply(_evidence);
        _texture = new TextureCanvas(appearance, lifetime);
        _texture.ExportRequested += () =>
        {
            if (_selectedTexture is { } texture)
            {
                ExportRequested?.Invoke(texture);
            }
        };
        appearance.Apply(_occurrences.ComboBox);
        _occurrences.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressOccurrence || _occurrences.SelectedIndex <= 0
                || _occurrenceSlot is not { } slot
                || _occurrenceCandidates.Count == 0)
            {
                return;
            }

            int index = _occurrences.SelectedIndex - 1;
            if (index < _occurrenceCandidates.Count)
            {
                _ = AsyncFaults.Observe(
                    ApplySlotAsync(slot, _occurrenceCandidates[index]),
                    "material copy selection");
            }
        };
        _openTexture = ExplorerAppearance.Command("Open texture", OpenTexture);
        ToolStrip bar = appearance.Bar(_slotName, new ToolStripSeparator(), _occurrences, _openTexture);
        Controls.AddRange([_texture, _evidence, bar]);
        _slots = appearance.List("Material slots", ("Slot", 46), ("Role", 167), ("Texture hash", 151), ("Candidates", 74));
        _slots.SelectedIndexChanged += (_, _) =>
        {
            if (_suppress || _slots.SelectedItems.Count == 0
                || _slots.SelectedItems[0].Tag is not MaterialSlot slot)
            {
                return;
            }

            _ = AsyncFaults.Observe(
                ApplySlotAsync(
                    slot,
                    _slotIndex == slot.Index ? _userCopy : null),
                "material slot selection");
        };
        _slots.ItemActivate += (_, _) => OpenTexture();
        Slots = new TabPage("Texture slots");
        Slots.Controls.Add(_slots);
    }

    internal TabPage Slots { get; }

    /// <summary>
    /// Raised when the previewed texture is authorized for export. The
    /// receiving pane supplies the session, destination and freshness checks.
    /// </summary>
    internal event Action<AssetEntry>? ExportRequested;

    internal async Task LoadAsync()
    {
        _openTexture.Enabled = false;
        _occurrences.Enabled = false;
        _texture.Select(null, "Reading material…");
        try
        {
            MaterialData material = await Task.Run(() =>
            {
                using FileStream stream = new(_entry.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return MaterialDecoder.Read(stream, _entry);
            }, _lifetime);
            if (_lifetime.IsCancellationRequested || IsDisposed)
            {
                return;
            }

            _property("Material code", material.Code);
            _property("Version", $"{material.Version}");
            _property("Texture slots", $"{material.Slots.Count:N0}");
            foreach (MaterialSlot slot in material.Slots)
            {
                int count = _assets.CountTextureCandidates(slot.TextureHash);
                _slots.Items.Add(new ListViewItem(
                    [$"{slot.Index}", slot.Role.Authoring, $"0x{slot.TextureHash:X16}", $"{count:N0}"])
                {
                    Tag = slot,
                });
            }

            if (material.Slots.Count == 0)
            {
                _texture.Select(null, "This material has no filled texture slots.");
                return;
            }

            int index = _initialSlot >= 0
                ? material.Slots.Select((slot, item) => (slot, item))
                    .Where(pair => pair.slot.Index == _initialSlot)
                    .Select(pair => pair.item)
                    .DefaultIfEmpty(0)
                    .First()
                : 0;
            _suppress = true;
            try
            {
                _slots.Items[index].Selected = true;
            }
            finally
            {
                _suppress = false;
            }

            TextureOccurrence? initial = material.Slots[index].Index == _initialSlot
                ? _initialCopy
                : null;
            await ApplySlotAsync(material.Slots[index], initial);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (ResearchAssets.ReadFault(error))
        {
            if (!_lifetime.IsCancellationRequested && !IsDisposed)
            {
                _texture.Select(null, error.Message);
            }
        }
    }

    private async Task ApplySlotAsync(
        MaterialSlot slot,
        TextureOccurrence? chosen)
    {
        int version = ++_slotVersion;
        _slotRequest?.Cancel();
        _slotRequest?.Dispose();
        CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(
            _lifetime);
        _slotRequest = request;
        _slotIndex = slot.Index;
        _userCopy = chosen;
        _selectedTexture = null;
        _slotName.Text = $"Slot {slot.Index} · {slot.Role.Binding}";
        _openTexture.Enabled = false;
        _occurrences.Enabled = false;
        _occurrenceSlot = null;
        _occurrenceCandidates = [];
        _suppressOccurrence = true;
        try
        {
            _occurrences.Items.Clear();
            _occurrences.Items.Add("Resolving texture copies…");
            _occurrences.SelectedIndex = 0;
        }
        finally
        {
            _suppressOccurrence = false;
        }

        _evidence.Text = "Resolving texture copies…";
        _texture.Select(null, _evidence.Text);
        try
        {
            MaterialSlotResolution resolution = await _resolveSlot(slot, chosen, request.Token);
            if (version != _slotVersion || request.IsCancellationRequested
                || _lifetime.IsCancellationRequested || IsDisposed)
            {
                return;
            }

            _selectedTexture = resolution.Selected is { } exact
                ? _assets.FindTexture(exact)
                : null;
            _openTexture.Enabled = _selectedTexture is not null;
            _occurrenceSlot = slot;
            _occurrenceCandidates = resolution.Candidates;
            _suppressOccurrence = true;
            try
            {
                _occurrences.Items.Clear();
                _occurrences.Items.Add("Choose occurrence");
                foreach (TextureOccurrence candidate in resolution.Candidates)
                {
                    _occurrences.Items.Add(
                        MaterialCopyText.Label(candidate, resolution.Candidates));
                }

                int selectedIndex = resolution.Selected is { } active
                    ? FindOccurrence(resolution.Candidates, active)
                    : -1;
                _occurrences.SelectedIndex = selectedIndex >= 0 ? selectedIndex + 1 : 0;
            }
            finally
            {
                _suppressOccurrence = false;
            }

            _occurrences.Enabled = resolution.Candidates.Count > 0;
            _evidence.Text = resolution.Candidates.Count == 0
                ? "No texture occurrence matches this slot hash."
                : resolution.Context;
            _texture.Select(_selectedTexture?.Texture, _selectedTexture is null
                ? _evidence.Text
                : "The selected texture occurrence cannot be previewed.");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (ResearchAssets.ReadFault(error))
        {
            if (version == _slotVersion && !IsDisposed && !_lifetime.IsCancellationRequested)
            {
                _evidence.Text = error.Message;
                _texture.Select(null, error.Message);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (version == _slotVersion && !IsDisposed && !_lifetime.IsCancellationRequested)
            {
                string message = $"Unexpected slot failure: {error.Message}";
                _evidence.Text = message;
                _texture.Select(null, message);
            }

            AsyncFaults.Report(error, "material slot resolution");
        }
    }

    internal Task ApplySlotForTestAsync(MaterialSlot slot, TextureOccurrence? chosen) =>
        ApplySlotAsync(slot, chosen);

    internal string EvidenceTextForTest => _evidence.Text;

    /// <summary>
    /// True only while this workspace still previews the exact occurrence it is
    /// exporting. Slot and occurrence changes clear the selection before their
    /// asynchronous resolution starts, so a destination chosen after that
    /// point cannot revive the old texture.
    /// </summary>
    internal bool IsExportCurrent(AssetEntry texture) =>
        !IsDisposed
        && !_lifetime.IsCancellationRequested
        && ReferenceEquals(_selectedTexture, texture);

    internal bool ExportEnabledForTest => _texture.ExportEnabledForTest;

    internal void RequestExportForTest() => _texture.RequestExportForTest();

    private static int FindOccurrence(
        IReadOnlyList<TextureOccurrence> candidates,
        TextureOccurrence selected)
    {
        for (int index = 0; index < candidates.Count; index++)
        {
            if (candidates[index] == selected)
            {
                return index;
            }
        }

        return -1;
    }

    private void OpenTexture()
    {
        if (_selectedTexture is { } texture)
        {
            _open(new ResearchTarget(new ResearchAsset(texture)));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _slotRequest?.Cancel();
            _slotRequest?.Dispose();
            _slotRequest = null;
        }

        base.Dispose(disposing);
    }

    internal WorkspaceNavigationState CaptureState() => new(
        MaterialSlot: _slotIndex,
        MaterialCopy: _userCopy);
}


