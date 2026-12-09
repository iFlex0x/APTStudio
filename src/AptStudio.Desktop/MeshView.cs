// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using System.Drawing.Imaging;
using System.Numerics;
using AptStudio.Core.Meshes;

namespace AptStudio.Desktop;

internal readonly record struct MeshCamera(float Yaw, float Pitch, float Zoom, PointF Pan)
{
    public MeshCamera Orbit(int dx, int dy) => this with
    {
        Yaw = Yaw + dx * 0.01f,
        Pitch = Math.Clamp(Pitch + dy * 0.01f, -1.45f, 1.45f),
    };

    public MeshCamera Move(int dx, int dy) => this with
    {
        Pan = new PointF(Pan.X + dx, Pan.Y + dy),
    };

    public MeshCamera ZoomBy(int delta) => this with
    {
        Zoom = Math.Clamp(Zoom * MathF.Pow(1.15f, delta / 120f), 0.15f, 12f),
    };
}

internal sealed class MeshView : Control
{
    private MeshGeometry? _mesh;
    private ImmutableArray<Vector3> _points = [];
    private ImmutableArray<Vector3> _normals = [];
    private Vector3 _center;
    private float _radius = 1f;
    private float _yaw = 0.65f;
    private float _pitch = 0.35f;
    private float _zoom = 1f;
    private PointF _pan;
    private bool _wireframe;
    private bool _rotating;
    private bool _panning;
    private Point _lastMouse;
    private string? _message = "Select a mesh.";
    private bool _messageIsError;
    private Bitmap? _target;
    private int[] _pixels = [];
    private float[] _depth = [];
    private float[] _sx = [];
    private float[] _sy = [];
    private float[] _sz = [];
    private float[] _inverseW = [];
    private float[] _light = [];
    private Vector4[] _clip = [];
    private bool[] _valid = [];
    private SurfaceTextures? _surface;
    private bool _dirty = true;

