// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;

namespace AptStudio.Cli;

internal static class CliOutput
{
    // Both product writers (texture export and audio conversion) pass through the
    // same protected destination contract. A destination refusal is invalid
    // input, not an operational failure.
    internal static OutputDestination Require(string gameRoot, string path)
    {
        try
        {
            return OutputDestination.Create(gameRoot, path, overwrite: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new CliCommandException(1, ex.Message);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException)
        {
            throw new CliCommandException(1, $"invalid output path: {ex.Message}");
        }
    }
}
