// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;

namespace AptStudio.Desktop.Browser;

/// <summary>
/// Weak source-revision policy for model reads that do not pass through a Core
/// occurrence resolver. Texture decoding already applies the same before/after
/// policy in <c>TextureSource</c>; model thumbnails had no equivalent gate.
/// A missing or unusable captured revision stays best-effort, matching the
/// documented <c>SourceRevision</c> contract; a usable revision that no longer
/// matches the body is rejected.
/// </summary>
internal static class ModelSource
{
    internal static bool IsCurrent(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Revision is not { IsUsable: true } revision
            || revision.Matches(entry.BodyArchivePath);
    }

    internal static void RequireCurrent(AssetEntry entry)
    {
        if (!IsCurrent(entry))
        {
            throw new InvalidDataException(
                $"model 0x{entry.NameHash:X16} changed since cataloging.");
        }
    }
}
