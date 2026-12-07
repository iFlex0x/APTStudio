// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;

namespace AptStudio.Desktop;

internal readonly struct ClipVertex
{
    public ClipVertex(Vector4 clip, Vector2 uv, float light = 0f)
    {
        Clip = clip;
        Uv = uv;
        Light = light;
    }

    public Vector4 Clip { get; }

    public Vector2 Uv { get; }

    // Object-space light scalar carried through clipping for smooth shading.
    // The wireframe and flat-shaded paths leave it zero.
    public float Light { get; }
}

internal readonly record struct ScreenLine(
    float X0, float Y0, float Z0,
    float X1, float Y1, float Z1);

// Sutherland-Hodgman clipping in homogeneous clip space. The six planes are
// the near/far and four side planes of the projection frustum, so the result
// is already bounded for a screen-space rasterizer. UVs are interpolated in
// clip space, which matches the triangle's linear object-space attributes.
internal static class Clipper
{
    public const int MaxPolygonVertices = 12;

    private const int PlaneCount = 6;
    private const float DepthTolerance = 1e-5f;
    private const float SideTolerance = 1e-5f;

    public static int ClipTriangle(
        ReadOnlySpan<ClipVertex> triangle,
        Span<ClipVertex> output)
    {
        if (triangle.Length != 3 || output.Length < MaxPolygonVertices)
        {
            return 0;
        }

        for (int index = 0; index < triangle.Length; index++)
        {
            if (!IsFinite(triangle[index]))
            {
                return 0;
            }
        }

        Span<ClipVertex> current = stackalloc ClipVertex[MaxPolygonVertices];
        Span<ClipVertex> next = stackalloc ClipVertex[MaxPolygonVertices];
        triangle.CopyTo(current);
        int count = triangle.Length;
        for (int plane = 0; plane < PlaneCount; plane++)
        {
            int written = 0;
            for (int index = 0; index < count; index++)
            {
                ClipVertex start = current[index];
                ClipVertex end = current[(index + 1) % count];
                float startDistance = Distance(start.Clip, plane);
                float endDistance = Distance(end.Clip, plane);
                bool startInside = startDistance >= 0f;
                bool endInside = endDistance >= 0f;
                if (startInside)
                {
                    next[written++] = start;
                }

                if (startInside != endInside)
                {
                    next[written++] = Interpolate(
                        start, end, startDistance / (startDistance - endDistance));
                }
            }

            if (written == 0)
            {
                return 0;
            }

            Span<ClipVertex> swap = current;
            current = next;
            next = swap;
            count = written;
        }

        current[..count].CopyTo(output);
        return count;
    }

    public static bool ClipLine(ref ClipVertex start, ref ClipVertex end)
    {
        if (!IsFinite(start) || !IsFinite(end))
        {
            return false;
        }

        for (int plane = 0; plane < PlaneCount; plane++)
        {
            float startDistance = Distance(start.Clip, plane);
            float endDistance = Distance(end.Clip, plane);
            if (startDistance < 0f && endDistance < 0f)
            {
                return false;
            }

            if (startDistance < 0f)
            {
                start = Interpolate(
                    start, end, startDistance / (startDistance - endDistance));
            }
            else if (endDistance < 0f)
            {
                end = Interpolate(
                    start, end, startDistance / (startDistance - endDistance));
            }
        }

        return true;
    }

    public static bool TryProject(
        Vector4 clip,
        int width,
        int height,
        out float x,
        out float y,
        out float z,
        out float inverseW)
    {
        x = 0f;
        y = 0f;
        z = 0f;
        inverseW = 0f;
        if (!(clip.W > 0.0001f) || !IsFinite(clip))
        {
            return false;
        }

        inverseW = 1f / clip.W;
        float normalizedX = clip.X * inverseW;
        float normalizedY = clip.Y * inverseW;
        if (!float.IsFinite(normalizedX) || !float.IsFinite(normalizedY)
            || MathF.Abs(normalizedX) > 1f + SideTolerance
            || MathF.Abs(normalizedY) > 1f + SideTolerance)
        {
            return false;
        }

        x = (normalizedX * 0.5f + 0.5f) * width;
        y = (0.5f - normalizedY * 0.5f) * height;
        z = clip.Z * inverseW;
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)
            || z < -DepthTolerance || z > 1f + DepthTolerance)
        {
            return false;
        }

        z = Math.Clamp(z, 0f, 1f);
        return true;
    }

    public static bool TryProjectLine(
        ClipVertex start,
        ClipVertex end,
        int width,
        int height,
        out ScreenLine line)
    {
        line = default;
        if (width <= 0 || height <= 0 || !ClipLine(ref start, ref end))
        {
            return false;
        }

        if (!TryProject(start.Clip, width, height, out float x0, out float y0, out float z0, out _)
            || !TryProject(end.Clip, width, height, out float x1, out float y1, out float z1, out _))
        {
            return false;
        }

        float dx = x1 - x0;
        float dy = y1 - y0;
        float dz = z1 - z0;
        float first = 0f;
        float last = 1f;
        float maxX = width - 1f;
        float maxY = height - 1f;
        if (!ClipParameter(-dx, x0, ref first, ref last)
            || !ClipParameter(dx, maxX - x0, ref first, ref last)
            || !ClipParameter(-dy, y0, ref first, ref last)
            || !ClipParameter(dy, maxY - y0, ref first, ref last)
            || first > last)
        {
            return false;
        }

        line = new ScreenLine(
            x0 + dx * first,
            y0 + dy * first,
            z0 + dz * first,
            x0 + dx * last,
            y0 + dy * last,
            z0 + dz * last);
        return true;
    }

    private static bool ClipParameter(
        float direction,
        float distance,
        ref float first,
        ref float last)
    {
        if (direction == 0f)
        {
            return distance >= 0f;
        }

        float at = distance / direction;
        if (direction < 0f)
        {
            if (at > last)
            {
                return false;
            }

            if (at > first)
            {
                first = at;
            }
        }
        else
        {
            if (at < first)
            {
                return false;
            }

            if (at < last)
            {
                last = at;
            }
        }

        return true;
    }

    private static float Distance(Vector4 clip, int plane) =>
        plane switch
        {
            0 => clip.Z,
            1 => clip.W - clip.Z,
            2 => clip.X + clip.W,
            3 => clip.W - clip.X,
            4 => clip.Y + clip.W,
            _ => clip.W - clip.Y,
        };

    private static ClipVertex Interpolate(
        in ClipVertex start,
        in ClipVertex end,
        float amount) =>
        new(
            Vector4.Lerp(start.Clip, end.Clip, amount),
            Vector2.Lerp(start.Uv, end.Uv, amount),
            start.Light + (end.Light - start.Light) * amount);

    private static bool IsFinite(in ClipVertex vertex) =>
        IsFinite(vertex.Clip) && IsFinite(vertex.Uv) && float.IsFinite(vertex.Light);

    private static bool IsFinite(Vector4 value) =>
        float.IsFinite(value.X)
        && float.IsFinite(value.Y)
        && float.IsFinite(value.Z)
        && float.IsFinite(value.W);

    private static bool IsFinite(Vector2 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y);
}
