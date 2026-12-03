// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;
using AptStudio.Core.Audio;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Audio;

public sealed class AudioCatalogTests
{
    [Fact]
    public void SkipsPreviewsAndPluginsAndKeepsEntries()
    {
        string root = Directory.CreateTempSubdirectory("aptstudio-audio-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(root, "Resonance.exe"), []);
            Directory.CreateDirectory(Path.Combine(root, "DATAS"));
            Directory.CreateDirectory(Path.Combine(root, "FONT"));
            Directory.CreateDirectory(Path.Combine(root, "LEVELS"));
            string soundbanks = Directory.CreateDirectory(Path.Combine(root, "SOUNDBANKS")).FullName;

            WritePack(Path.Combine(soundbanks, "VO_MEDIA.PC.PCK"), BuildWem(48000, 1, "line"), "sfx");
            WritePack(
                Path.Combine(soundbanks, "MUS_STRUCTURE.PC.PCK"), BuildWem(44100, 2, "track"), "sfx");
            WritePack(Path.Combine(soundbanks, "SHARED_MEDIA.PC.PCK"), new byte[64], "sfx");
            File.WriteAllBytes(Path.Combine(soundbanks, "BROKEN.PC.PCK"), [1, 2, 3, 4]);

            Assert.True(GameProfile.TryDetect(root, out GameProfile? profile, out string? error), error);
            AudioCatalog catalog = AudioCatalog.Load(profile!);

            AudioEntry entry = Assert.Single(catalog.Entries);
            Assert.Equal("VO_MEDIA.PC.PCK", entry.PackName);
            Assert.Equal("line", entry.Name);
            Assert.Equal(1, catalog.Previews);
            Assert.Equal(1, catalog.Plugins);
            Assert.Single(catalog.Failures);
            Assert.Equal(4, catalog.Packs);
            Assert.Single(catalog.Archives);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void KeepsHealthyMediaWhenOneWemIsMalformed()
    {
        string root = CreateGameRoot();
        try
        {
            string soundbanks = Directory.CreateDirectory(Path.Combine(root, "SOUNDBANKS")).FullName;
            WritePack(
                Path.Combine(soundbanks, "VO_MEDIA.PC.PCK"),
                [
                    BuildWem(48000, 1, "first"),
                    new byte[8],
                    BuildWem(48000, 1, "third"),
                ],
                "sfx");

            Assert.True(GameProfile.TryDetect(root, out GameProfile? profile, out string? error), error);
            AudioCatalog catalog = AudioCatalog.Load(profile!);

            Assert.Equal(2, catalog.Entries.Count);
            Assert.Equal("first", catalog.Entries[0].Name);
            Assert.Equal("third", catalog.Entries[1].Name);
            CatalogFailure failure = Assert.Single(catalog.Failures);
            Assert.Equal(Path.Combine(soundbanks, "VO_MEDIA.PC.PCK"), failure.Path);
            Assert.Contains("1 media item could not be read", failure.Message);
            Assert.Contains("0x00001235", failure.Message);
            AudioArchive archive = Assert.Single(catalog.Archives);
            Assert.Equal(2, archive.Media);
            Assert.Equal(0, catalog.Plugins);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void KeepsHealthyPacksWhenAnotherPackIsStructural()
    {
        string root = CreateGameRoot();
        try
        {
            string soundbanks = Directory.CreateDirectory(Path.Combine(root, "SOUNDBANKS")).FullName;
            WritePack(
                Path.Combine(soundbanks, "VO_MEDIA.PC.PCK"),
                BuildWem(48000, 1, "line"),
                "sfx");
            string broken = Path.Combine(soundbanks, "BROKEN.PC.PCK");
            File.WriteAllBytes(broken, [1, 2, 3, 4]);

            Assert.True(GameProfile.TryDetect(root, out GameProfile? profile, out string? error), error);
            AudioCatalog catalog = AudioCatalog.Load(profile!);

            Assert.Single(catalog.Entries);
            CatalogFailure failure = Assert.Single(catalog.Failures);
            Assert.Equal(broken, failure.Path);
            Assert.Equal(2, catalog.Packs);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void KeepsHealthyPacksWhenAnotherPackHasDuplicateLanguages()
    {
        string root = CreateGameRoot();
        try
        {
            string soundbanks = Directory.CreateDirectory(Path.Combine(root, "SOUNDBANKS")).FullName;
            WritePack(
                Path.Combine(soundbanks, "VO_MEDIA.PC.PCK"),
                BuildWem(48000, 1, "line"),
                "sfx");
            WriteDuplicateLanguagePack(Path.Combine(soundbanks, "DUPLICATE.PC.PCK"));

            Assert.True(GameProfile.TryDetect(root, out GameProfile? profile, out string? error), error);
            AudioCatalog catalog = AudioCatalog.Load(profile!);

            Assert.Single(catalog.Entries);
            CatalogFailure failure = Assert.Single(catalog.Failures);
            Assert.Contains("duplicate language id", failure.Message);
            Assert.Equal(2, catalog.Packs);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MissingSoundbanksIsNamed()
    {
        string root = Directory.CreateTempSubdirectory("aptstudio-audio-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(root, "Resonance.exe"), []);
            Directory.CreateDirectory(Path.Combine(root, "DATAS"));
            Directory.CreateDirectory(Path.Combine(root, "FONT"));
            Directory.CreateDirectory(Path.Combine(root, "LEVELS"));
            Assert.True(GameProfile.TryDetect(root, out GameProfile? profile, out _));

            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioCatalog.Load(profile!));
            Assert.Contains("SOUNDBANKS", error.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ScansIdenticalExtentOnceAndListsEveryRow()
    {
        string root = CreateGameRoot();
        try
        {
            string soundbanks = Directory.CreateDirectory(Path.Combine(root, "SOUNDBANKS")).FullName;
            string path = Path.Combine(soundbanks, "VO_MEDIA.PC.PCK");
            byte[] wem = BuildWem(48_000, 1, "dup");
            const uint extentOffset = 256;
            const uint extentSize = 600;
            WriteSoundPack(
                path,
                [(extentOffset, extentSize), (extentOffset, extentSize)],
                1_024,
                stream =>
                {
                    stream.Position = extentOffset;
                    stream.Write(wem);
                });

            Assert.True(GameProfile.TryDetect(root, out GameProfile? profile, out string? error), error);
            AudioCatalog catalog = AudioCatalog.Load(profile!);

            Assert.Equal(2, catalog.Entries.Count);
            Assert.All(catalog.Entries, entry => Assert.Equal("dup", entry.Name));
            AudioArchive archive = Assert.Single(catalog.Archives);
            Assert.Equal(2, archive.Media);
            Assert.Empty(catalog.Failures);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void StopsAtPackScanBudgetAndKeepsEarlierEntries()
    {
        string root = CreateGameRoot();
        try
        {
            string soundbanks = Directory.CreateDirectory(Path.Combine(root, "SOUNDBANKS")).FullName;
            string path = Path.Combine(soundbanks, "VO_MEDIA.PC.PCK");
            byte[] wem = BuildWem(48_000, 1, "kept");
            WriteSoundPack(
                path,
                [(256u, 600u), (300u, 600u)],
                1_024,
                stream =>
                {
                    stream.Position = 256;
                    stream.Write(wem);
                });

            Assert.True(GameProfile.TryDetect(root, out GameProfile? profile, out string? error), error);
            AudioCatalog catalog = AudioCatalog.Load(profile!);

            AudioEntry entry = Assert.Single(catalog.Entries);
            Assert.Equal("kept", entry.Name);
            CatalogFailure failure = Assert.Single(catalog.Failures);
            Assert.Equal(path, failure.Path);
            Assert.Contains("VO_MEDIA.PC.PCK", failure.Message);
            Assert.Contains("after 600 of 1024 bytes", failure.Message);
            Assert.Contains("uninspected media rows: 1", failure.Message);
            AudioArchive archive = Assert.Single(catalog.Archives);
            Assert.Equal(1, archive.Media);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateGameRoot()
    {
        string root = Directory.CreateTempSubdirectory("aptstudio-audio-").FullName;
        File.WriteAllBytes(Path.Combine(root, "Resonance.exe"), []);
        Directory.CreateDirectory(Path.Combine(root, "DATAS"));
        Directory.CreateDirectory(Path.Combine(root, "FONT"));
        Directory.CreateDirectory(Path.Combine(root, "LEVELS"));
        return root;
    }

    private static void WriteDuplicateLanguagePack(string path)
    {
        byte[] first = Encoding.Unicode.GetBytes("sfx\0");
        byte[] second = Encoding.Unicode.GetBytes("vo\0");
        uint rowsStart = 4 + 2 * 8;
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        writer.Write(0x4B504B41u);
        writer.Write(96u);
        writer.Write(1u);
        writer.Write(rowsStart + (uint)(first.Length + second.Length));
        writer.Write(4u);
        writer.Write(4u);
        writer.Write(0u);

        writer.Write(2);
        writer.Write(rowsStart);
        writer.Write(1u);
        writer.Write(rowsStart + (uint)first.Length);
        writer.Write(1u);
        writer.Write(first);
        writer.Write(second);

        writer.Write(0);
        writer.Write(0);
        while (stream.Length < 128)
        {
            writer.Write((byte)0);
        }

        writer.Flush();
        File.WriteAllBytes(path, stream.ToArray());
    }

    private static void WriteSoundPack(
        string path,
        IReadOnlyList<(uint Offset, uint Size)> rows,
        long fileLength,
        Action<FileStream> writeBodies)
    {
        uint soundSize = (uint)(4 + rows.Count * 20);
        uint headerSize = (uint)(AudioPack.HeaderSize + 4 + 4 + soundSize);
        using (FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Span<byte> header = stackalloc byte[AudioPack.HeaderSize];
            BinaryPrimitives.WriteUInt32LittleEndian(header, 0x4B504B41u);
            BinaryPrimitives.WriteUInt32LittleEndian(header[4..], headerSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 1u);
            BinaryPrimitives.WriteUInt32LittleEndian(header[12..], 4u);
            BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 4u);
            BinaryPrimitives.WriteUInt32LittleEndian(header[20..], soundSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header[24..], 0u);
            stream.Write(header);
            WriteU32(stream, 0u);
            WriteU32(stream, 0u);
            WriteU32(stream, (uint)rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                WriteU32(stream, 0x1234u + (uint)i);
                WriteU32(stream, 1u);
                WriteU32(stream, rows[i].Size);
                WriteU32(stream, rows[i].Offset);
                WriteU32(stream, 1u);
            }

            writeBodies(stream);
            stream.SetLength(fileLength);
        }
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WritePack(string path, byte[] wem, string language) =>
        WritePack(path, [wem], language);

    private static void WritePack(string path, IReadOnlyList<byte[]> wems, string language)
    {
        byte[] languageBytes = Encoding.Unicode.GetBytes(language + "\0");
        uint languageSize = (uint)(4 + 8 + languageBytes.Length);
        uint soundSize = (uint)(4 + wems.Count * 20);
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        writer.Write(0x4B504B41u);
        writer.Write((uint)(AudioPack.HeaderSize + languageSize + 4 + soundSize));
        writer.Write(1u);
        writer.Write(languageSize);
        writer.Write(4u);
        writer.Write(soundSize);
        writer.Write(0u);

        writer.Write(1);
        writer.Write(12u);
        writer.Write(1u);
        writer.Write(languageBytes);

        writer.Write(0);

        writer.Write(wems.Count);
        uint bodyOffset = 256;
        for (int i = 0; i < wems.Count; i++)
        {
            writer.Write(0x1234u + (uint)i);
            writer.Write(1u);
            writer.Write((uint)wems[i].Length);
            writer.Write(bodyOffset);
            writer.Write(1u);
            bodyOffset += (uint)wems[i].Length;
        }

        while (stream.Length < 256)
        {
            writer.Write((byte)0);
        }

        foreach (byte[] wem in wems)
        {
            writer.Write(wem);
        }

        writer.Flush();
        File.WriteAllBytes(path, stream.ToArray());
    }

    private static byte[] BuildWem(uint rate, ushort channels, string cue)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        writer.Write("RIFF"u8);
        writer.Write(0u);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(66u);
        writer.Write((ushort)0xFFFF);
        writer.Write(channels);
        writer.Write(rate);
        writer.Write(rate * channels * 2);
        writer.Write((ushort)(channels * 2));
        writer.Write((ushort)16);
        writer.Write((ushort)48);
        byte[] extra = new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(6), rate);
        writer.Write(extra);

        byte[] text = Encoding.UTF8.GetBytes(cue);
        writer.Write("LIST"u8);
        writer.Write((uint)(4 + 8 + 4 + text.Length + 1 + ((text.Length + 1) & 1)));
        writer.Write("adtl"u8);
        writer.Write("labl"u8);
        writer.Write((uint)(4 + text.Length + 1));
        writer.Write(0u);
        writer.Write(text);
        writer.Write((byte)0);
        if ((text.Length + 1) % 2 != 0)
        {
            writer.Write((byte)0);
        }

        writer.Write("data"u8);
        writer.Write(16u);
        writer.Write(new byte[16]);
        writer.Flush();
        byte[] bytes = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)bytes.Length - 8);
        return bytes;
    }
}
