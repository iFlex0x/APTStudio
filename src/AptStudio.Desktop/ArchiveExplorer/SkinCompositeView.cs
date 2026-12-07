// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Meshes;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal delegate Bitmap SkinCompositeRenderer(
    IReadOnlyList<MeshGeometry?> parts,
    int selected,
    int width,
    int height,
    IReadOnlyList<SurfaceTextureSource?>? surfaces,
    MeshCamera camera,
    CancellationToken cancellationToken);

internal sealed class SkinCompositeView : Control
{
    private readonly SkinCompositeRenderer _render;
    private readonly LoadGeneration _generation = new();
    private readonly object _pendingGate = new();
    private readonly SynchronizationContext? _sync;
    private IReadOnlyList<MeshGeometry?> _parts = Array.Empty<MeshGeometry?>();
    private IReadOnlyList<SurfaceTextureSource?> _surfaces = Array.Empty<SurfaceTextureSource?>();
    private string? _contentKey;
    private int _selected = -1;
    private Bitmap? _target;
    private Bitmap? _pending;
    private int _pendingGeneration;
    private Size _pendingSize;
    private bool _handleDestroyed;
    private CancellationTokenSource? _renderCancel;
    private Task? _renderTask;
    private string? _renderError;
    private int _renderCount;
    private bool _renderActive;
    private MeshCamera _camera = SkinPartRenderer.DefaultCamera;
    private bool _cameraPending;
    private MouseButtons _dragButton;
    private Point _lastMouse;

    internal SkinCompositeView()
        : this(SkinPartRenderer.RenderContext)
    {
    }

