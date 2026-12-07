// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Cli;

internal static class CliGameFiles
{
    internal static string[] FindDpcs(
        GameProfile profile,
        List<CatalogFailure> failures)
    {
        try
        {
            return AssetFileEnumeration.EnumerateDpcFiles(
                    profile.Root,
                    profile.AssetRoots,
                    failures,
                    CancellationToken.None,
                    requiredRoots: profile.DataRoots)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliCommandException(1, ex.Message);
        }
    }
}
