// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace AptStudio.Cli;

internal static class CliHash
{
    internal static bool TryParse(string text, out ulong value)
    {
        string digits = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? text[2..]
            : text;
        return ulong.TryParse(
            digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    internal static ulong Require(string text)
    {
        if (!TryParse(text, out ulong value))
        {
            throw new CliCommandException(1, $"'{text}' is not a 64-bit hex hash.");
        }

        return value;
    }
}
