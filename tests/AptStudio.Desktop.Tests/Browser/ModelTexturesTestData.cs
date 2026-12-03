// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Materials;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skins;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;
using K4os.Compression.LZ4;

namespace AptStudio.Desktop.Tests.Browser;

internal sealed class ModelTexturesFixture : IDisposable
{
    private static readonly byte[] Bc1Red = [0x00, 0xF8, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    private static readonly byte[] Bc1Green = [0xE0, 0x07, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    private static readonly byte[] Bc1Blue = [0x1F, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    private readonly Dictionary<string, long> _ends = new(StringComparer.OrdinalIgnoreCase);

    public ModelTexturesFixture()
    {
        Directory = Path.Combine(
            Path.GetTempPath(), $"aptstudio-modeltextures-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(Directory);
    }

    public string Directory { get; }

    public List<AssetEntry> Entries { get; } = new();

    public List<MaterialEntry> Materials { get; } = new();

    public string ArchivePath(string name) => Path.Combine(Directory, name);

    public AssetEntry AddBitmap(
        string archive,
        ulong hash,
        int width,
        int height,
        int mips,
        byte[]? chain = null,
        ushort key = 0x001B)
    {
        chain ??= Chain(width, height, mips, Bc1Red);
        byte[] obj = BitmapObject(
            hash,
            chain,
            width,
            height,
            mips,
            key,
            BitmapStorage.Raw,
            (uint)chain.Length + 4,
            (uint)chain.Length,
            0);
        return AddObject(archive, hash, obj, (uint)chain.Length + 4);
    }

    public AssetEntry AddCompressedBitmap(
        string archive,
        ulong hash,
        int width,
        int height,
        int mips,
        byte[] chain,
        ushort key = 0x001D)
    {
        byte[] body = new byte[chain.Length + 4];
        chain.CopyTo(body, 0);
        byte[] block = new byte[LZ4Codec.MaximumOutputSize(body.Length)];
        int written = LZ4Codec.Encode(body, block);
        uint compressed = (uint)(written + 8);
        byte[] payload = new byte[compressed];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), compressed);
        block.AsSpan(0, written).CopyTo(payload.AsSpan(8));
        byte[] obj = BitmapObject(
            hash,
            payload,
            width,
            height,
            mips,
            key,
            BitmapStorage.Lz4,
            (uint)body.Length,
            (uint)chain.Length,
            compressed);
        return AddObject(archive, hash, obj, (uint)body.Length);
    }

    public AssetEntry AddCompressedBitmapBlock(
        string archive,
        ulong hash,
        int width,
        int height,
        int mips,
        byte[] chain,
        byte[] block,
        ushort key = 0x001D)
    {
        byte[] body = new byte[chain.Length + 4];
        chain.CopyTo(body, 0);
        uint compressed = (uint)(block.Length + 8);
        byte[] payload = new byte[compressed];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), compressed);
        block.CopyTo(payload, 8);
        byte[] obj = BitmapObject(
            hash,
            payload,
            width,
            height,
            mips,
            key,
            BitmapStorage.Lz4,
            (uint)body.Length,
            (uint)chain.Length,
            compressed);
        return AddObject(archive, hash, obj, (uint)body.Length);
    }

    // Independent LZ4 block writer for tests. It emits the manual block format
    // from the LZ4 specification rather than calling the production encoder.
    public static byte[] LiteralLz4Block(ReadOnlySpan<byte> body)
    {
        List<byte> block = new(body.Length + 8);
        int token = Math.Min(body.Length, 15);
        block.Add((byte)(token << 4));
        if (token == 15)
        {
            WriteLength(block, body.Length - 15);
        }

        foreach (byte value in body)
        {
            block.Add(value);
        }

        return [.. block];
    }

    public static byte[] MatchLz4Block(
        ReadOnlySpan<byte> literals,
        int offset,
        int matchLength,
        ReadOnlySpan<byte> tail)
    {
        ArgumentOutOfRangeException.ThrowIfZero(literals.Length, nameof(literals));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(offset, nameof(offset));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            offset, ushort.MaxValue, nameof(offset));
        if (offset > literals.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(offset), offset, $"offset exceeds {literals.Length} literals.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(matchLength, 4, nameof(matchLength));
        ArgumentOutOfRangeException.ThrowIfZero(tail.Length, nameof(tail));
        List<byte> block = new(literals.Length + tail.Length + 8);
        int literalToken = Math.Min(literals.Length, 15);
        int matchToken = Math.Min(matchLength - 4, 15);
        block.Add((byte)((literalToken << 4) | matchToken));
        if (literalToken == 15)
        {
            WriteLength(block, literals.Length - 15);
        }

        foreach (byte value in literals)
        {
            block.Add(value);
        }

        block.Add((byte)offset);
        block.Add((byte)(offset >> 8));
        if (matchToken == 15)
        {
            WriteLength(block, matchLength - 4 - 15);
        }

        int tailToken = Math.Min(tail.Length, 15);
        block.Add((byte)(tailToken << 4));
        if (tailToken == 15)
        {
            WriteLength(block, tail.Length - 15);
        }

        foreach (byte value in tail)
        {
            block.Add(value);
        }

        return [.. block];
    }

