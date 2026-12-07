// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Games;

namespace AptStudio.Cli;

internal static class CliOutput
{
    // Refusing a destination is an input error; a later write can fail separately.
    internal static OutputDestination Require(string gameRoot, string path, bool overwrite)
    {
        try
        {
            return OutputDestination.Create(gameRoot, path, overwrite);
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
