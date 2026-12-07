// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Audio;

namespace AptStudio.Desktop.ArchiveExplorer;

internal static class AudioConversion
{
    internal static byte[] ToOgg(AudioEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using FileStream stream = new(
            entry.PackPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return WemConverter.ToOgg(
            stream,
            entry.Offset,
            entry.Size,
            $"{entry.PackName} 0x{entry.Id:X8}",
            cancellationToken);
    }
}
