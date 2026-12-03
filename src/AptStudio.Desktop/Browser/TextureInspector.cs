// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Globalization;
using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal sealed record TextureViewState(float Zoom, PointF Pan, bool Fit);

internal sealed class TextureInspector : Panel
{
    internal const string ClosedSessionMessage = "The game session is closed.";
    internal const string SourceChangedMessage = "The texture source changed on disk.";

    private readonly Label _type = new();
    private readonly Label _hash = new();
    private readonly Label _subtitle = new();
    private readonly Label _context = new();
    private readonly PreviewControl _preview = new();
    private readonly ComboBox _mip = new();
    private readonly ComboBox _copies = new();
    private readonly Label _copiesLabel = new();
    private readonly ChannelSegments _channelSegments = new();
    private readonly FlowLayoutPanel _channels = new();
    private readonly FlowLayoutPanel _copyRow = new();
    private readonly FlowLayoutPanel _actions = new();
    private readonly Button _usedBy = new();
    private readonly Button _reveal = new();
    private readonly Button _export = new();
    private readonly Button _fit = new();
    private readonly Button _actual = new();
    private readonly Button _details = new();
    private readonly Panel _detailsPanel = new();
    private readonly LoadGeneration _generation = new();
    private readonly Func<TextureEntry, int, CancellationToken, (Bitmap Bitmap, int Width, int Height)>
        _decode;
    private CancellationTokenSource? _decodeCancel;
    // Identity of the decode that currently owns _decodeCancel, so a reapplication can reuse
    // an in-flight decode instead of starting a duplicate.
    private TextureEntry? _decodingTexture;
    private int _decodingMip;
    private TextureOccurrence? _occurrence;
    private TextureEntry? _texture;
    private GameSession? _session;
    private IReadOnlyList<TextureOccurrence> _copyList = Array.Empty<TextureOccurrence>();
    private int _copyIndex;
    private int _mipIndex;
    private ChannelView _channel;
    private bool _linked;
    private bool _suppress;
    // True while SetTexture rebuilds the selection; layout-driven ZoomChanged is not a user view
    // change during that synchronous transaction.
    private bool _applyingSelectionView;
    private bool _viewIsCurrent;
    private bool _sourceCurrent;
    private bool _busy;
    private bool _exporting;
    private bool _exportBlocked;
    private bool _requestedFit = true;
    private float _requestedZoom = 1f;
    private PointF _requestedPan;

    public TextureInspector()
        : this(DecodePreview)
    {
    }

