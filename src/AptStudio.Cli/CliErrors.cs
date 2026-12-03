// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Cli;

internal static class CliErrors
{
    // Most commands treated unreadable or malformed catalog data as an expected
    // failure. Keep their established exit code while removing the repeated catch
    // blocks from each handler.
    internal static int Expected(int exitCode, Func<int> body)
    {
        try
        {
            return body();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            throw new CliCommandException(exitCode, ex.Message);
        }
    }

    // Catalog listings that only caught file-system failures; a malformed cache
    // still surfaces as an unexpected error instead of being hidden as a command
    // failure.
    internal static int ExpectedIo(int exitCode, Func<int> body)
    {
        try
        {
            return body();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliCommandException(exitCode, ex.Message);
        }
    }
}
