// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;
using AptStudio.Core.Materials;
using K4os.Compression.LZ4;

namespace AptStudio.Core.Tests.Materials;

internal static class MaterialTestData
{
    public const ulong Name = 0x1234;
    public const ulong Link = 0x5678;
    public const string Code = "CODE_DIFFUSE";

    public static byte[] Body(params (int Slot, ulong Hash)[] slots) =>
        Body(Encoding.ASCII.GetBytes(Code + "\0"), slots);

    public static byte[] Body(byte[] codeBytes, params (int Slot, ulong Hash)[] slots)
    {
        ArgumentNullException.ThrowIfNull(codeBytes);
        if (codeBytes.Length is < 1 or > 256 || codeBytes[^1] != 0)
        {
            throw new ArgumentException(
                "material code must be 1 to 256 bytes and end with NUL.",
                nameof(codeBytes));
        }

        byte[] body = new byte[0x380];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x130), 5);
        int codeLength = codeBytes.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x18C), (uint)codeLength);
        codeBytes.CopyTo(body, 0x190);
        int table = 0x190 + codeLength;
        ulong mask = 0;
        foreach ((int slot, ulong hash) in slots)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(table + 12 + slot * 8), hash);
            mask |= 1UL << slot;
        }

        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(table), mask);
        return body;
    }

    public static byte[] Object(
        byte[] body,
        bool lz4 = false,
        ulong name = Name,
        ulong classHash = MaterialHead.MaterialClass,
        int info = 12,
        ulong signature = 0)
    {
        const int pad = 9;
        byte[] payload;
        uint unpacked = (uint)body.Length;
        uint stored = 0;
        if (lz4)
        {
            byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
            int written = LZ4Codec.Encode(body, block);
            stored = (uint)(written + 8);
            payload = new byte[stored];
            BinaryPrimitives.WriteUInt32LittleEndian(payload, unpacked);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), stored);
            block.AsSpan(0, written).CopyTo(payload.AsSpan(8));
        }
        else
        {
            payload = body;
        }

        uint bodySize = (uint)(info + pad + payload.Length);
        byte[] result = new byte[0x33 + bodySize];
        BinaryPrimitives.WriteUInt64LittleEndian(result, classHash);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(8), name);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(0x10), Link);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(0x18), ulong.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(0x20), bodySize);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(0x24), (uint)info);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(0x28), unpacked);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(0x2C), stored);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(0x30), pad);
        result[0x32] = lz4 ? (byte)2 : (byte)0;
        if (info >= 8)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(0x33), signature);
        }

        payload.CopyTo(result, 0x33 + info + pad);
        return result;
    }

    public static byte[] MinimalHeader(
        ulong name = Name,
        ulong link = Link,
        ulong classHash = MaterialHead.MaterialClass)
    {
        byte[] header = new byte[MaterialHead.HeaderSize];
        BinaryPrimitives.WriteUInt64LittleEndian(header, classHash);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), name);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(0x10), link);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x20), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x24), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x28), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x2C), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x30), 0);
        header[0x32] = 0;
        return header;
    }

    public static byte[] RepeatedHeaders(
        int count, ulong classHash = MaterialHead.MaterialClass)
    {
        const int prefix = 0x200;
        byte[] header = MinimalHeader(classHash: classHash);
        byte[] file = new byte[prefix + count * header.Length];
        for (int index = 0; index < count; index++)
        {
            header.CopyTo(file, prefix + index * header.Length);
        }

        return file;
    }

    public static string TempFile(byte[] bytes)
    {
        string path = Path.Combine(Path.GetTempPath(), $"aptstudio-material-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
