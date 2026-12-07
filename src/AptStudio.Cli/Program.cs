// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Cli;

internal static class Program
{
    private static int Main(string[] args) =>
        CliApplication.Run(Console.Out, Console.Error, args);
}
