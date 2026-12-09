// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using AptStudio.Core.Assets;
using AptStudio.Core.Skeletons;

namespace AptStudio.Desktop.ArchiveExplorer;

internal readonly record struct AssetSearchQuery(
    string Text, bool Exact = false, ulong? Hash = null, ulong? AlternateHash = null,
    string? ClassSuffix = null)
{
    private bool Prefixed => Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);

    internal static AssetSearchQuery Parse(string query)
    {
        string text = query.Trim();
        int dot = text.LastIndexOf('.');
        if (dot > 0 && text.EndsWith("_Z", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> stem = text.AsSpan(0, dot);
            if (stem.IndexOfAnyExceptInRange('0', '9') == -1)
            {
                return new AssetSearchQuery(text, true, Decimal(stem), ClassSuffix: text[(dot + 1)..]);
            }
        }

        if (text.Length > 0 && text.AsSpan().IndexOfAnyExceptInRange('0', '9') == -1)
        {
            // A 16-digit string can be either a decimal ID or a full hex hash.
            return new AssetSearchQuery(text, true, Decimal(text), text.Length == 16 ? Hex(text) : null);
        }

        bool prefixed = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        ReadOnlySpan<char> hex = prefixed ? text.AsSpan(2) : text.AsSpan();
        return hex.Length == 16 && Hex(hex) is { } hash
            ? new AssetSearchQuery(text, true, hash)
            : new AssetSearchQuery(text);
    }

    internal bool CanMatchMaterialCode => !Exact && !Prefixed && Text.Length != 0
        && Text.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    internal bool Matches(ResearchAsset asset)
    {
        if (Exact)
        {
            return (asset.Hash == Hash || asset.Hash == AlternateHash)
                && (ClassSuffix is null || string.Equals(
                    ClassSuffix, ClassName(asset), StringComparison.OrdinalIgnoreCase));
        }

        if (Text.Length == 0)
        {
            return true;
        }

        if (Prefixed)
        {
            return Text.Length > 2 && asset.HashText.Contains(Text.AsSpan(2), StringComparison.OrdinalIgnoreCase);
        }

        return asset.HashText.Contains(Text, StringComparison.OrdinalIgnoreCase)
            || asset.Archive.Contains(Text, StringComparison.OrdinalIgnoreCase)
            || asset.TypeName.Contains(Text, StringComparison.OrdinalIgnoreCase)
            || asset.Audio?.Name?.Contains(Text, StringComparison.OrdinalIgnoreCase) == true
            || asset.Audio?.Language.Contains(Text, StringComparison.OrdinalIgnoreCase) == true;
    }

    private static string? ClassName(ResearchAsset asset) => asset.Entry?.ClassName
        ?? (asset.Material is { } material ? AssetClass.Name(material.ClassHash)
            : asset.Skeleton is not null ? AssetClass.Name(SkeletonHead.SkeletonClass) : null);

    private static ulong? Decimal(ReadOnlySpan<char> text) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong hash) ? hash : null;

    private static ulong? Hex(ReadOnlySpan<char> text) =>
        ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong hash) ? hash : null;
}