    private static void WriteLength(List<byte> block, int value)
    {
        while (value >= 255)
        {
            block.Add(255);
            value -= 255;
        }

        block.Add((byte)value);
    }

    public void CorruptCompressedPayload(AssetEntry entry, int byteCount = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteCount);
        long at = entry.Row.BodyOffset + BitmapHead.HeaderSize + 8;
        using FileStream stream = new(
            entry.BodyArchivePath, FileMode.Open, FileAccess.Write, FileShare.Read);
        stream.Seek(at, SeekOrigin.Begin);
        stream.Write(new byte[byteCount]);
    }

    public void TruncateCompressedPayload(AssetEntry entry, int keepBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(keepBytes);
        long at = entry.Row.BodyOffset + BitmapHead.HeaderSize + 8 + keepBytes;
        using FileStream stream = new(
            entry.BodyArchivePath, FileMode.Open, FileAccess.Write, FileShare.Read);
        stream.SetLength(at);
    }

    public void AddBitmapAlias(AssetEntry source, bool staleHead = false)
    {
        Entries.Add(new AssetEntry(
            source.ArchivePath,
            source.BodyArchivePath,
            source.IsExternal,
            source.Row,
            staleHead ? null : source.Bitmap,
            staleHead ? "duplicate alias probe failed" : null));
    }

    public MaterialEntry AddMaterial(
        string archive,
        ulong name,
        ulong signature,
        ulong? slotZero,
        int slot = 0,
        ulong? link = null)
    {
        byte[] body = MaterialBody(slotZero, slot);
        byte[] obj = MaterialObject(name, link ?? name, signature, body);
        string path = ArchivePath(archive);
        long at = Append(path, obj);
        MaterialHit hit = new(
            at, name, link ?? name, MaterialHead.MaterialClass, (uint)obj.Length);
        MaterialEntry entry = new(path, hit);
        Materials.Add(entry);
        return entry;
    }

    public ModelTextures Build() =>
        new(
            new AssetCatalog(
                Array.Empty<AssetArchive>(),
                Entries,
                Array.Empty<CatalogFailure>(),
                Array.Empty<AssetClassCount>(),
                0),
            new MaterialCatalog(
                Materials,
                Array.Empty<MaterialArchive>(),
                Array.Empty<CatalogFailure>(),
                0,
                0));

    public ModelSurfaceContext Direct(
        string meshArchive,
        ulong meshHash,
        IReadOnlyList<ulong> names,
        int drawCount) =>
        Surface(
            ArchivePath(meshArchive),
            ArchivePath(meshArchive),
            0,
            meshHash,
            names,
            drawCount,
            null,
            null);

    public ModelSurfaceContext Skinned(
        string meshArchive,
        ulong meshHash,
        IReadOnlyList<ulong> names,
        int drawCount,
        ModelSkinContext skin,
        int? partIndex = null,
        string? meshBodyArchive = null,
        long meshBodyOffset = 0) =>
        Surface(
            ArchivePath(meshArchive),
            meshBodyArchive ?? ArchivePath(meshArchive),
            meshBodyOffset,
            meshHash,
            names,
            drawCount,
            partIndex ?? skin.PartIndex,
            skin);

    public ModelSkinContext Skin(
        string archive,
        ulong skinHash,
        int part,
        ulong meshHash,
        string meshOccurrenceArchive,
        params ulong[] packets) =>
        new(
            ArchivePath(archive),
            new DpcEntry(skinHash, SkinHead.SkinClass, 0, 0, 1, 0, 0, 0, 0),
            part,
            meshHash,
            ArchivePath(meshOccurrenceArchive),
            ArchivePath(meshOccurrenceArchive),
            0,
            packets);

    public static byte[] Chain(int width, int height, int mips, byte[] block)
    {
        int size = 0;
        for (int mip = 0; mip < mips; mip++)
        {
            size += ((Math.Max(1, width >> mip) + 3) / 4)
                * ((Math.Max(1, height >> mip) + 3) / 4) * 8;
        }

        byte[] chain = new byte[size];
        for (int at = 0; at < chain.Length; at += 8)
        {
            block.CopyTo(chain, at);
        }

        return chain;
    }

    public static byte[] Red(int width, int height, int mips) =>
        Chain(width, height, mips, Bc1Red);

    public static byte[] Green(int width, int height, int mips) =>
        Chain(width, height, mips, Bc1Green);

    public static byte[] Blue(int width, int height, int mips) =>
        Chain(width, height, mips, Bc1Blue);

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static ModelSurfaceContext Surface(
        string meshOccurrenceArchive,
        string meshBodyArchive,
        long meshBodyOffset,
        ulong meshHash,
        IReadOnlyList<ulong> names,
        int drawCount,
        int? partIndex,
        ModelSkinContext? skin)
    {
        MeshDraw[] draws = new MeshDraw[drawCount];
        for (int draw = 0; draw < drawCount; draw++)
        {
            draws[draw] = new MeshDraw(draw * 3, 3);
        }

        MeshSurface surface = new(
            new MeshGeometry([], [], Vector3.Zero, Vector3.Zero),
            [],
            draws,
            names);
        DpcEntry row = new(
            meshHash,
            MeshHead.ClassHash,
            0,
            (uint)(meshBodyOffset / 32),
            1,
            0,
            0,
            0,
            0);
        return new ModelSurfaceContext(
            meshOccurrenceArchive,
            meshBodyArchive,
            meshBodyOffset,
            row,
            surface,
            partIndex,
            skin);
    }

    private AssetEntry AddObject(
        string archive,
        ulong hash,
        byte[] obj,
        uint decompressedSize)
    {
        string path = ArchivePath(archive);
        long at = Append(path, obj);
        BitmapHead head = BitmapHead.Parse(obj.AsSpan(0, BitmapHead.HeaderSize), "test");
        DpcEntry row = new(
            hash,
            BitmapHead.ClassHash,
            hash,
            (uint)(at / 32),
            (uint)obj.Length,
            0,
            decompressedSize,
            0,
            0);
        AssetEntry entry = new(path, path, false, row, head, null);
        Entries.Add(entry);
        return entry;
    }

    private long Append(string path, byte[] data)
    {
        long at = (_ends.TryGetValue(path, out long end) ? end + 31 : 0) & ~31L;
        using FileStream stream = new(
            path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        if (stream.Length < at)
        {
            stream.SetLength(at);
        }

        stream.Seek(at, SeekOrigin.Begin);
        stream.Write(data);
        _ends[path] = at + data.Length;
        return at;
    }

    private static byte[] BitmapObject(
        ulong hash,
        byte[] payload,
        int width,
        int height,
        int mips,
        ushort key,
        BitmapStorage storage,
        uint bodySize,
        uint storedSize,
        uint compressedSize)
    {
        int trailing = storage == BitmapStorage.Raw ? 4 : 0;
        byte[] obj = new byte[BitmapHead.HeaderSize + payload.Length + trailing];
        BinaryPrimitives.WriteUInt64LittleEndian(obj, BitmapHead.ClassHash);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(0x08), hash);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(0x10), hash);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x24), BitmapHead.LinkHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x28), bodySize);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x2C), compressedSize);
        BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(0x30), 6);
        obj[0x32] = (byte)storage;
        obj[0x3F] = (byte)BitmapKind.Flat;
        obj[0x41] = (byte)(width & 0xFF);
        BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(0x42), (ushort)(width >> 8));
        obj[0x45] = (byte)(height & 0xFF);
        BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(0x46), (ushort)(height >> 8));
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x4C), 1u << 8);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x51), storedSize);
        obj[0x61] = (byte)(mips - 1);
        BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(0x64), key);
        payload.CopyTo(obj, BitmapHead.HeaderSize);
        return obj;
    }

    private static byte[] MaterialBody(ulong? slotZero, int slot)
    {
        byte[] body = new byte[0x380];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x130), 5);
        const string code = "CODE_DIFFUSE";
        int codeLength = code.Length + 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x18C), (uint)codeLength);
        System.Text.Encoding.ASCII.GetBytes(code).CopyTo(body, 0x190);
        int table = 0x190 + codeLength;
        if (slotZero is { } hash)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(table), 1UL << slot);
            BinaryPrimitives.WriteUInt64LittleEndian(
                body.AsSpan(table + 12 + slot * 8), hash);
        }

        return body;
    }

    private static byte[] MaterialObject(
        ulong name,
        ulong link,
        ulong signature,
        byte[] body)
    {
        const int info = 12;
        const int pad = 9;
        uint bodySize = info + pad + (uint)body.Length;
        byte[] obj = new byte[0x33 + bodySize];
        BinaryPrimitives.WriteUInt64LittleEndian(obj, MaterialHead.MaterialClass);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(0x08), name);
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(0x10), link);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x20), bodySize);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x24), info);
        BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(0x28), (uint)body.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(0x30), pad);
        obj[0x32] = (byte)MaterialStorage.Raw;
        BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(0x33), signature);
        body.CopyTo(obj, 0x33 + info + pad);
        return obj;
    }
}
