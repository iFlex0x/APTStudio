// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Assets;

// CRC-64/ECMA-182, non-reflected, init 0. The game lowercases names before hashing.
public static class AsoboHash
{
    private const ulong Polynomial = 0x42F0E1EBA9EA3693;

    /// <summary>Computes the hash of an ASCII asset name.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="text"/> contains a non-ASCII character.
    /// </exception>
    public static ulong Compute(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ulong crc = 0;
        foreach (char c in text)
        {
            if (c > '\u007F')
            {
                // The game hashes byte strings. Casting UTF-16 code units would
                // silently alias distinct names, and no encoding is established
                // for non-ASCII text, so reject it rather than invent one.
                throw new ArgumentException(
                    $"Asobo hash text must be ASCII; found U+{(int)c:X4}.", nameof(text));
            }

            byte value = c is >= 'A' and <= 'Z' ? (byte)(c + 32) : (byte)c;
            crc ^= (ulong)value << 56;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000000000000000) != 0
                    ? (crc << 1) ^ Polynomial
                    : crc << 1;
            }
        }

        return crc;
    }
}
