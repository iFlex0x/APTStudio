// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;

namespace AptStudio.Cli;

internal static class CliErrors
{
    internal static int Expected(int exitCode, Func<int> body)
    {
        try
        {
            return body();
        }
        catch (AmbiguousBodyException ex)
        {
            throw new CliCommandException(2, ex.Message);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            throw new CliCommandException(exitCode, ex.Message);
        }
    }

    // Let malformed cache data surface as an unexpected error in these listings.
    internal static int ExpectedIo(int exitCode, Func<int> body)
    {
        try
        {
            return body();
        }
        catch (AmbiguousBodyException ex)
        {
            throw new CliCommandException(2, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliCommandException(exitCode, ex.Message);
        }
    }
}
