// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Textures;
using AptStudio.Desktop;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed class TextureCanvas : UserControl
{
    private readonly PreviewControl _canvas = new(checkerboardOutsideImage: false)
    {
        Dock = DockStyle.Fill, BackColor = ExplorerAppearance.Canvas, AccessibleName = "Texture preview",
    };
    private readonly ToolStripComboBox _mip = new()
    {
        AutoSize = false, Width = 50, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Mip level",
    };
    private readonly ToolStripComboBox _channel = new()
    {
        AutoSize = false, Width = 75, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Texture channels",
    };
    private readonly ToolStripLabel _zoom = new();
    private readonly ToolStripButton _export;
    private readonly ToolStrip _tools;
    private readonly CancellationToken _lifetime;
    private CancellationTokenSource? _request;
    private TextureEntry? _texture;
    private bool _binding;
    private float? _shownZoom;

    internal TextureCanvas(ExplorerAppearance appearance, CancellationToken lifetime)
    {
        _lifetime = lifetime;
        Dock = DockStyle.Fill;
        appearance.Apply(_mip.ComboBox);
        appearance.Apply(_channel.ComboBox);
        _channel.Items.AddRange(["RGB", "Alpha", "Red", "Green", "Blue"]);
        _channel.SelectedIndex = 0;
        _export = ExplorerAppearance.Command("Export PNG…", () => ExportRequested?.Invoke())!;
        _export.Enabled = false;
        _export.Alignment = ToolStripItemAlignment.Right;
        _export.AccessibleName = "Export PNG";
        _export.ToolTipText = "Export this texture as PNG";
        // Keep the export control out of overflow at ordinary inspector widths; less
        // important view controls can overflow instead.
        _export.Overflow = ToolStripItemOverflow.Never;
        _tools = appearance.Bar(_mip,
            _channel, new ToolStripSeparator(),
            ExplorerAppearance.Command("Fit", _canvas.Fit), ExplorerAppearance.Command("1:1", _canvas.ActualSize),
            _zoom, new ToolStripSeparator(), _export);
        Controls.AddRange([_canvas, _tools]);
        _mip.SelectedIndexChanged += (_, _) =>
        {
            if (!_binding && _mip.SelectedIndex >= 0)
            {
                _ = AsyncFaults.Observe(
                    ReadMipAsync(_mip.SelectedIndex),
                    "texture mip read");
            }
        };
        _channel.SelectedIndexChanged += (_, _) => _canvas.SetChannel((ChannelView)_channel.SelectedIndex);
        _canvas.ZoomChanged += (_, _) =>
        {
            float? zoom = _canvas.HasImage ? _canvas.Zoom : null;
            if (_shownZoom != zoom)
            {
                _shownZoom = zoom;
                _zoom.Text = zoom is { } value ? $"{value:P0}" : "";
            }
        };
    }

    internal event Action? ExportRequested;

    internal bool ExportEnabledForTest => _export.Enabled;

    internal void RequestExportForTest()
    {
        if (_export.Enabled)
        {
            ExportRequested?.Invoke();
        }
    }

    internal void Select(TextureEntry? texture, string message)
    {
        _request?.Cancel();
        _texture = texture;
        _export.Enabled = false;
        _tools.Visible = texture is not null;
        if (texture is null)
        {
            _canvas.ShowMessage(message, error: false);
            return;
        }

        _binding = true;
        _mip.Items.Clear();
        for (int i = 0; i < texture.Head.MipCount; i++)
        {
            _mip.Items.Add(i);
        }

        _mip.SelectedIndex = 0;
        _channel.SelectedIndex = 0;
        _binding = false;
        _ = AsyncFaults.Observe(ReadMipAsync(0), "texture preview read");
    }

    private async Task ReadMipAsync(int mip)
    {
        if (_texture is not { } texture)
        {
            return;
        }

        _request?.Cancel();
        using CancellationTokenSource request = _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _canvas.ShowMessage($"Reading mip {mip}…", error: false);
        try
        {
            Bitmap bitmap = await Task.Run(() => ResearchAssets.Decode(texture, mip, request.Token), request.Token);
            if (IsDisposed || request.IsCancellationRequested)
            {
                bitmap.Dispose();
            }
            else
            {
                _canvas.SetImage(bitmap);
                _export.Enabled = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (ResearchAssets.ReadFault(error))
        {
            if (!IsDisposed && !request.IsCancellationRequested)
            {
                _export.Enabled = false;
                _canvas.ShowMessage(error.Message, error: true);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!IsDisposed && !request.IsCancellationRequested)
            {
                _export.Enabled = false;
                _canvas.ShowMessage($"Unexpected texture read failure: {error.Message}", error: true);
            }

            AsyncFaults.Report(error, "texture preview read");
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _request?.Cancel();
        }

        base.Dispose(disposing);
    }
}


