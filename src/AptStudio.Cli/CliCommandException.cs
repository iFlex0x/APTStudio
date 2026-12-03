// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Cli;

// Expected command failure with an explicit exit code. Handlers throw it instead
// of printing and returning from many nested branches; the application boundary
// is the only place that writes the message and converts it to a process code.
internal sealed class CliCommandException(int exitCode, string message) : Exception(message)
{
    internal int ExitCode { get; } = exitCode;
}
