// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using System.Globalization;
using AptStudio.Core.Assets;
using AptStudio.Core.Materials;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Browser;

internal sealed class MaterialSlotInspector : Panel
{
    private const string ClosedSessionMessage = "The game session is closed.";

    private readonly Label _type = new();
    private readonly Label _title = new();
    private readonly Label _subtitle = new();
    private readonly Label _context = new();
    private readonly PreviewControl _preview = new();
    private readonly ComboBox _copies = new();
    private readonly Label _copiesLabel = new();
    private readonly Button _open = new();
    private readonly Button _fit = new();
    private readonly Button _actual = new();
    private readonly Button _details = new();
    private readonly Panel _detailsPanel = new();
    private readonly LoadGeneration _generation = new();
    private readonly Func<TextureEntry, int, CancellationToken, (Bitmap Bitmap, int Width, int Height)>
        _decode;
    private CancellationTokenSource? _decodeCancel;
    private MaterialData? _data;
    private MaterialSlot? _slot;
    private TextureOccurrence? _occurrence;
    private TextureEntry? _texture;
    private GameSession? _session;
    private IReadOnlyList<TextureOccurrence> _copyList = Array.Empty<TextureOccurrence>();
    private int _copyIndex;
    private bool _suppress;

    public MaterialSlotInspector()
        : this(DecodePreview)
    {
    }

    internal MaterialSlotInspector(
        Func<TextureEntry, int, CancellationToken, (Bitmap Bitmap, int Width, int Height)> decode)
    {
        ArgumentNullException.ThrowIfNull(decode);
        _decode = decode;
        BackColor = Theme.Surface;
        Padding = new Padding(14, 13, 14, 10);

        _type.Text = "MATERIAL_Z · SLOT";
        _type.ForeColor = BrowserVisual.Faint;
        _type.Font = BrowserVisual.Section;
        _type.Dock = DockStyle.Top;
        _type.Height = 15;

        _title.Font = BrowserVisual.Title;
        _title.ForeColor = Theme.Text;
        _title.Dock = DockStyle.Top;
        _title.Height = 24;
        _title.AutoEllipsis = true;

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

        _preview.Dock = DockStyle.Fill;
        BrowserVisual.Frame(_preview);

        _copies.DropDownStyle = ComboBoxStyle.DropDownList;
        _copies.Width = 200;
        _copies.Font = BrowserVisual.UiSmall;
        _copies.BackColor = Theme.Background;
        _copies.ForeColor = Theme.Text;
        _copies.FlatStyle = FlatStyle.Flat;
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
        _copiesLabel.Margin = new Padding(0, 5, 4, 0);

        _fit.Text = "Fit";
        _actual.Text = "1:1";
        BrowserButtons.Style(_fit, BrowserButtonRole.Ordinary, Theme.Surface);
        BrowserButtons.Style(_actual, BrowserButtonRole.Ordinary, Theme.Surface);
        _fit.AutoSize = true;
        _actual.AutoSize = true;
        _fit.Margin = new Padding(0, 0, 4, 0);
        _actual.Margin = new Padding(0);
        _fit.Click += (_, _) => _preview.Fit();
        _actual.Click += (_, _) => _preview.ActualSize();

        TableLayoutPanel controls = new()
        {
            Dock = DockStyle.Top,
            Height = 30,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Surface,
        };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _copies.Dock = DockStyle.Fill;
        _copies.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        controls.Controls.Add(_copiesLabel, 0, 0);
        controls.Controls.Add(_copies, 1, 0);

        FlowLayoutPanel viewRow = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = Theme.Surface,
            Padding = new Padding(0, 4, 0, 0),
        };
        viewRow.Controls.Add(_fit);
        viewRow.Controls.Add(_actual);

        BrowserButtons.Style(_open, BrowserButtonRole.Primary, Theme.Surface);
        _open.Text = "Open texture";
        _open.AutoSize = true;
        _open.Enabled = false;
        _open.Click += (_, _) => OpenTextureRequested?.Invoke(this, EventArgs.Empty);

