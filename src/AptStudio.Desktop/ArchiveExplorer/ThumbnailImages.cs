// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal static class ThumbnailImages
{
    // A cached placeholder means the thumbnail is not ready; the row stays unassigned.
    public static bool TryAdd<TKey>(
        ImageList images,
        IDictionary<TKey, int> indexes,
        TKey key,
        Bitmap candidate,
        Bitmap placeholder)
        where TKey : notnull
    {
        if (indexes.ContainsKey(key) || ReferenceEquals(candidate, placeholder))
        {
            return false;
        }

        using Bitmap scaled = TextureThumbnails.Scale(candidate, images.ImageSize);
        images.Images.Add(scaled);
        indexes[key] = images.Images.Count - 1;
        return true;
    }
}