    internal TextureInspector(
        Func<TextureEntry, int, CancellationToken, (Bitmap Bitmap, int Width, int Height)> decode)
    {
        ArgumentNullException.ThrowIfNull(decode);
        _decode = decode;
        BackColor = Theme.Surface;
        Padding = new Padding(14, 13, 14, 10);

        _type.Text = "BITMAP_Z · TEXTURE";
        _type.ForeColor = BrowserVisual.Faint;
        _type.Font = BrowserVisual.Section;
        _type.Dock = DockStyle.Top;
        _type.Height = 15;

        _hash.Font = BrowserVisual.MonoStrong;
        _hash.ForeColor = Theme.Text;
        _hash.Dock = DockStyle.Top;
        _hash.Height = 22;
        _hash.AutoEllipsis = true;

        _subtitle.Font = BrowserVisual.UiSmall;
        _subtitle.ForeColor = Theme.Muted;
        _subtitle.Dock = DockStyle.Top;
        _subtitle.Height = 18;
        _subtitle.AutoEllipsis = true;

        _context.Font = BrowserVisual.UiSmall;
        _context.ForeColor = Theme.Muted;
        _context.Dock = DockStyle.Top;
        _context.Height = 30;
        _context.AutoEllipsis = true;
        _context.Visible = false;

        _preview.Dock = DockStyle.Fill;
        BrowserVisual.Frame(_preview);
        _preview.ZoomChanged += (_, _) =>
        {
            if (_suppress || _applyingSelectionView || !_viewIsCurrent)
            {
                return;
            }

            _requestedFit = _preview.IsFit;
            _requestedZoom = _preview.Zoom;
            _requestedPan = _preview.Origin;
            ViewChanged?.Invoke(this, new TextureViewState(
                _preview.Zoom, _preview.Origin, _preview.IsFit));
        };

        _mip.DropDownStyle = ComboBoxStyle.DropDownList;
        _mip.Width = 54;
        StyleCombo(_mip);
        _mip.SelectedIndexChanged += (_, _) =>
        {
            if (_suppress || _mip.SelectedIndex < 0)
            {
                return;
            }

            _mipIndex = _mip.SelectedIndex;
            if (_texture is not null && _occurrence is not null)
            {
                // Invalidate the old view and start the replacement decode before notifying the
                // owner so a MipChanged handler can never observe the previous mip's image as
                // the current selection.
                StartDecode(_texture, _mipIndex);
                MipChanged?.Invoke(this, _mipIndex);
            }
        };

        _copies.DropDownStyle = ComboBoxStyle.DropDownList;
        _copies.Width = 200;
        StyleCombo(_copies);
        _copies.SelectedIndexChanged += (_, _) =>
        {
            if (_suppress || _copies.SelectedIndex < 0)
            {
                return;
            }

            _copyIndex = _copies.SelectedIndex;
            CopyChanged?.Invoke(this, _copyIndex);
        };

        _copiesLabel.Text = "Copy";
        _copiesLabel.Font = BrowserVisual.RowSmall;
        _copiesLabel.ForeColor = Theme.Muted;
        _copiesLabel.AutoSize = true;
        _copiesLabel.Margin = new Padding(8, 5, 4, 0);

        _channelSegments.SelectedChannelChanged += (_, channel) =>
        {
            _channel = channel;
            _preview.SetChannel(channel);
            _channelSegments.SelectedChannel = channel;
            ChannelChanged?.Invoke(this, channel);
        };

        _channels.AutoSize = true;
        _channels.WrapContents = true;
        _channels.Margin = new Padding(0, 6, 0, 0);
        _channels.Controls.Add(new Label
        {
            Text = "Mip",
            Font = BrowserVisual.RowSmall,
            ForeColor = Theme.Muted,
            AutoSize = true,
            Margin = new Padding(0, 6, 4, 0),
        });
        _channels.Controls.Add(_mip);
        FlowLayoutPanel channelGroup = new()
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(10, 0, 0, 0),
            Padding = new Padding(0),
        };
        channelGroup.Controls.Add(new Label
        {
            Text = "Channel",
            Font = BrowserVisual.RowSmall,
            ForeColor = Theme.Muted,
            AutoSize = true,
            Margin = new Padding(0, 6, 4, 0),
        });
        channelGroup.Controls.Add(_channelSegments);
        _channels.Controls.Add(channelGroup);

        BrowserButtons.Style(_fit, BrowserButtonRole.Ordinary, Theme.Surface);
        _fit.Text = "Fit";
        BrowserButtons.Style(_actual, BrowserButtonRole.Ordinary, Theme.Surface);
        _actual.Text = "1:1";
        _fit.AutoSize = true;
        _actual.AutoSize = true;
        _fit.Margin = new Padding(2, 0, 2, 0);
        _actual.Margin = new Padding(2, 0, 2, 0);
        _fit.Click += (_, _) => _preview.Fit();
        _actual.Click += (_, _) => _preview.ActualSize();
        _channels.Controls.Add(_fit);
        _channels.Controls.Add(_actual);

        _copyRow.AutoSize = true;
        _copyRow.WrapContents = false;
        _copyRow.Margin = new Padding(0, 4, 0, 0);
        _copyRow.Controls.Add(_copiesLabel);
        _copyRow.Controls.Add(_copies);

        BrowserButtons.Style(_usedBy, BrowserButtonRole.Primary, Theme.Surface);
        _usedBy.Text = "Used by";
        _usedBy.AutoSize = true;
        _usedBy.Click += (_, _) => UsedByRequested?.Invoke(this, EventArgs.Empty);

        BrowserButtons.Style(_reveal, BrowserButtonRole.Ordinary, Theme.Surface);
        _reveal.Text = "Reveal in archive";
        _reveal.AutoSize = true;
        _reveal.Visible = false;
        _reveal.Click += (_, _) => RevealRequested?.Invoke(this, EventArgs.Empty);

        BrowserButtons.Style(_export, BrowserButtonRole.Ordinary, Theme.Surface);
        _export.Text = "Export PNG";
        _export.AutoSize = true;
        _export.AccessibleName = "Export PNG";
        _export.Click += (_, _) => ExportRequested?.Invoke(this, EventArgs.Empty);

        _actions.AutoSize = true;
        _actions.WrapContents = true;
        _actions.Margin = new Padding(0, 8, 0, 0);
        _actions.Controls.Add(_usedBy);
        _actions.Controls.Add(_reveal);
        _actions.Controls.Add(_export);