        FlowLayoutPanel actions = new()
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            BackColor = Theme.Surface,
            Padding = new Padding(0, 8, 0, 0),
        };
        actions.Controls.Add(_open);

        BrowserButtons.Style(_details, BrowserButtonRole.Quiet, Theme.Surface);
        _details.Text = "Details";
        _details.AutoSize = true;
        _details.Click += (_, _) => _detailsPanel.Visible = !_detailsPanel.Visible;

        _detailsPanel.Dock = DockStyle.Top;
        _detailsPanel.AutoSize = true;
        _detailsPanel.Visible = false;
        _detailsPanel.BackColor = Theme.Surface;

        TableLayoutPanel layout = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 10,
            BackColor = Theme.Surface,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_type, 0, 0);
        layout.Controls.Add(_title, 0, 1);
        layout.Controls.Add(_subtitle, 0, 2);
        layout.Controls.Add(_context, 0, 3);
        layout.Controls.Add(_preview, 0, 4);
        layout.Controls.Add(controls, 0, 5);
        layout.Controls.Add(viewRow, 0, 6);
        layout.Controls.Add(actions, 0, 7);
        layout.Controls.Add(_details, 0, 8);
        layout.Controls.Add(_detailsPanel, 0, 9);
        Controls.Add(layout);
        ShowEmpty();
    }

    public event EventHandler? OpenTextureRequested;

    public event EventHandler<int>? CopyChanged;

    public MaterialSlot? Slot => _slot;

    public TextureOccurrence? Occurrence => _occurrence;

    public int CopyIndex => _copyIndex;

    internal bool NoticeActive { get; private set; }

    internal string NoticeTitle => _title.Text;

    internal bool OpenTextureEnabled => _open.Enabled;

    public void ShowNotice(string title, string subtitle, bool error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(subtitle);
        CancelDecode();
        _generation.Begin();
        _session = null;
        _data = null;
        _slot = null;
        _occurrence = null;
        _texture = null;
        SetOpenAvailable(false);
        _copies.Visible = false;
        _copiesLabel.Visible = false;
        _title.Text = title;
        _subtitle.Text = subtitle;
        _context.Text = "";
        _preview.ShowMessage(subtitle, error);
        _detailsPanel.Visible = false;
        NoticeActive = true;
    }

    public void ShowEmpty()
    {
        ShowNotice("Material slot", "Select a slot.", false);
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

    public void SetSlot(
        MaterialData data,
        MaterialSlot slot,
        TextureOccurrence occurrence,
        TextureEntry texture,
        IReadOnlyList<TextureOccurrence> copies,
        int copyIndex,
        string context,
        GameSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(texture);

        _data = data;
        _slot = slot;
        _occurrence = occurrence;
        _texture = texture;
        _session = session;
        NoticeActive = false;
        _copyList = copies;
        _copyIndex = Math.Clamp(copyIndex, 0, Math.Max(0, copies.Count - 1));
        _title.Text = $"Slot {slot.Index} · {slot.Role.Authoring}";
        _subtitle.Text =
            $"0x{slot.TextureHash:X16} · {ArchiveLabel(occurrence)} · " +
            $"{occurrence.Head.Width} × {occurrence.Head.Height} · " +
            $"{occurrence.Head.Format.DisplayName}" + SourceNote();
        _context.Text = context;
        SetOpenAvailable(true);
        _copies.Visible = copies.Count > 1;
        _copiesLabel.Visible = copies.Count > 1;
        _suppress = true;
        try
        {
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

        UpdateDetails(data, slot, occurrence);
        StartDecode(texture);
    }

    private void StartDecode(TextureEntry texture)
    {
        CancelDecode();

        GameSessionLease? lease = null;
        CancellationTokenSource? cancel = null;
        bool scheduled = false;
        try
        {
            if (_session is { } session && !session.TryAcquireLease(out lease))
            {
                _preview.ShowMessage(ClosedSessionMessage, true);
                return;
            }

            SourceRevision? revision = texture.Revision;
            if (!TextureSource.IsCurrent(texture))
            {
                _preview.ShowMessage(TextureInspector.SourceChangedMessage, true);
                return;
            }

            cancel = lease is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
            _decodeCancel = cancel;
            CancellationToken token = cancel.Token;
            int generation = _generation.Begin();
            scheduled = true;
            AsyncFaults.Observe(
                DecodeAsync(texture, revision, cancel, token, generation, lease),
                "material slot decode");
        }
        finally
        {
            if (!scheduled)
            {
                // No decode task owns the resources yet; release them without hiding any fault
                // from acquisition, validation or linked-source creation.
                if (cancel is not null && ReferenceEquals(_decodeCancel, cancel))
                {
                    _decodeCancel = null;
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
        cancel?.Cancel();
    }

    private async Task DecodeAsync(
        TextureEntry texture,
        SourceRevision? revision,
        CancellationTokenSource cancel,
        CancellationToken token,
        int generation,
        GameSessionLease? lease)
    {
        try
        {
            (Bitmap Bitmap, int Width, int Height) result =
                await Task.Run(() => _decode(texture, 0, token), token);

            if (IsDisposed || !_generation.IsCurrent(generation) || token.IsCancellationRequested)
            {
                result.Bitmap.Dispose();
                return;
            }

            if (!TextureSource.IsCurrent(texture))
            {
                // The slot always redecodes, but it must never publish bytes from a source that
                // no longer matches the catalog entry's captured revision.
                result.Bitmap.Dispose();
                _preview.ShowMessage(TextureInspector.SourceChangedMessage, true);
                return;
            }

            _preview.SetImage(result.Bitmap);
            _preview.Fit();
            _subtitle.Text =
                $"0x{_slot?.TextureHash:X16} · " +
                $"{(_occurrence is null ? "" : ArchiveLabel(_occurrence))} · " +
                $"{result.Width} × {result.Height} · {_occurrence?.Head.Format.DisplayName}" +
                SourceNote();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException
            or IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed && _generation.IsCurrent(generation) && !token.IsCancellationRequested)
            {
                _preview.ShowMessage(ex.Message, true);
            }
        }
        finally
        {
            if (ReferenceEquals(_decodeCancel, cancel))
            {
                _decodeCancel = null;
            }

            cancel.Dispose();

            // The scheduled delegate has ended; only now may the session lifetime drop the lease.
            lease?.Dispose();
        }
    }

    private static (Bitmap Bitmap, int Width, int Height) DecodePreview(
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

    private void UpdateDetails(MaterialData data, MaterialSlot slot, TextureOccurrence occurrence)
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
        AddFact(facts, 0, "Material", $"0x{data.Head.NameHash:X16}");
        AddFact(facts, 1, "Code", data.Code);
        AddFact(facts, 2, "Binding", slot.Role.Binding);
        AddFact(facts, 3, "Archive", occurrence.ArchiveName);
        AddFact(facts, 4, "Data", occurrence.BodyArchiveName);
        AddFact(facts, 5, "Offset", occurrence.BodyOffset.ToString("N0", CultureInfo.InvariantCulture));
        AddFact(facts, 6, "Mips", occurrence.Head.MipCount.ToString(CultureInfo.InvariantCulture));
        _detailsPanel.Controls.Add(facts);
    }

    private static string ArchiveLabel(TextureOccurrence occurrence) => occurrence.ArchiveName;

    // The slot always redecodes; this caption prevents a best-effort read from looking verified.
    private string SourceNote() =>
        _texture?.Revision is null ? " · source revision unavailable" : "";

    private static void AddFact(TableLayoutPanel table, int row, string name, string value)
    {
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label
        {
            Text = name,
            Font = BrowserVisual.RowSmall,
            ForeColor = Theme.Muted,
            AutoSize = true,
            Margin = new Padding(0, 1, 6, 1),
        }, 0, row);
        table.Controls.Add(new Label
        {
            Text = value,
            Font = BrowserVisual.UiSmall,
            ForeColor = Theme.Text,
            AutoSize = true,
            Margin = new Padding(0, 1, 0, 1),
        }, 1, row);
    }

    private void SetOpenAvailable(bool available)
    {
        _open.Enabled = available;
    }
}