    public MeshView()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable,
            true);
        BackColor = Theme.Background;
        TabStop = true;
    }

    public MeshCamera Camera => new(_yaw, _pitch, _zoom, _pan);

    public bool Wireframe => _wireframe;

    public void SetCamera(MeshCamera camera)
    {
        _yaw = camera.Yaw;
        _pitch = camera.Pitch;
        _zoom = camera.Zoom;
        _pan = camera.Pan;
        _dirty = true;
        Invalidate();
    }

    public void SetMesh(MeshGeometry mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ApplyMesh(mesh);
    }

    public void SetMesh(SurfaceTextureSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ApplyMesh(source.Surface.Geometry, SurfaceTextures.Create(source));
    }

    // Attach or drop textures without refitting or moving the camera.
    public void SetSurface(SurfaceTextureSource? source)
    {
        _surface = SurfaceTextures.Create(source);
        _dirty = true;
        Invalidate();
    }

    private void ApplyMesh(MeshGeometry mesh, SurfaceTextures? surface = null)
    {
        _mesh = mesh;
        _points = mesh.Positions;
        _normals = mesh.Normals;
        _center = (mesh.Min + mesh.Max) * 0.5f;
        _radius = MathF.Max((mesh.Max - mesh.Min).Length() * 0.5f, 1e-6f);
        _surface = surface;
        _message = null;
        _messageIsError = false;
        Fit();
    }

    public void SetPositions(ImmutableArray<Vector3> positions)
    {
        if (_mesh is null)
        {
            return;
        }

        if (positions.IsDefault || positions.Length != _points.Length)
        {
            throw new ArgumentException(
                $"expected {_points.Length} positions.",
                nameof(positions));
        }

        _points = positions;
        _normals = [];
        _dirty = true;
        Invalidate();
    }

    public void ShowMessage(string text, bool error)
    {
        _mesh = null;
        _points = [];
        _normals = [];
        _surface = null;
        _message = text;
        _messageIsError = error;
        _dirty = true;
        Invalidate();
    }

    public void Fit()
    {
        _yaw = 0.65f;
        _pitch = 0.35f;
        _zoom = 1f;
        _pan = PointF.Empty;
        _dirty = true;
        Invalidate();
    }

    public void SetWireframe(bool wireframe)
    {
        if (_wireframe == wireframe)
        {
            return;
        }

        _wireframe = wireframe;
        _dirty = true;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _target?.Dispose();
        _target = null;
        _dirty = true;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_mesh is null)
        {
            return;
        }

        Focus();
        _lastMouse = e.Location;
        _rotating = e.Button == MouseButtons.Left;
        _panning = e.Button is MouseButtons.Right or MouseButtons.Middle;
        Capture = _rotating || _panning;
        Cursor = _rotating ? Cursors.SizeAll : _panning ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_rotating && !_panning)
        {
            return;
        }

        int dx = e.X - _lastMouse.X;
        int dy = e.Y - _lastMouse.Y;
        _lastMouse = e.Location;
        SetCamera(_rotating ? Camera.Orbit(dx, dy) : Camera.Move(dx, dy));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _rotating = false;
        _panning = false;
        Capture = false;
        Cursor = Cursors.Default;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_mesh is null)
        {
            return;
        }

        SetCamera(Camera.ZoomBy(e.Delta));
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        Fit();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.Clear(Theme.Background);
        if (_mesh is null)
        {
            DrawMessage(graphics);
            return;
        }

        int width = ClientSize.Width;
        int height = ClientSize.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        Bitmap target = EnsureTarget(width, height);
        if (_dirty)
        {
            Render(target, width, height);
            _dirty = false;
        }

        graphics.DrawImageUnscaled(target, 0, 0);
    }

    private Bitmap EnsureTarget(int width, int height)
    {
        if (_target is not null && _target.Width == width && _target.Height == height)
        {
            return _target;
        }

        if ((long)width * height > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width), width, "Render target is larger than an Int32 index space.");
        }

        int[] pixels = new int[width * height];
        float[] depth = new float[pixels.Length];
        Bitmap target = new(width, height, PixelFormat.Format32bppArgb);
        Bitmap? previous = _target;
        _target = target;
        _pixels = pixels;
        _depth = depth;
        _dirty = true;
        previous?.Dispose();
        return target;
    }

    private void EnsureProjectionBuffers(int count)
    {
        if (_sx.Length >= count)
        {
            return;
        }

        _sx = new float[count];
        _sy = new float[count];
        _sz = new float[count];
        _inverseW = new float[count];
        _light = new float[count];
        _clip = new Vector4[count];
        _valid = new bool[count];
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _target?.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Render(Bitmap target, int width, int height)
    {
        RenderInto(width, height, _pixels, _depth);
        BitmapSurface.CopyPixels(target, width, height, _pixels);
    }

    internal Bitmap RenderToBitmap(int width, int height) =>
        RenderToBitmap(width, height, null);

    // Tests inject a bitmap factory to reach the copy-cleanup path; production passes null.
    internal Bitmap RenderToBitmap(
        int width,
        int height,
        Func<int, int, Bitmap>? create)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);
        if ((long)w * h > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width), width, "Render target is larger than an Int32 index space.");
        }

        int[] pixels = new int[w * h];
        float[] depth = new float[pixels.Length];
        RenderInto(w, h, pixels, depth);
        return BitmapSurface.CopyFrom(w, h, pixels, create);
    }

    private void RenderInto(int width, int height, int[] pixels, float[] depth)
    {
        Array.Fill(pixels, Theme.Background.ToArgb());
        Array.Fill(depth, float.PositiveInfinity);
        if (_mesh is null)
        {
            return;
        }

        float aspect = width / (float)height;
        Matrix4x4 rotation = Matrix4x4.CreateRotationY(_yaw) * Matrix4x4.CreateRotationX(_pitch);
        Matrix4x4 matrix = Matrix4x4.CreateTranslation(-_center)
            * Matrix4x4.CreateScale(1f / _radius)
            * rotation
            * Matrix4x4.CreateTranslation(
                _pan.X * 0.004f / _zoom, -_pan.Y * 0.004f / _zoom, 0f)
            * Matrix4x4.CreateTranslation(0f, 0f, -3f / _zoom)
            * Matrix4x4.CreatePerspectiveFieldOfView(0.7f, aspect, 0.05f, 20f);

        ReadOnlySpan<Vector3> points = _points.AsSpan();
        ReadOnlySpan<int> indices = _mesh.Indices.AsSpan();
        int count = points.Length;
        EnsureProjectionBuffers(count);
        float[] sx = _sx;
        float[] sy = _sy;
        float[] sz = _sz;
        float[] inverseW = _inverseW;
        Vector4[] clipPositions = _clip;
        bool[] valid = _valid;
        for (int index = 0; index < count; index++)
        {
            Vector4 clip = Vector4.Transform(new Vector4(points[index], 1f), matrix);
            clipPositions[index] = clip;
            if (!Clipper.TryProject(
                clip, width, height,
                out sx[index], out sy[index], out sz[index], out inverseW[index]))
            {
                valid[index] = false;
                continue;
            }

            valid[index] = true;
        }

        ImmutableArray<Vector3> normals = _normals;
        bool smooth = normals.Length == count;
        float[] vertexLight = _light;
        if (smooth)
        {
            MeshShading.FillVertexLight(normals, rotation, 0.45f, 0.55f, vertexLight);
        }

        SurfaceTextures? surfaceTextures = _surface;
        Span<ClipVertex> polygon = stackalloc ClipVertex[Clipper.MaxPolygonVertices];
        for (int triangle = 0; triangle + 2 < indices.Length; triangle += 3)
        {
            int i0 = indices[triangle];
            int i1 = indices[triangle + 1];
            int i2 = indices[triangle + 2];
            if ((uint)i0 >= (uint)count
                || (uint)i1 >= (uint)count
                || (uint)i2 >= (uint)count)
            {
                continue;
            }

            Vector3 p0 = points[i0];
            Vector3 p1 = points[i1];
            Vector3 p2 = points[i2];
            Vector3 normal = Vector3.Cross(p1 - p0, p2 - p0);
            if (normal.LengthSquared() < 1e-12f)
            {
                continue;
            }

            normal = Vector3.Normalize(Vector3.TransformNormal(normal, rotation));
            float light = 0.45f + 0.55f * MathF.Abs(Vector3.Dot(normal, MeshShading.LightDirection));
            bool triangleSmooth = smooth
                && !float.IsNaN(vertexLight![i0])
                && !float.IsNaN(vertexLight![i1])
                && !float.IsNaN(vertexLight![i2]);
            MeshShading shading = triangleSmooth
                ? MeshShading.Smooth(vertexLight![i0], vertexLight![i1], vertexLight![i2])
                : MeshShading.Flat(light, 0);
            if (valid[i0] && valid[i1] && valid[i2])
            {
                SurfaceTriangle texture = surfaceTextures is null
                    ? SurfaceTriangle.Shaded
                    : surfaceTextures.Triangle(triangle / 3, i0, i1, i2, inverseW);
                if (texture.IsHidden)
                {
                    continue;
                }

                Rasterize(
                    (sx[i0], sy[i0], sz[i0]),
                    (sx[i1], sy[i1], sz[i1]),
                    (sx[i2], sy[i2], sz[i2]),
                    shading,
                    texture,
                    depthOnly: _wireframe,
                    pixels,
                    depth,
                    width,
                    height);
                continue;
            }

            if (surfaceTextures?.IsHidden(triangle / 3) == true)
            {
                continue;
            }

            bool textured = surfaceTextures?.CanSampleTexture(
                triangle / 3, i0, i1, i2) == true;
            ClipVertex a = new(
                clipPositions[i0], textured ? surfaceTextures!.Uv(i0) : default,
                triangleSmooth ? vertexLight![i0] : 0f);
            ClipVertex b = new(
                clipPositions[i1], textured ? surfaceTextures!.Uv(i1) : default,
                triangleSmooth ? vertexLight![i1] : 0f);
            ClipVertex c = new(
                clipPositions[i2], textured ? surfaceTextures!.Uv(i2) : default,
                triangleSmooth ? vertexLight![i2] : 0f);
            ReadOnlySpan<ClipVertex> input = [a, b, c];
            int polygonCount = Clipper.ClipTriangle(input, polygon);
            if (polygonCount < 3)
            {
                continue;
            }

            bool projected = true;
            for (int vertex = 0; vertex < polygonCount; vertex++)
            {
                if (!Clipper.TryProject(
                    polygon[vertex].Clip,
                    width,
                    height,
                    out _,
                    out _,
                    out _,
                    out _))
                {
                    projected = false;
                    break;
                }
            }

            if (!projected)
            {
                continue;
            }

            for (int vertex = 1; vertex < polygonCount - 1; vertex++)
            {
                if (!TryProjectVertex(polygon[0], width, height, out var pa)
                    || !TryProjectVertex(polygon[vertex], width, height, out var pb)
                    || !TryProjectVertex(polygon[vertex + 1], width, height, out var pc))
                {
                    continue;
                }

                MeshShading clippedShading = triangleSmooth
                    ? MeshShading.Smooth(
                        polygon[0].Light, polygon[vertex].Light,
                        polygon[vertex + 1].Light)
                    : MeshShading.Flat(light, 0);
                SurfaceTriangle texture = textured
                    ? surfaceTextures!.Triangle(
                        triangle / 3, polygon[0], polygon[vertex], polygon[vertex + 1])
                    : SurfaceTriangle.Shaded;
                Rasterize(
                    pa,
                    pb,
                    pc,
                    clippedShading,
                    texture,
                    depthOnly: _wireframe,
                    pixels,
                    depth,
                    width,
                    height);
            }
        }

        if (_wireframe)
        {
            int line = Theme.Accent.ToArgb();
            for (int triangle = 0; triangle + 2 < indices.Length; triangle += 3)
            {
                int i0 = indices[triangle];
                int i1 = indices[triangle + 1];
                int i2 = indices[triangle + 2];
                if ((uint)i0 >= (uint)count
                    || (uint)i1 >= (uint)count
                    || (uint)i2 >= (uint)count)
                {
                    continue;
                }

                ClipVertex a = new(clipPositions[i0], default);
                ClipVertex b = new(clipPositions[i1], default);
                ClipVertex c = new(clipPositions[i2], default);
                DrawLine(a, b, line, pixels, depth, width, height);
                DrawLine(b, c, line, pixels, depth, width, height);
                DrawLine(c, a, line, pixels, depth, width, height);
            }
        }
    }

    private static bool TryProjectVertex(
        in ClipVertex vertex,
        int width,
        int height,
        out (float X, float Y, float Z) point)
    {
        if (Clipper.TryProject(
            vertex.Clip,
            width,
            height,
            out float x,
            out float y,
            out float z,
            out _))
        {
            point = (x, y, z);
            return true;
        }

        point = default;
        return false;
    }

    private void Rasterize(
        (float X, float Y, float Z) a,
        (float X, float Y, float Z) b,
        (float X, float Y, float Z) c,
        in MeshShading shading,
        SurfaceTriangle surface,
        bool depthOnly,
        int[] pixels,
        float[] depth,
        int width,
        int height)
    {
        float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (!float.IsFinite(area) || MathF.Abs(area) < 0.001f)
        {
            return;
        }

        float minXValue = MathF.Min(a.X, MathF.Min(b.X, c.X));
        float maxXValue = MathF.Max(a.X, MathF.Max(b.X, c.X));
        float minYValue = MathF.Min(a.Y, MathF.Min(b.Y, c.Y));
        float maxYValue = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
        if (!float.IsFinite(minXValue) || !float.IsFinite(maxXValue)
            || !float.IsFinite(minYValue) || !float.IsFinite(maxYValue)
            || maxXValue < 0.5f || minXValue > width - 0.5f
            || maxYValue < 0.5f || minYValue > height - 0.5f)
        {
            return;
        }

        float clampedMinX = Math.Clamp(minXValue, 0f, width - 1f);
        float clampedMaxX = Math.Clamp(maxXValue, 0f, width - 1f);
        float clampedMinY = Math.Clamp(minYValue, 0f, height - 1f);
        float clampedMaxY = Math.Clamp(maxYValue, 0f, height - 1f);
        int minX = (int)MathF.Floor(clampedMinX);
        int maxX = (int)MathF.Ceiling(clampedMaxX);
        int minY = (int)MathF.Floor(clampedMinY);
        int maxY = (int)MathF.Ceiling(clampedMaxY);
        if (minX > maxX || minY > maxY)
        {
            return;
        }

        float inverseArea = 1f / area;
        for (int y = minY; y <= maxY; y++)
        {
            float py = y + 0.5f;
            int row = y * width;
            for (int x = minX; x <= maxX; x++)
            {
                float px = x + 0.5f;
                float w0 = (c.X - b.X) * (py - b.Y) - (c.Y - b.Y) * (px - b.X);
                float w1 = (a.X - c.X) * (py - c.Y) - (a.Y - c.Y) * (px - c.X);
                float w2 = (b.X - a.X) * (py - a.Y) - (b.Y - a.Y) * (px - a.X);
                float l0 = w0 * inverseArea;
                float l1 = w1 * inverseArea;
                float l2 = w2 * inverseArea;
                if (l0 < 0f || l1 < 0f || l2 < 0f)
                {
                    continue;
                }

                float z = l0 * a.Z + l1 * b.Z + l2 * c.Z;
                int index = row + x;
                if (z >= depth[index])
                {
                    continue;
                }

                depth[index] = z;
                if (!depthOnly)
                {
                    pixels[index] = surface.IsTextured
                        && surface.TrySample(l0, l1, l2, out int sampled)
                        ? sampled
                        : Shade(shading.At(l0, l1, l2) * (1f - (0.25f * z)));
                }
            }
        }
    }

    private static void DrawLine(
        ClipVertex start,
        ClipVertex end,
        int color,
        int[] pixels,
        float[] depth,
        int width,
        int height)
    {
        if (!Clipper.TryProjectLine(start, end, width, height, out ScreenLine line))
        {
            return;
        }

        float dx = line.X1 - line.X0;
        float dy = line.Y1 - line.Y0;
        int steps = (int)MathF.Ceiling(MathF.Max(MathF.Abs(dx), MathF.Abs(dy)));
        if (steps <= 0)
        {
            return;
        }

        for (int step = 0; step <= steps; step++)
        {
            float t = step / (float)steps;
            int x = (int)MathF.Round(line.X0 + dx * t);
            int y = (int)MathF.Round(line.Y0 + dy * t);
            if (x < 0 || x >= width || y < 0 || y >= height)
            {
                continue;
            }

            float z = line.Z0 + (line.Z1 - line.Z0) * t;
            int index = y * width + x;
            if (z <= depth[index] + 0.0005f)
            {
                pixels[index] = color;
            }
        }
    }

    private static int Shade(float light)
    {
        byte value = (byte)Math.Clamp(light * 210f, 0f, 255f);
        int red = (int)(value * 0.75f);
        int green = (int)(value * 0.85f);
        return unchecked((int)0xFF000000) | (red << 16) | (green << 8) | value;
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
}