        BrowserButtons.Style(_details, BrowserButtonRole.Quiet, Theme.Surface);
        _details.Text = "Details";
        _details.AutoSize = true;
        _details.Click += (_, _) =>
        {
            _detailsPanel.Visible = !_detailsPanel.Visible;
        };

        _detailsPanel.Dock = DockStyle.Top;
        _detailsPanel.AutoSize = true;
        _detailsPanel.Visible = false;
        _detailsPanel.BackColor = Theme.Surface;

        TableLayoutPanel layout = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 7,
            BackColor = Theme.Surface,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(HeaderPanel(), 0, 0);
        layout.Controls.Add(_preview, 0, 1);
        layout.Controls.Add(_channels, 0, 2);
        layout.Controls.Add(_copyRow, 0, 3);
        layout.Controls.Add(_actions, 0, 4);
        layout.Controls.Add(_details, 0, 5);
        layout.Controls.Add(_detailsPanel, 0, 6);
        Controls.Add(layout);
        ShowEmpty();
    }

    public event EventHandler? UsedByRequested;

    public event EventHandler? RevealRequested;

    public event EventHandler? ExportRequested;

    public event EventHandler<int>? MipChanged;

    public event EventHandler<ChannelView>? ChannelChanged;

    public event EventHandler<int>? CopyChanged;

    public event EventHandler<TextureViewState>? ViewChanged;

    public TextureOccurrence? Occurrence => _occurrence;

    public TextureEntry? Texture => _texture;

    internal GameSession? Session => _session;

    internal bool HasPreviewImage => _preview.HasImage;

    public int CopyIndex => _copyIndex;

    public bool CanExport =>
        _sourceCurrent
        && _session is { IsDisposed: false }
        && _occurrence is not null
        && _texture is not null
        && TextureDecoder.CanDecodeMip0(_texture.Head);

    public void ShowEmpty()
    {
        CancelDecode();
        _generation.Begin();
        _viewIsCurrent = false;
        _sourceCurrent = false;
        _occurrence = null;
        _texture = null;
        _session = null;
        _copyList = Array.Empty<TextureOccurrence>();
        _copyIndex = 0;
        _mipIndex = 0;
        _usedBy.Enabled = false;
        _usedBy.Text = "Used by";
        _reveal.Visible = false;
        _copies.Visible = false;
        _copiesLabel.Visible = false;
        _type.Text = "BITMAP_Z · TEXTURE";
        _hash.Text = "";
        _subtitle.Text = "Select a texture to inspect it.";
        _context.Text = "";
        _context.Visible = false;
        _suppress = true;
        try
        {
            _mip.Items.Clear();
            _mip.SelectedIndex = -1;
            _copies.Items.Clear();
            _copies.SelectedIndex = -1;
            _preview.ShowMessage("Select a texture.", false);
        }
        finally
        {
            _suppress = false;
        }

        BrowserVisual.DisposeChildren(_detailsPanel);
        _detailsPanel.Visible = false;
        _details.Enabled = false;
        _mip.Enabled = false;
        SetImageControlsEnabled(false);
        UpdateExportState();
    }

    public void SetTexture(
        TextureOccurrence occurrence,
        TextureEntry texture,
        IReadOnlyList<TextureOccurrence> copies,
        int copyIndex,
        int mip,
        ChannelView channel,
        bool fit,
        float zoom,
        PointF pan,
        bool linked,
        GameSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(texture);

        int nextMip = Math.Clamp(mip, 0, Math.Max(0, occurrence.Head.MipCount - 1));

        // Reuse requires the same live session authority, the same physical identity and a
        // view that is either published or decoding for that identity. A published image is
        // reused only when a captured revision still matches; a null revision cannot authorize
        // reusing decoded bytes, so it decodes again best effort. An in-flight decode for the
        // same identity may be coalesced because it is not reuse of decoded bytes. A null
        // session may still decode for a preview harness, but it never reuses or exports. A
        // failed decode leaves neither a current view nor an in-flight identity, so the next
        // SetTexture retries instead of reapplying its message. A disposed session is never
        // reuse authority; it falls through to the closed-session decode path. Path and offset
        // are ordinal: a case-only path variant is a different body source.
        bool sessionLive = session is { IsDisposed: false };
        bool sameTexture = _texture is not null
            && sessionLive
            && ReferenceEquals(_session, session)
            && SameIdentity(_texture, texture)
            && _mipIndex == nextMip;
        bool decodingSameIdentity = sameTexture && IsDecodingIdentity(texture, nextMip);
        bool reuse = sameTexture
            && (decodingSameIdentity
                || (_viewIsCurrent && TextureSource.IsVerifiedCurrent(texture)));

        bool newDecode = !reuse;
        if (newDecode)
        {
            CancelDecode();
            _generation.Begin();
            _viewIsCurrent = false;
            _sourceCurrent = false;
            _preview.ClearImage();
            SetImageControlsEnabled(false);
        }

        // A reapply keeps the published image, so layout during the control updates below is not
        // a user view change. ApplyView's direct publication is still the transaction's one event.
        _applyingSelectionView = !newDecode;
        try
        {
            _occurrence = occurrence;
            _texture = texture;
            _session = session;
            _copyList = copies;
            _copyIndex = Math.Clamp(copyIndex, 0, Math.Max(0, copies.Count - 1));
            _mipIndex = nextMip;
            _channel = channel;
            _linked = linked;
            _requestedFit = fit;
            _requestedZoom = zoom;
            _requestedPan = pan;
            _details.Enabled = true;
            _mip.Enabled = TextureDecoder.CanDecodeMip0(texture);
            UpdateExportState();

            _type.Text = "BITMAP_Z · TEXTURE";
            _hash.Text = $"0x{occurrence.Hash:X16}";
            _subtitle.Text =
                Subtitle(occurrence, occurrence.Head.Width, occurrence.Head.Height) + SourceNote();
            _usedBy.Enabled = !_busy;
            _usedBy.Text = _busy ? "Loading materials..." : "Used by";
            _reveal.Visible = linked;
            _copies.Visible = copies.Count > 1;
            _copiesLabel.Visible = copies.Count > 1;
            _suppress = true;
            try
            {
                _mip.Items.Clear();
                for (int index = 0; index < occurrence.Head.MipCount; index++)
                {
                    _mip.Items.Add(index.ToString(CultureInfo.InvariantCulture));
                }

                _mip.SelectedIndex = _mipIndex;
                _copies.Items.Clear();
                foreach (TextureOccurrence copy in copies)
                {
                    _copies.Items.Add(copy.IsExternal
                        ? $"{copy.ArchiveName} → {copy.BodyArchiveName}"
                        : copy.ArchiveName);
                }

                if (_copies.Items.Count > 0)
                {
                    _copies.SelectedIndex = _copyIndex;
                }
            }
            finally
            {
                _suppress = false;
            }

            SetChannelButtons();
            UpdateDetails(occurrence, copies);
            if (newDecode)
            {
                StartDecode(texture, nextMip);
            }
            else
            {
                ApplyView(fit, zoom, pan);
            }
        }
        finally
        {
            _applyingSelectionView = false;
        }
    }

    public void SetBusy(bool busy)
    {
        _busy = busy;
        _usedBy.Enabled = !busy && _occurrence is not null;
        _usedBy.Text = busy ? "Loading materials..." : "Used by";
    }

    public void SetExporting(bool exporting)
    {
        _exporting = exporting;
        _export.Text = exporting ? "Exporting..." : "Export PNG";
        UpdateExportState();
    }

    public void SetExportBlocked(bool blocked)
    {
        _exportBlocked = blocked;
        UpdateExportState();
    }

    private void UpdateExportState()
    {
        bool busy = _exporting;
        bool canExport = CanExport && !busy && !_exportBlocked;
        _export.Enabled = canExport;
        _export.AccessibleDescription = busy
            ? "A PNG export is already being written."
            : _exportBlocked
                ? "Another export, audio task, or game scan is running."
                : canExport
                    ? "Export mip 0 as a PNG file."
                    : "Mip 0 cannot be decoded for this texture.";
    }

    public void SetContext(string? text)
    {
        _context.Text = text ?? "";
        _context.Visible = !string.IsNullOrWhiteSpace(text);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelDecode();
            _session = null;
        }

        base.Dispose(disposing);
    }

    private Control HeaderPanel()
    {
        TableLayoutPanel header = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Theme.Surface,
        };
        header.Controls.Add(_type, 0, 0);
        header.Controls.Add(_hash, 0, 1);
        header.Controls.Add(_subtitle, 0, 2);
        header.Controls.Add(_context, 0, 3);
        return header;
    }

    private void SetChannelButtons()
    {
        _channelSegments.SelectedChannel = _channel;
    }

    private void StartDecode(TextureEntry texture, int mip)
    {
        _viewIsCurrent = false;
        _sourceCurrent = false;
        UpdateExportState();
        CancelDecode();

        GameSessionLease? lease = null;
        CancellationTokenSource? cancel = null;
        bool scheduled = false;
        try
        {
            if (_session is { } session && !session.TryAcquireLease(out lease))
            {
                ShowDecodeMessage(ClosedSessionMessage);
                return;
            }

            SourceRevision? revision = texture.Revision;
            if (!TextureSource.IsCurrent(texture.ArchivePath, revision))
            {
                ShowDecodeMessage(SourceChangedMessage);
                return;
            }

            // Link the decode to the retained session token so disposal cancels the work while
            // the lease keeps the token source alive until the scheduled delegate actually ends.
            cancel = lease is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
            _decodingTexture = texture;
            _decodingMip = mip;
            _decodeCancel = cancel;
            CancellationToken token = cancel.Token;
            int generation = _generation.Begin();
            ShowLoading();
            scheduled = true;
            AsyncFaults.Observe(
                DecodeAsync(texture, mip, revision, cancel, token, generation, lease),
                "texture inspector decode");
        }
        finally
        {
            if (!scheduled)
            {
                // No decode task owns the resources yet; release them without hiding any fault
                // from acquisition, validation, linked-source creation or loading presentation.
                if (cancel is not null && ReferenceEquals(_decodeCancel, cancel))
                {
                    _decodeCancel = null;
                    _decodingTexture = null;
                    _decodingMip = 0;
                }

                cancel?.Dispose();
                lease?.Dispose();
            }
        }
    }

    private void CancelDecode()
    {
        CancellationTokenSource? cancel = _decodeCancel;
        _decodeCancel = null;
        _decodingTexture = null;
        _decodingMip = 0;
        cancel?.Cancel();
    }

    private static bool SameIdentity(TextureEntry left, TextureEntry right) =>
        left.ArchivePath.Equals(right.ArchivePath, StringComparison.Ordinal)
        && left.Row.BodyOffset == right.Row.BodyOffset
        && left.Revision == right.Revision
        && left.Head == right.Head;

    private bool IsDecodingIdentity(TextureEntry texture, int mip) =>
        _decodeCancel is not null
        && _decodingTexture is not null
        && _decodingMip == mip
        && SameIdentity(_decodingTexture, texture);

    private void ShowDecodeMessage(string message)
    {
        _viewIsCurrent = false;
        _sourceCurrent = false;
        _suppress = true;
        try
        {
            _preview.ShowMessage(message, true);
        }
        finally
        {
            _suppress = false;
        }

        SetImageControlsEnabled(false);
        UpdateExportState();
    }

    private async Task DecodeAsync(
        TextureEntry texture,
        int mip,
        SourceRevision? revision,
        CancellationTokenSource cancel,
        CancellationToken token,
        int generation,
        GameSessionLease? lease)
    {
        try
        {
            (Bitmap Bitmap, int Width, int Height) result =
                await Task.Run(() => _decode(texture, mip, token), token);

            if (IsDisposed || !_generation.IsCurrent(generation) || token.IsCancellationRequested)
            {
                result.Bitmap.Dispose();
                return;
            }

            if (!TextureSource.IsCurrent(texture.ArchivePath, revision))
            {
                // The catalog entry's source contract no longer matches the bytes on disk. Never
                // publish a result decoded from a changed source.
                result.Bitmap.Dispose();
                ShowDecodeMessage(SourceChangedMessage);
                return;
            }

            _suppress = true;
            try
            {
                _preview.SetImage(result.Bitmap);
            }
            finally
            {
                _suppress = false;
            }

            _viewIsCurrent = true;
            _sourceCurrent = true;

            // SetTexture can reapply parameters while this decode is pending; use the latest.
            ApplyView(
                _requestedFit, _requestedZoom, _requestedPan, result.Width, result.Height);
            UpdateExportState();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException
            or IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed && _generation.IsCurrent(generation) && !token.IsCancellationRequested)
            {
                _suppress = true;
                try
                {
                    _preview.ShowMessage(ex.Message, true);
                }
                finally
                {
                    _suppress = false;
                }

                SetImageControlsEnabled(false);
            }
        }
        finally
        {
            if (ReferenceEquals(_decodeCancel, cancel))
            {
                _decodeCancel = null;
                _decodingTexture = null;
                _decodingMip = 0;
            }

            cancel.Dispose();

            // The scheduled delegate has ended; only now may the session lifetime drop the lease.
            lease?.Dispose();
        }
    }

    internal static (Bitmap Bitmap, int Width, int Height) DecodePreview(
        TextureEntry texture,
        int mip,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using FileStream stream = new(
            texture.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using TextureWorkLimiter.Lease lease = TextureWorkLimiter.Shared.Acquire(token);
        TextureSource.RequireOpenedHeader(stream, texture);
        DecodedTexturePixels image = TextureDecoder.DecodeMipPixels(stream, texture, mip);
        token.ThrowIfCancellationRequested();
        return (PreviewBitmap.Create(image), image.Width, image.Height);
    }

    private void ShowLoading()
    {
        _suppress = true;
        try
        {
            _preview.ShowMessage("Loading texture...", false);
        }
        finally
        {
            _suppress = false;
        }

        SetImageControlsEnabled(false);
    }

    private void SetImageControlsEnabled(bool enabled)
    {
        _fit.Enabled = enabled;
        _actual.Enabled = enabled;
        _channelSegments.Enabled = enabled;
    }

    private void ApplyView(bool fit, float zoom, PointF pan, int width = 0, int height = 0)
    {
        if (!_preview.HasImage)
        {
            return;
        }

        _suppress = true;
        try
        {
            _preview.SetChannel(_channel);
            if (fit)
            {
                _preview.Fit();
            }
            else
            {
                _preview.SetView(zoom, pan);
            }
        }
        finally
        {
            _suppress = false;
        }

        SetImageControlsEnabled(true);
        _requestedFit = _preview.IsFit;
        _requestedZoom = _preview.Zoom;
        _requestedPan = _preview.Origin;
        if (width > 0)
        {
            _subtitle.Text = _occurrence is null
                ? ""
                : Subtitle(_occurrence, width, height) + SourceNote();
        }

        ViewChanged?.Invoke(this, new TextureViewState(
            _preview.Zoom, _preview.Origin, _preview.IsFit));
    }

    private static string Subtitle(TextureOccurrence occurrence, int width, int height) =>
        $"{occurrence.ArchiveName} · {width} × {height} · {occurrence.Head.MipCount} mips";

    // The preview still renders from the best-effort read, but the caption must not imply
    // that a captured revision verified the bytes.
    private string SourceNote() =>
        _texture?.Revision is null ? " · source revision unavailable" : "";

    private void UpdateDetails(
        TextureOccurrence occurrence,
        IReadOnlyList<TextureOccurrence> copies)
    {
        BrowserVisual.DisposeChildren(_detailsPanel);
        TableLayoutPanel facts = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 7,
            BackColor = Theme.Surface,
            Padding = new Padding(0, 4, 0, 0),
        };
        facts.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        facts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddFact(facts, 0, "Archive", occurrence.ArchiveName);
        AddFact(facts, 1, "Data", occurrence.BodyArchiveName);
        AddFact(facts, 2, "Offset", occurrence.BodyOffset.ToString("N0", CultureInfo.InvariantCulture));
        AddFact(facts, 3, "Mips", occurrence.Head.MipCount.ToString(CultureInfo.InvariantCulture));
        AddFact(facts, 4, "Format", occurrence.Head.Format.DisplayName);
        AddFact(facts, 5, "Copies", copies.Count.ToString(CultureInfo.InvariantCulture));
        AddFact(facts, 6, "Storage", occurrence.Head.Storage.ToString());
        _detailsPanel.Controls.Add(facts);
    }

    private static void AddFact(TableLayoutPanel table, int row, string name, string value)
    {
        Label label = new()
        {
            Text = name,
            Font = BrowserVisual.RowSmall,
            ForeColor = Theme.Muted,
            AutoSize = true,
            Margin = new Padding(0, 1, 6, 1),
        };
        Label text = new()
        {
            Text = value,
            Font = BrowserVisual.UiSmall,
            ForeColor = Theme.Text,
            AutoSize = true,
            Margin = new Padding(0, 1, 0, 1),
        };
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(label, 0, row);
        table.Controls.Add(text, 1, row);
    }

    private static void StyleCombo(ComboBox combo)
    {
        combo.BackColor = Theme.Background;
        combo.ForeColor = Theme.Text;
        combo.FlatStyle = FlatStyle.Flat;
        combo.Font = BrowserVisual.UiSmall;
    }
}
