// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;

namespace AptStudio.Desktop.Browser;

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