    internal SkinCompositeView(SkinCompositeRenderer render)
    {
        ArgumentNullException.ThrowIfNull(render);
        _render = render;
        _sync = SynchronizationContext.Current;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint
            | ControlStyles.Selectable,
            true);
        BackColor = ExplorerAppearance.Canvas;
        AccessibleName = "Composite skin preview";
        TabStop = true;
    }

    internal Bitmap? CachedImageForTest => _target;

    internal int RenderCountForTest => _renderCount;

    internal Task? RenderTaskForTest => _renderTask;

    internal MeshCamera Camera => _camera;

    internal void Frame() => SetCamera(SkinPartRenderer.DefaultCamera);

    internal void SetCamera(MeshCamera camera)
    {
        if (_camera == camera)
        {
            return;
        }

        _camera = camera;
        _cameraPending = true;
        if (!_renderActive && _parts.Count > 0)
        {
            RequestRender();
        }
    }

    internal void SetParts(
        IReadOnlyList<MeshGeometry?> parts,
        int selected,
        IReadOnlyList<SurfaceTextureSource?>? surfaces = null,
        string? contentKey = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        bool sameContent = contentKey is not null
            && _contentKey is not null
            && string.Equals(contentKey, _contentKey, StringComparison.Ordinal);
        _contentKey = contentKey;
        _parts = parts.ToArray();
        _selected = selected;
        _surfaces = surfaces?.ToArray() ?? Array.Empty<SurfaceTextureSource?>();
        if (!sameContent)
        {
            DisposeTarget();
            Invalidate();
        }

        RequestRender();
    }

    internal void Select(int selected)
    {
        if (_selected == selected)
        {
            return;
        }

        _selected = selected;
        RequestRender();
    }

    internal void PaintForTest(Graphics graphics) =>
        OnPaint(new PaintEventArgs(graphics, ClientRectangle));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_parts.Count == 0 || e.Button is not (MouseButtons.Left or MouseButtons.Right or MouseButtons.Middle))
        {
            return;
        }

        Focus();
        _dragButton = e.Button;
        _lastMouse = e.Location;
        Capture = true;
        Cursor = e.Button == MouseButtons.Left ? Cursors.SizeAll : Cursors.Hand;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragButton == MouseButtons.None)
        {
            return;
        }

        int dx = e.X - _lastMouse.X;
        int dy = e.Y - _lastMouse.Y;
        _lastMouse = e.Location;
        SetCamera(_dragButton == MouseButtons.Left ? _camera.Orbit(dx, dy) : _camera.Move(dx, dy));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == _dragButton)
        {
            Capture = false;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture)
        {
            _dragButton = MouseButtons.None;
            Cursor = Cursors.Default;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_parts.Count != 0)
        {
            SetCamera(_camera.ZoomBy(e.Delta));
        }
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        Frame();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        AdoptPendingImage();
        e.Graphics.Clear(BackColor);
        if (_target is not null)
        {
            e.Graphics.DrawImageUnscaled(_target, 0, 0);
        }

        if (_parts.Count == 0)
        {
            TextRenderer.DrawText(
                e.Graphics,
                "No part geometry.",
                Font,
                ClientRectangle,
                Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        else if (_renderError is { } error)
        {
            TextRenderer.DrawText(
                e.Graphics,
                $"Composite preview unavailable: {error}",
                Font,
                Rectangle.Inflate(ClientRectangle, -16, -16),
                Theme.Error,
                TextFormatFlags.HorizontalCenter
                | TextFormatFlags.VerticalCenter
                | TextFormatFlags.WordBreak);
        }
        else if (_target is null)
        {
            TextRenderer.DrawText(
                e.Graphics,
                "Rendering preview…",
                Font,
                ClientRectangle,
                Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        RequestRender();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && _target is null && !_renderActive)
        {
            RequestRender();
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        base.OnHandleDestroyed(e);
        _handleDestroyed = true;
        _generation.Begin();
        Cancel(_renderCancel);
        _renderCancel = null;
        DisposePending();
        _renderActive = false;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _handleDestroyed = false;
        if (Visible && _target is null && !_renderActive)
        {
            RequestRender();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _generation.Begin();
            Cancel(_renderCancel);
            _renderCancel = null;
            DisposePending();
            DisposeTarget();
        }

        base.Dispose(disposing);
    }

    private void RequestRender()
    {
        if (IsDisposed)
        {
            return;
        }

        int width = ClientSize.Width;
        int height = ClientSize.Height;
        _cameraPending = false;
        int generation = _generation.Begin();
        CancellationTokenSource cancel = new();
        CancellationTokenSource? previous = _renderCancel;
        _renderCancel = cancel;
        Cancel(previous);
        DisposePending();

        if (_parts.Count == 0 || width <= 0 || height <= 0)
        {
            _renderCancel = null;
            cancel.Dispose();
            _renderActive = false;
            DisposeTarget();
            Invalidate();
            return;
        }

        if (_target is not null
            && (_target.Width != width || _target.Height != height))
        {
            DisposeTarget();
        }

        IReadOnlyList<MeshGeometry?> parts = _parts;
        IReadOnlyList<SurfaceTextureSource?> surfaces = _surfaces;
        int selected = _selected;
        _renderError = null;
        _renderActive = true;
        _renderTask = RenderAsync(
            parts, selected, width, height, surfaces, _camera, generation, cancel);
    }

    private async Task RenderAsync(
        IReadOnlyList<MeshGeometry?> parts,
        int selected,
        int width,
        int height,
        IReadOnlyList<SurfaceTextureSource?> surfaces,
        MeshCamera camera,
        int generation,
        CancellationTokenSource cancel)
    {
        Bitmap? image = null;
        bool published = false;
        try
        {
            CancellationToken token = cancel.Token;
            image = await Task.Run(
                () => _render(parts, selected, width, height, surfaces, camera, token),
                token);
            if (image is null)
            {
                return;
            }

            if (IsDisposed
                || cancel.IsCancellationRequested
                || !_generation.IsCurrent(generation))
            {
                return;
            }

            PublishOrQueue(image, generation, new Size(width, height));
            published = true;
            image = null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is InvalidDataException
            or NotSupportedException
            or IOException
            or UnauthorizedAccessException)
        {
            if (!IsDisposed
                && !cancel.IsCancellationRequested
                && _generation.IsCurrent(generation))
            {
                _renderError = error.Message;
                Invalidate();
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!IsDisposed && _generation.IsCurrent(generation))
            {
                _renderError = $"Composite preview failed: {error.Message}";
                Invalidate();
            }

            AsyncFaults.Report(error, "composite preview render");
        }
        finally
        {
            if (!published)
            {
                CompleteRender(generation);
            }

            image?.Dispose();
            if (ReferenceEquals(_renderCancel, cancel))
            {
                _renderCancel = null;
            }

            cancel.Dispose();
        }
    }

    private void PublishOrQueue(Bitmap image, int generation, Size size)
    {
        lock (_pendingGate)
        {
            if (IsDisposed
                || _handleDestroyed
                || !_generation.IsCurrent(generation))
            {
                image.Dispose();
                return;
            }

            _pending?.Dispose();
            _pending = image;
            _pendingGeneration = generation;
            _pendingSize = size;
        }

        NotifyPending();
    }

    private void NotifyPending()
    {
        void Adopt() => AdoptPendingImage();

        SynchronizationContext? sync = _sync;
        if (sync is not null)
        {
            try
            {
                sync.Post(_ => Adopt(), null);
                return;
            }
            catch (Exception error) when (error is InvalidOperationException
                or ObjectDisposedException)
            {
                // Fall through to the handle or owner-pending path.
            }
        }

        if (!_handleDestroyed && IsHandleCreated)
        {
            try
            {
                BeginInvoke(Adopt);
            }
            catch (Exception error) when (error is InvalidOperationException
                or ObjectDisposedException)
            {
                // The owner-held pending image remains for the next paint.
            }
        }
    }

    private void DisposePending()
    {
        lock (_pendingGate)
        {
            _pending?.Dispose();
            _pending = null;
        }
    }

    private void AdoptPendingImage()
    {
        Bitmap? pending;
        int generation;
        Size size;
        lock (_pendingGate)
        {
            pending = _pending;
            generation = _pendingGeneration;
            size = _pendingSize;
            _pending = null;
        }

        if (pending is null)
        {
            return;
        }

        if (IsDisposed || _handleDestroyed || !_generation.IsCurrent(generation))
        {
            pending.Dispose();
            return;
        }

        if (size != ClientSize)
        {
            pending.Dispose();
            _renderActive = false;
            RequestRender();
            return;
        }

        Adopt(pending, size);
    }

    private void Adopt(Bitmap image, Size size)
    {
        if (_target is not null
            && (_target.Width != size.Width || _target.Height != size.Height))
        {
            DisposeTarget();
        }

        Bitmap? previous = _target;
        _target = image;
        _renderCount++;
        previous?.Dispose();
        Invalidate();
        FinishFrame();
    }

    private void CompleteRender(int generation)
    {
        if (_generation.IsCurrent(generation))
        {
            FinishFrame();
        }
    }

    private void FinishFrame()
    {
        _renderActive = false;
        // Camera motion can replace the next frame, but must not cancel every
        // in-flight render during a drag of a more expensive skin.
        if (_cameraPending && !_handleDestroyed && !IsDisposed)
        {
            RequestRender();
        }
    }

    private void DisposeTarget()
    {
        _target?.Dispose();
        _target = null;
    }

    private static void Cancel(CancellationTokenSource? cancel)
    {
        try
        {
            cancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The render task already completed and disposed its source.
        }
    }
}
