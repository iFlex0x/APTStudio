// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.ArchiveExplorer;

internal readonly record struct TextureFacetSize(int Width, int Height, int Count);

internal readonly record struct TextureFacetMip(int MipCount, int Count);

/// <summary>
/// Immutable texture-filter facets for one archive scope. The menu renders
/// these groups instead of rescanning the catalogue on every open.
/// </summary>
internal sealed record TextureFacets(
    int Count,
    IReadOnlyList<TextureCodec> Codecs,
    IReadOnlyList<TextureFacetSize> Sizes,
    IReadOnlyList<TextureFacetMip> Mips)
{
    internal static TextureFacets Build(IEnumerable<AssetEntry> entries, string? scope)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Dictionary<TextureCodec, int> codecs = new();
        Dictionary<(int Width, int Height), int> sizes = new();
        Dictionary<int, int> mips = new();
        int count = 0;
        foreach (AssetEntry entry in entries)
        {
            if (!entry.IsBitmap
                || entry.Bitmap is not { } bitmap
                || !ArchiveScope.Contains(entry.ArchivePath, scope))
            {
                continue;
            }

            count++;
            codecs[bitmap.Format.Codec] = codecs.GetValueOrDefault(bitmap.Format.Codec) + 1;
            (int, int) size = (bitmap.Width, bitmap.Height);
            sizes[size] = sizes.GetValueOrDefault(size) + 1;
            mips[bitmap.MipCount] = mips.GetValueOrDefault(bitmap.MipCount) + 1;
        }

        return new TextureFacets(
            count,
            codecs.Keys.Order().ToArray(),
            sizes
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key.Width)
                .ThenBy(pair => pair.Key.Height)
                .Take(12)
                .Select(pair => new TextureFacetSize(pair.Key.Width, pair.Key.Height, pair.Value))
                .ToArray(),
            mips
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key)
                .Take(12)
                .Select(pair => new TextureFacetMip(pair.Key, pair.Value))
                .ToArray());
    }
}
