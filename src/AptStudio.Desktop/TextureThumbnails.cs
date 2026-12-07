// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Textures;

namespace AptStudio.Desktop;

/// <summary>
/// Shared thumbnail decode policy for the asset table, gallery and thumbnail cache. The mip is
/// chosen from the largest dimension so wide, short surfaces still decode at a useful level, and
/// the scaled bitmap always fits the requested box without upscaling beyond one mip step.
/// </summary>
internal static class TextureThumbnails
{
    internal static Bitmap Produce(TextureEntry texture, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(texture);
        TextureSource.RequireCurrent(texture);
        int longest = Math.Max(width, height);
        int mip = SelectMip(texture.Head, longest);
        using Bitmap image = PreviewBitmap.Decode(texture, mip, CancellationToken.None).Bitmap;
        TextureSource.RequireCurrent(texture);
        return Scale(image, new Size(width, height));
    }

    internal static int SelectMip(BitmapHead head, int targetLongestEdge)
    {
        int longest = Math.Max(1, Math.Max(head.Width, head.Height));
        int mip = 0;
        while (longest > Math.Max(1, targetLongestEdge) * 2 && mip < head.MipCount - 1)
        {
            mip++;
            longest >>= 1;
        }

        return mip;
    }

    internal static Bitmap Scale(Bitmap source, Size size)
    {
        ArgumentNullException.ThrowIfNull(source);
        Bitmap result = new(Math.Max(1, size.Width), Math.Max(1, size.Height));
        try
        {
            using Graphics graphics = Graphics.FromImage(result);
            float factor = Math.Min(
                result.Width / (float)source.Width,
                result.Height / (float)source.Height);
            int width = Math.Max(1, (int)(source.Width * factor));
            int height = Math.Max(1, (int)(source.Height * factor));
            graphics.DrawImage(
                source,
                (result.Width - width) / 2,
                (result.Height - height) / 2,
                width,
                height);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }
}
