// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AptStudio.Desktop;

internal enum ChannelView
{
    Rgb,
    Alpha,
    Red,
    Green,
    Blue,
}

internal sealed class PreviewControl : Control
{
    // A single projected region can cover a 4K inspector at 1:1 without
    // retaining another full decoded mip. Larger viewports can draw uncached.
    private const int DisplayPixelBudget = 4 * 1024 * 1024;

    private Bitmap? _image;
    private Bitmap? _displayImage;
    private Rectangle _displayRegion;
    private int _displayReduction;
    private ChannelView _channel;
    private ImageAttributes _attributes;
    private TextureBrush? _checkerBrush;
    private Bitmap? _checkerTile;
    private int _checkerTileSize;
    private string? _message = "Open the game folder.";
    private bool _messageIsError;
    private float _scale = 1f;
    private float _dpiScale = 1f;
    private PointF _origin;
    private bool _fit = true;
    private bool _panning;
    private Point _panStart;
    private PointF _panOrigin;
    private readonly bool _checkerboardOutsideImage;

    public PreviewControl() : this(checkerboardOutsideImage: true)
    {
    }

    internal PreviewControl(bool checkerboardOutsideImage)
    {
        _checkerboardOutsideImage = checkerboardOutsideImage;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable,
            true);
        BackColor = Theme.Background;
        TabStop = true;
        _attributes = BuildAttributes(ChannelView.Rgb);
    }

    public event EventHandler? ZoomChanged;

    public float Zoom => _scale;

    public bool IsFit => _fit;

    public bool HasImage => _image is not null;

    /// <summary>
    /// Takes ownership of <paramref name="image"/> and disposes the previous image on the calling
    /// (UI) thread. Callers must not dispose the bitmap after handing it over.
    /// </summary>
    public void SetImage(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        Bitmap? previous = _image;
        ClearDisplayImage();
        _image = image;
        _message = null;
        _messageIsError = false;
        if (!ReferenceEquals(previous, image))
        {
            previous?.Dispose();
        }

        Fit();
    }

    /// <summary>
    /// Drops the current image without raising <see cref="ZoomChanged"/>. Used when the owning
    /// selection is being invalidated so a layout-driven Fit cannot publish the discarded image's
    /// view under the new selection. Call on the UI thread, like <see cref="SetImage"/>.
    /// </summary>
    internal void ClearImage()
    {
        Bitmap? previous = _image;
        _image = null;
        ClearDisplayImage();
        previous?.Dispose();
        _message = null;
        _messageIsError = false;
        _fit = true;
        _scale = 1f;
        Invalidate();
    }

    public void ShowMessage(string text, bool error)
    {
        Bitmap? previous = _image;
        _image = null;
        ClearDisplayImage();
        previous?.Dispose();
        _message = text;
        _messageIsError = error;
        _fit = true;
        _scale = 1f;
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    internal void SetDpiScale(float scale)
    {
        if (scale <= 0f)
        {
            return;
        }

        _dpiScale = scale;
        _checkerBrush?.Dispose();
        _checkerBrush = null;
        _checkerTile?.Dispose();
        _checkerTile = null;
        _checkerTileSize = 0;
        if (_fit)
        {
            Fit();
        }
        else
        {
            Invalidate();
        }
    }

    public void SetChannel(ChannelView view)
    {
        if (_channel == view)
        {
            return;
        }

        ImageAttributes previous = _attributes;
        _attributes = BuildAttributes(view);
        _channel = view;
        previous.Dispose();
        ClearDisplayImage();
        Invalidate();
    }

    public void Fit()
    {
        if (_image is null)
        {
            return;
        }

        float padding = 16f * DeviceDpi / 96f * _dpiScale;
        float scaleX = (ClientSize.Width - padding * 2) / _image.Width;
        float scaleY = (ClientSize.Height - padding * 2) / _image.Height;
        _scale = Math.Clamp(Math.Min(scaleX, scaleY), 0.01f, 16f);
        Center();
        _fit = true;
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ActualSize()
    {
        if (_image is null)
        {
            return;
        }

        _scale = 1f;
        Center();
        _fit = false;
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    public PointF Origin => _origin;

    internal void SetView(float zoom, PointF origin)
    {
        if (_image is null)
        {
            return;
        }

        _scale = Math.Clamp(zoom, 0.02f, 32f);
        _origin = origin;
        _fit = false;
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_fit)
        {
            Fit();
        }
        else
        {
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && _image is not null)
        {
            Focus();
            _panning = true;
            _panStart = e.Location;
            _panOrigin = _origin;
            Capture = true;
            Cursor = Cursors.SizeAll;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_panning)
        {
            return;
        }

        PointF next = new(
            _panOrigin.X + e.X - _panStart.X,
            _panOrigin.Y + e.Y - _panStart.Y);
        if (next == _origin)
        {
            return;
        }

        _origin = next;
        _fit = false;
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left)
        {
            _panning = false;
            Capture = false;
            Cursor = Cursors.Default;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        // Another control can take capture before this control sees mouse-up.
        if (!Capture && _panning)
        {
            _panning = false;
            Cursor = Cursors.Default;
        }

        base.OnMouseCaptureChanged(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_image is null)
        {
            return;
        }

        float imageX = (e.X - _origin.X) / _scale;
        float imageY = (e.Y - _origin.Y) / _scale;
        float factor = MathF.Pow(1.15f, e.Delta / 120f);
        float next = Math.Clamp(_scale * factor, 0.02f, 32f);
        if (Math.Abs(next - _scale) < 0.0001f)
        {
            return;
        }

        _scale = next;
        _origin = new PointF(e.X - imageX * _scale, e.Y - imageY * _scale);
        _fit = false;
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        Fit();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.Clear(BackColor);
        if (_checkerboardOutsideImage)
        {
            DrawCheckerboard(graphics, ClientRectangle);
        }

        if (_image is null)
        {
            DrawMessage(graphics);
            return;
        }

        float width = _image.Width * _scale;
        float height = _image.Height * _scale;
        RectangleF destination = new(_origin.X, _origin.Y, width, height);
        RectangleF visible = RectangleF.Intersect(destination, ClientRectangle);
        if (visible.Width < 0.5f || visible.Height < 0.5f)
        {
            return;
        }

        float sourceX = Math.Clamp((visible.X - destination.X) / _scale, 0, _image.Width);
        float sourceY = Math.Clamp((visible.Y - destination.Y) / _scale, 0, _image.Height);
        float sourceWidth = Math.Min(visible.Width / _scale, _image.Width - sourceX);
        float sourceHeight = Math.Min(visible.Height / _scale, _image.Height - sourceY);
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            return;
        }

        if (!_checkerboardOutsideImage)
        {
            DrawCheckerboard(graphics, Rectangle.Round(visible));
        }

        graphics.InterpolationMode = _scale < 1f
            ? InterpolationMode.HighQualityBilinear
            : InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        RectangleF source = new(sourceX, sourceY, sourceWidth, sourceHeight);
        Bitmap? display = DisplayImage(_image, source);
        if (display is not null)
        {
            float scaleX = (float)display.Width / _displayRegion.Width;
            float scaleY = (float)display.Height / _displayRegion.Height;
            source = new RectangleF(
                (source.X - _displayRegion.X) * scaleX,
                (source.Y - _displayRegion.Y) * scaleY,
                source.Width * scaleX, source.Height * scaleY);
        }

        graphics.DrawImage(
            display ?? _image,
            Rectangle.Round(visible),
            source.X,
            source.Y,
            source.Width,
            source.Height,
            GraphicsUnit.Pixel,
            display is null ? _attributes : null);
        using Pen border = new(Theme.Border);
        graphics.DrawRectangle(
            border, destination.X, destination.Y, destination.Width - 1, destination.Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _image?.Dispose();
            ClearDisplayImage();
            _attributes.Dispose();
            _checkerBrush?.Dispose();
            _checkerTile?.Dispose();
        }

        base.Dispose(disposing);
    }

    private Bitmap? DisplayImage(Bitmap image, RectangleF visible)
    {
        Rectangle bounds = new(0, 0, image.Width, image.Height);
        if (_scale < 0.5f)
        {
            // Keep a filtered power-of-two reduction across ordinary fit resizes.
            // The original stays available for accurate crops and 1:1 inspection.
            if (_displayImage is not null && _displayReduction > 1
                && _scale * _displayReduction is >= 0.3f and <= 1f)
            {
                return _displayImage;
            }

            int reduction = 2;
            while (_scale * reduction < 0.5f)
            {
                reduction *= 2;
            }

            int width = Math.Max(1, image.Width / reduction);
            int height = Math.Max(1, image.Height / reduction);
            if ((long)width * height <= DisplayPixelBudget)
            {
                ClearDisplayImage();
                _displayImage = BitmapSurface.Create(width, height, bitmap =>
                {
                    using Graphics canvas = Graphics.FromImage(bitmap);
                    canvas.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    canvas.PixelOffsetMode = PixelOffsetMode.Half;
                    canvas.DrawImage(image, new Rectangle(0, 0, width, height),
                        0, 0, image.Width, image.Height, GraphicsUnit.Pixel, _attributes);
                });
                _displayRegion = bounds;
                _displayReduction = reduction;
                return _displayImage;
            }
        }

        Rectangle needed = Rectangle.FromLTRB(
            (int)MathF.Floor(visible.Left), (int)MathF.Floor(visible.Top),
            (int)MathF.Ceiling(visible.Right), (int)MathF.Ceiling(visible.Bottom));
        needed = Rectangle.Intersect(bounds, Rectangle.Inflate(needed, 2, 2));
        if (_displayImage is not null && _displayReduction == 1 && _displayRegion.Contains(needed))
        {
            return _displayImage;
        }

        Rectangle region = Rectangle.Intersect(bounds,
            Rectangle.Inflate(needed, needed.Width / 2, needed.Height / 2));
        if ((long)region.Width * region.Height > DisplayPixelBudget)
        {
            region = needed;
            if ((long)region.Width * region.Height > DisplayPixelBudget)
            {
                return null;
            }
        }

        ClearDisplayImage();
        _displayImage = ProjectChannels(image, region, _channel);
        _displayRegion = region;
        _displayReduction = 1;
        return _displayImage;
    }

    private static Bitmap ProjectChannels(Bitmap image, Rectangle region, ChannelView channel)
    {
        return BitmapSurface.Create(region.Width, region.Height, bitmap =>
        {
            BitmapData source = image.LockBits(region, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                BitmapData target = bitmap.LockBits(new Rectangle(0, 0, region.Width, region.Height),
                    ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int shift = channel switch
                    {
                        ChannelView.Alpha => 24,
                        ChannelView.Red => 16,
                        ChannelView.Green => 8,
                        _ => 0,
                    };
                    int[] pixels = new int[region.Width];
                    for (int y = 0; y < region.Height; y++)
                    {
                        Marshal.Copy(BitmapSurface.RowAddress(source, y, region.Width), pixels, 0, pixels.Length);
                        if (channel == ChannelView.Rgb)
                        {
                            for (int x = 0; x < pixels.Length; x++)
                            {
                                pixels[x] |= unchecked((int)0xff000000);
                            }
                        }
                        else
                        {
                            for (int x = 0; x < pixels.Length; x++)
                            {
                                int value = (pixels[x] >> shift) & 0xff;
                                pixels[x] = (value * 0x010101) | unchecked((int)0xff000000);
                            }
                        }

                        Marshal.Copy(pixels, 0, BitmapSurface.RowAddress(target, y, region.Width), pixels.Length);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(target);
                }
            }
            finally
            {
                image.UnlockBits(source);
            }
        });
    }

    private void ClearDisplayImage()
    {
        _displayImage?.Dispose();
        _displayImage = null;
    }

    private void Center()
    {
        if (_image is null)
        {
            return;
        }

        _origin = new PointF(
            (ClientSize.Width - _image.Width * _scale) / 2f,
            (ClientSize.Height - _image.Height * _scale) / 2f);
        Invalidate();
    }

    private void DrawCheckerboard(Graphics graphics, Rectangle bounds)
    {
        int expected = Math.Max(8, (int)Math.Round(8 * DeviceDpi / 96f * _dpiScale));
        if (_checkerBrush is null || _checkerTileSize != expected)
        {
            _checkerBrush?.Dispose();
            _checkerTile?.Dispose();
            _checkerTileSize = expected;
            int tileSize = expected * 2;
            _checkerTile = new Bitmap(tileSize, tileSize);
            using (Graphics tile = Graphics.FromImage(_checkerTile))
            {
                tile.Clear(Theme.CheckerDark);
                using SolidBrush light = new(Theme.CheckerLight);
                tile.FillRectangle(light, 0, 0, expected, expected);
                tile.FillRectangle(light, expected, expected, expected, expected);
            }

            _checkerBrush = new TextureBrush(_checkerTile);
        }

        graphics.FillRectangle(_checkerBrush, bounds);
    }

    private void DrawMessage(Graphics graphics)
    {
        if (string.IsNullOrEmpty(_message))
        {
            return;
        }

        Rectangle bounds = Rectangle.Inflate(ClientRectangle, -24, -24);
        TextRenderer.DrawText(
            graphics,
            _message,
            Font,
            bounds,
            _messageIsError ? Theme.Error : Theme.Muted,
            TextFormatFlags.HorizontalCenter
            | TextFormatFlags.VerticalCenter
            | TextFormatFlags.WordBreak);
    }

    private static ImageAttributes BuildAttributes(ChannelView view)
    {
        // gdi+ maps rows to source channels and adds the last row as a constant.
        float[][] rows = view switch
        {
            ChannelView.Rgb =>
            [
                [1, 0, 0, 0, 0],
                [0, 1, 0, 0, 0],
                [0, 0, 1, 0, 0],
                [0, 0, 0, 0, 0],
                [0, 0, 0, 1, 1],
            ],
            ChannelView.Alpha =>
            [
                [0, 0, 0, 0, 0],
                [0, 0, 0, 0, 0],
                [0, 0, 0, 0, 0],
                [1, 1, 1, 0, 0],
                [0, 0, 0, 1, 1],
            ],
            ChannelView.Red =>
            [
                [1, 1, 1, 0, 0],
                [0, 0, 0, 0, 0],
                [0, 0, 0, 0, 0],
                [0, 0, 0, 0, 0],
                [0, 0, 0, 1, 1],
            ],
            ChannelView.Green =>
            [
                [0, 0, 0, 0, 0],
                [1, 1, 1, 0, 0],
                [0, 0, 0, 0, 0],
                [0, 0, 0, 0, 0],
                [0, 0, 0, 1, 1],
            ],
            ChannelView.Blue =>
            [
                [0, 0, 0, 0, 0],
                [0, 0, 0, 0, 0],
                [1, 1, 1, 0, 0],
                [0, 0, 0, 0, 0],
                [0, 0, 0, 1, 1],
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(view)),
        };

        ImageAttributes attributes = new();
        attributes.SetColorMatrix(
            new ColorMatrix(rows), ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
        return attributes;
    }
}
