// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Core.Textures;

public enum TextureFamily
{
    Unknown,
    Block8,
    Block16,
    Linear2,
    Linear4,
    Linear8,
    Linear16,
    Volume,
}

public enum TextureCodec
{
    Unknown,
    Bc1,
    Bc3,
    Bc4,
    Bc5,
    Bc6H,
    Bc7,
    R16Unorm,
}

public sealed record TextureFormat(byte Key, TextureFamily Family, TextureCodec Codec)
{
    public string DisplayName => Codec switch
    {
        TextureCodec.Bc1 => "BC1",
        TextureCodec.Bc3 => "BC3",
        TextureCodec.Bc4 => "BC4",
        TextureCodec.Bc5 => "BC5",
        TextureCodec.Bc6H => "BC6H",
        TextureCodec.Bc7 => "BC7",
        TextureCodec.R16Unorm => "R16",
        _ => $"0x{Key:X2} {Family}",
    };
}

public static class TextureFormats
{
    // Families come from stored size versus dimensions. BC1, BC3, BC4, BC5,
    // BC6H and BC7 have committed synthetic decode fixtures; retained research
    // outside this checkout records BC7 renders, a 0x1E BC4 control and a 0x20
    // BC5 control. The 0x21 BC6H identification is checked against an
    // independent texture2ddecoder decode of the same corpus body. Keys without
    // established color use stay Unknown rather than guessed.
    public static TextureFormat FromKey(ushort rawKey)
    {
        byte key = (byte)(rawKey & 0xFF);
        (TextureFamily family, TextureCodec codec) = key switch
        {
            0x06 or 0x15 => (TextureFamily.Linear4, TextureCodec.Unknown),
            0x0C => (TextureFamily.Linear2, TextureCodec.R16Unorm),
            0x11 => (TextureFamily.Linear8, TextureCodec.Unknown),
            0x19 => (TextureFamily.Linear16, TextureCodec.Unknown),
            0x13 or 0x16 => (TextureFamily.Volume, TextureCodec.Unknown),
            0x1B => (TextureFamily.Block8, TextureCodec.Bc1),
            0x1D => (TextureFamily.Block16, TextureCodec.Bc3),
            0x1E => (TextureFamily.Block8, TextureCodec.Bc4),
            0x20 => (TextureFamily.Block16, TextureCodec.Bc5),
            0x21 => (TextureFamily.Block16, TextureCodec.Bc6H),
            0x23 => (TextureFamily.Block16, TextureCodec.Bc7),
            _ => (TextureFamily.Unknown, TextureCodec.Unknown),
        };

        return new TextureFormat(key, family, codec);
    }

    public static int UnitBytes(TextureFamily family) => family switch
    {
        TextureFamily.Block8 or TextureFamily.Linear8 => 8,
        TextureFamily.Block16 or TextureFamily.Linear16 => 16,
        TextureFamily.Linear2 => 2,
        TextureFamily.Linear4 => 4,
        _ => 0,
    };

    public static bool IsBlock(TextureFamily family) =>
        family is TextureFamily.Block8 or TextureFamily.Block16;

    public static long MipBytes(TextureFamily family, int width, int height)
    {
        int unit = UnitBytes(family);
        return IsBlock(family)
            ? (long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * unit
            : (long)width * height * unit;
    }
}
