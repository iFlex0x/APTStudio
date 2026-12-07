// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace AptStudio.Cli;

internal static class CliFormat
{
    internal static string N(long value) =>
        value.ToString("N0", CultureInfo.InvariantCulture);

    internal static string F(float value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);
}
