// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;
using AptStudio.Core.Audio;

namespace AptStudio.Core.Tests.Audio;

public sealed class AudioPackTests
{
    [Fact]
    public void ReadsLanguagesBanksAndMedia()
    {
        string path = WritePack();
        try
        {
            AudioPack pack = AudioPack.Read(path);
            Assert.Equal(1u, pack.Version);
            AudioLanguage language = Assert.Single(pack.Languages);
            Assert.Equal(1u, language.Id);
            Assert.Equal("sfx", language.Name);
            AudioBankRef bank = Assert.Single(pack.Banks);
            Assert.Equal(0xABCDu, bank.Id);
            Assert.Equal(128, bank.Offset);
            Assert.Equal(90u, bank.Size);

            Assert.Equal(2, pack.Media.Count);
            AudioMediaRef sound = pack.Media[0];
            Assert.Equal(0u, sound.BankId);
            Assert.Equal(0x1234u, sound.Id);
            Assert.Equal(256, sound.Offset);
            Assert.Equal(64u, sound.Size);
            AudioMediaRef embedded = pack.Media[1];
            Assert.Equal(0xABCDu, embedded.BankId);
            Assert.Equal(0x5678u, embedded.Id);
            Assert.Equal(168, embedded.Offset);
            Assert.Equal(50u, embedded.Size);
            Assert.Equal(1u, embedded.LanguageId);
            Assert.Equal("sfx", pack.LanguageName(1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsOtherMagic()
    {
        string path = WritePack();
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            bytes[0] = (byte)'X';
            File.WriteAllBytes(path, bytes);
            InvalidDataException error = Assert.Throws<InvalidDataException>(() => AudioPack.Read(path));
            Assert.Contains("not an AKPK pack", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsUnknownVersion()
    {
        string path = WritePack();
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 2u);
            File.WriteAllBytes(path, bytes);
            InvalidDataException error = Assert.Throws<InvalidDataException>(() => AudioPack.Read(path));
            Assert.Contains("version 2", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsSectionPastFile()
    {
        string path = WritePack();
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x14), 10_000);
            File.WriteAllBytes(path, bytes);
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("header sizes exceed the file", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(uint.MaxValue)]
    [InlineData(uint.MaxValue - 1)]
    public void RejectsWrappedLanguageStringOffsets(uint offset)
    {
        string path = WriteTemporary(BuildLanguagePack([(1u, "sfx")], [offset]));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("outside the table", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsLanguageStringOffsetAtEndOfTable()
    {
        // 4-byte count + 8-byte row + 8-byte "sfx\0" is 20 bytes.
        string path = WriteTemporary(BuildLanguagePack([(1u, "sfx")], [20u]));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("outside the table", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsOddLanguageStringOffset()
    {
        string path = WriteTemporary(BuildLanguagePack([(1u, "sfx")], [13u]));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("not aligned", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsUnterminatedLanguageName()
    {
        string path = WriteTemporary(BuildLanguagePack([(1u, "sfx")], terminate: false));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("not NUL-terminated", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("sfx", "sfx")]
    [InlineData("sfx", "vo")]
    public void RejectsDuplicateLanguageIds(string firstName, string secondName)
    {
        string path = WriteTemporary(BuildLanguagePack(
            [(1u, firstName), (1u, secondName)]));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("duplicate language id", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsLanguageNameAtNameBound()
    {
        string name = new('a', 2_047);
        string path = WriteTemporary(BuildLanguagePack([(1u, name)]));
        try
        {
            AudioPack pack = AudioPack.Read(path);
            AudioLanguage language = Assert.Single(pack.Languages);
            Assert.Equal(name, language.Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsLanguageNameWithoutTerminatorAtNameBound()
    {
        string name = new('a', 2_048);
        string path = WriteTemporary(BuildLanguagePack([(1u, name)], terminate: false));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("name bound", error.Message);
            Assert.Contains("4096", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsSoundRowExtentWrapNearLongMax()
    {
        string path = WriteTemporary(
            BuildSingleSoundPack(0x80000000u, uint.MaxValue, uint.MaxValue));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("media 0x00001234", error.Message);
            Assert.Contains("outside the file", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsSoundRowSectorProductOverflow()
    {
        string path = WriteTemporary(
            BuildSingleSoundPack(uint.MaxValue, 1u, uint.MaxValue));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("wrapped sector offset", error.Message);
            Assert.DoesNotContain("outside the file", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(1u, 0u, 0u)]
    [InlineData(1u, 1u, 256u)]
    public void RejectsSoundRowsOutsideFile(uint blockSize, uint size, uint sectors)
    {
        string path = WriteTemporary(BuildSingleSoundPack(blockSize, size, sectors));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("outside the file", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsBankExtentWrapNearLongMax()
    {
        string path = WriteTemporary(
            BuildBankPack(0x80000000u, uint.MaxValue, uint.MaxValue));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("bank 0x0000ABCD", error.Message);
            Assert.Contains("outside the file", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsBankSectorProductOverflow()
    {
        string path = WriteTemporary(BuildBankPack(uint.MaxValue, 100u, uint.MaxValue));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("wrapped sector offset", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsBankMediaAtDataBoundary()
    {
        byte[] bank = BuildBankBody(relative: 40, mediaSize: 10, dataSize: 50);
        string path = WriteTemporary(
            BuildBankPack(1u, (uint)bank.Length, 128u, bank));
        try
        {
            AudioPack pack = AudioPack.Read(path);
            AudioMediaRef media = Assert.Single(pack.Media);
            Assert.Equal(0xABCDu, media.Id);
            Assert.Equal(196, media.Offset);
            Assert.Equal(10u, media.Size);
            Assert.Equal(1u, media.LanguageId);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(41u, 10u)]
    [InlineData(50u, 1u)]
    [InlineData(0u, 0u)]
    public void RejectsBankMediaOutsideData(uint relative, uint mediaSize)
    {
        byte[] bank = BuildBankBody(relative, mediaSize, dataSize: 50);
        string path = WriteTemporary(
            BuildBankPack(1u, (uint)bank.Length, 128u, bank));
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("lies outside DATA", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(24u, 0u, 0u, 0u)]
    [InlineData(28u, 0u, 0u, 0u)]
    [InlineData(36u, 4u, 4u, 4u)]
    [InlineData(40u, 4u, 4u, 4u)]
    public void ReadsPackWhenHeaderFieldCoversSections(
        uint headerSize,
        uint languageSize,
        uint bankSize,
        uint soundSize)
    {
        // The measured corpus writes sectionsEnd - 4; 28 is the synthetic exact
        // end of an empty pack, whose minimum header is 24.
        string path = WritePackFile(128, headerSize, languageSize, bankSize, soundSize, stream =>
        {
            if (languageSize >= 4)
            {
                WriteU32(stream, 0);
            }

            if (bankSize >= 4)
            {
                WriteU32(stream, 0);
            }

            if (soundSize >= 4)
            {
                WriteU32(stream, 0);
            }
        });
        try
        {
            AudioPack pack = AudioPack.Read(path);
            Assert.Empty(pack.Languages);
            Assert.Empty(pack.Banks);
            Assert.Empty(pack.Media);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0u, "smaller than the fixed 24-byte header")]
    [InlineData(23u, "smaller than the fixed 24-byte header")]
    [InlineData(35u, "does not cover sections ending at 40")]
    public void RejectsHeaderSizeBelowCoverage(uint headerSize, string expected)
    {
        string path = WritePackFile(128, headerSize, 4, 4, 4, stream =>
        {
            WriteU32(stream, 0);
            WriteU32(stream, 0);
            WriteU32(stream, 0);
        });
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains(expected, error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsSparseSoundSectionWithoutWholeSectionAllocation()
    {
        const long soundSize = 64L * 1024 * 1024;
        const long sectionsEnd = AudioPack.HeaderSize + 4 + 4 + soundSize;
        const long fileLength = sectionsEnd + 64;
        string path = WritePackFile(fileLength, (uint)sectionsEnd, 4, 4, (uint)soundSize, stream =>
        {
            WriteU32(stream, 0);
            WriteU32(stream, 0);
            stream.Position = AudioPack.HeaderSize + 4 + 4;
            WriteU32(stream, 1);
            WriteMediaRow(stream, 0x1234u, 1u, 64u, (uint)sectionsEnd, 0u);
            stream.Position = sectionsEnd;
            stream.Write(new byte[64]);
        });
        try
        {
            string warmPath = WritePack();
            try
            {
                AudioPack.Read(warmPath);
            }
            finally
            {
                File.Delete(warmPath);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            AudioPack pack = AudioPack.Read(path);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            AudioMediaRef media = Assert.Single(pack.Media);
            Assert.Equal(0x1234u, media.Id);
            Assert.Equal(sectionsEnd, media.Offset);
            Assert.Equal(64u, media.Size);
            Assert.True(allocated < 1_048_576, $"AudioPack.Read allocated {allocated} bytes.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsDidxTableOverPackMediaBudget()
    {
        const long didxSize = 12_000_012;
        const long fileLength = 12_000_157;
        string path = WritePackFile(fileLength, 60, 4, 24, 4, stream =>
        {
            WriteU32(stream, 0);
            WriteU32(stream, 1);
            WriteBankRow(stream, 0xABCDu, 1u, (uint)(fileLength - 128), 128u, 0u);
            WriteU32(stream, 0);
            stream.Position = 128;
            WriteChunk(stream, "DIDX"u8, (uint)didxSize);
            stream.Position = 128 + 8 + didxSize;
            WriteChunk(stream, "DATA"u8, 1u);
            stream.WriteByte(0);
        });
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("DIDX", error.Message);
            Assert.Contains("1000001", error.Message);
            Assert.Contains("1000000", error.Message);
            Assert.Contains("budget", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsSoundAndDidxRowsOverPackMediaBudget()
    {
        const long didxSize = 12_000_000;
        const long fileLength = 12_000_273;
        string path = WritePackFile(fileLength, 80, 4, 24, 24, stream =>
        {
            WriteU32(stream, 0);
            WriteU32(stream, 1);
            WriteBankRow(stream, 0xABCDu, 1u, (uint)(fileLength - 256), 256u, 0u);
            WriteU32(stream, 1);
            WriteMediaRow(stream, 0x1111u, 1u, 1u, 128u, 0u);
            stream.Position = 128;
            stream.WriteByte(0);
            stream.Position = 256;
            WriteChunk(stream, "DIDX"u8, (uint)didxSize);
            stream.Position = 256 + 8 + didxSize;
            WriteChunk(stream, "DATA"u8, 1u);
            stream.WriteByte(0);
        });
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("DIDX", error.Message);
            Assert.Contains("1000000", error.Message);
            Assert.Contains("budget", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsBankWorkOverFileLength()
    {
        const long fileLength = 1_000;
        string path = WritePackFile(fileLength, 80, 4, 44, 4, stream =>
        {
            WriteU32(stream, 0);
            WriteU32(stream, 2);
            WriteBankRow(stream, 0xAAAAu, 1u, 500u, 0u, 1u);
            WriteBankRow(stream, 0xBBBBu, 1u, 501u, 499u, 1u);
            WriteU32(stream, 0);
            stream.Position = 0;
            WriteChunk(stream, "AKPK"u8, 80u);
            stream.Position = 499;
            WriteChunk(stream, "BKHD"u8, 4u);
        });
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("bank sizes total 1001 bytes", error.Message);
            Assert.Contains("1000-byte file", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsSecondBankOverRemainingPackMediaBudget()
    {
        const long fileLength = 12_000_174;
        string path = WritePackFile(fileLength, 80, 4, 44, 4, stream =>
        {
            WriteU32(stream, 0);
            WriteU32(stream, 2);
            WriteBankRow(stream, 0xAAAAu, 1u, 29u, 128u, 1u);
            WriteBankRow(stream, 0xBBBBu, 1u, 12_000_017u, 157u, 1u);
            WriteU32(stream, 0);
            stream.Position = 128;
            WriteChunk(stream, "DIDX"u8, 12u);
            WriteDidxRow(stream, 0x1000u, 0u, 1u);
            WriteChunk(stream, "DATA"u8, 1u);
            stream.WriteByte(1);
            stream.Position = 157;
            WriteChunk(stream, "DIDX"u8, 12_000_000u);
            stream.Position = 157 + 8 + 12_000_000;
            WriteChunk(stream, "DATA"u8, 1u);
            stream.WriteByte(1);
        });
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("DIDX", error.Message);
            Assert.Contains("1000000", error.Message);
            Assert.Contains("budget", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsSparseBankSectionWithoutWholeSectionAllocation()
    {
        const long bankSectionSize = 64L * 1024 * 1024;
        const long bankBodyOffset = AudioPack.HeaderSize + 4 + bankSectionSize + 4;
        const long fileLength = bankBodyOffset + 12;
        string path = WritePackFile(
            fileLength, (uint)bankBodyOffset, 4, (uint)bankSectionSize, 4, stream =>
            {
                WriteU32(stream, 0);
                stream.Position = AudioPack.HeaderSize + 4;
                WriteU32(stream, 1);
                WriteBankRow(stream, 0xABCDu, 1u, 12u, (uint)bankBodyOffset, 0u);
                stream.Position = AudioPack.HeaderSize + 4 + bankSectionSize;
                WriteU32(stream, 0);
                stream.Position = bankBodyOffset;
                WriteChunk(stream, "BKHD"u8, 4u);
                WriteU32(stream, 0);
            });
        try
        {
            string warmPath = WritePack();
            try
            {
                AudioPack.Read(warmPath);
            }
            finally
            {
                File.Delete(warmPath);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            AudioPack pack = AudioPack.Read(path);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            AudioBankRef bank = Assert.Single(pack.Banks);
            Assert.Equal(0xABCDu, bank.Id);
            Assert.Equal(bankBodyOffset, bank.Offset);
            Assert.Equal(12u, bank.Size);
            Assert.Empty(pack.Media);
            Assert.True(allocated < 1_048_576, $"AudioPack.Read allocated {allocated} bytes.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsSoundTableOverPackMediaBudget()
    {
        const long soundSize = 4 + 1_000_001L * 20;
        long sectionsEnd = AudioPack.HeaderSize + 4 + 4 + soundSize;
        string path = WritePackFile(
            sectionsEnd, (uint)sectionsEnd, 4, 4, (uint)soundSize, stream =>
            {
                WriteU32(stream, 0);
                WriteU32(stream, 0);
                WriteU32(stream, 1_000_001);
            });
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("sound table", error.Message);
            Assert.Contains("1000001", error.Message);
            Assert.Contains("budget", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsBankWorkAtFileLength()
    {
        const long fileLength = 1_000;
        string path = WritePackFile(fileLength, 80, 4, 44, 4, stream =>
        {
            WriteU32(stream, 0);
            WriteU32(stream, 2);
            WriteBankRow(stream, 0xAAAAu, 1u, 500u, 0u, 1u);
            WriteBankRow(stream, 0xBBBBu, 1u, 500u, 500u, 1u);
            WriteU32(stream, 0);
            stream.Position = 0;
            WriteChunk(stream, "AKPK"u8, 80u);
            stream.Position = 488;
            WriteChunk(stream, "JUNK"u8, 4u);
            WriteU32(stream, 0);
            stream.Position = 500;
            WriteChunk(stream, "BKHD"u8, 4u);
            WriteU32(stream, 0);
        });
        try
        {
            AudioPack pack = AudioPack.Read(path);
            Assert.Equal(2, pack.Banks.Count);
            Assert.Empty(pack.Media);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsLanguageVariantBanksWithRepeatedId()
    {
        const long fileLength = 200;
        string path = WritePackFile(fileLength, 108, 32, 44, 4, stream =>
        {
            WriteU32(stream, 2);
            WriteU32(stream, 20);
            WriteU32(stream, 1);
            WriteU32(stream, 26);
            WriteU32(stream, 2);
            stream.Write(Encoding.Unicode.GetBytes("l1\0"));
            stream.Write(Encoding.Unicode.GetBytes("l2\0"));
            WriteU32(stream, 2);
            WriteBankRow(stream, 0xABCDu, 1u, 12u, 128u, 1u);
            WriteBankRow(stream, 0xABCDu, 1u, 12u, 140u, 2u);
            WriteU32(stream, 0);
            stream.Position = 128;
            WriteChunk(stream, "BKHD"u8, 4u);
            WriteU32(stream, 0);
            stream.Position = 140;
            WriteChunk(stream, "BKHD"u8, 4u);
            WriteU32(stream, 0);
        });
        try
        {
            AudioPack pack = AudioPack.Read(path);
            Assert.Equal(2, pack.Banks.Count);
            Assert.Equal(0xABCDu, pack.Banks[0].Id);
            Assert.Equal(0xABCDu, pack.Banks[1].Id);
            Assert.Equal(1u, pack.Banks[0].LanguageId);
            Assert.Equal(2u, pack.Banks[1].LanguageId);
            Assert.Empty(pack.Media);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsDuplicateBankOccurrence()
    {
        const long fileLength = 200;
        string path = WritePackFile(fileLength, 108, 32, 44, 4, stream =>
        {
            WriteU32(stream, 2);
            WriteU32(stream, 20);
            WriteU32(stream, 1);
            WriteU32(stream, 26);
            WriteU32(stream, 2);
            stream.Write(Encoding.Unicode.GetBytes("l1\0"));
            stream.Write(Encoding.Unicode.GetBytes("l2\0"));
            WriteU32(stream, 2);
            WriteBankRow(stream, 0xABCDu, 1u, 12u, 128u, 1u);
            WriteBankRow(stream, 0xABCDu, 1u, 12u, 140u, 1u);
            WriteU32(stream, 0);
            stream.Position = 128;
            WriteChunk(stream, "BKHD"u8, 4u);
            WriteU32(stream, 0);
            stream.Position = 140;
            WriteChunk(stream, "BKHD"u8, 4u);
            WriteU32(stream, 0);
        });
        try
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => AudioPack.Read(path));
            Assert.Contains("duplicate bank", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("0x0000ABCD", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsRepeatedBankExtentsWithDistinctIds()
    {
        const long fileLength = 256;
        string path = WritePackFile(fileLength, 80, 4, 44, 4, stream =>
        {
            WriteU32(stream, 0);
            WriteU32(stream, 2);
            WriteBankRow(stream, 0xAAAAu, 1u, 41u, 128u, 1u);
            WriteBankRow(stream, 0xBBBBu, 1u, 41u, 128u, 1u);
            WriteU32(stream, 0);
            stream.Position = 128;
            WriteChunk(stream, "BKHD"u8, 4u);
            WriteU32(stream, 0);
            WriteChunk(stream, "DIDX"u8, 12u);
            WriteDidxRow(stream, 0x5678u, 0u, 1u);
            WriteChunk(stream, "DATA"u8, 1u);
            stream.WriteByte(1);
        });
        try
        {
            AudioPack pack = AudioPack.Read(path);
            Assert.Equal(2, pack.Banks.Count);
            Assert.Equal(2, pack.Media.Count);
            Assert.Equal(168, pack.Media[0].Offset);
            Assert.Equal(168, pack.Media[1].Offset);
            Assert.Equal(0xAAAAu, pack.Media[0].BankId);
            Assert.Equal(0xBBBBu, pack.Media[1].BankId);
            Assert.Equal(0x5678u, pack.Media[0].Id);
            Assert.Equal(0x5678u, pack.Media[1].Id);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ThrowsOperationCanceledBeforeParsing()
    {
        string path = WritePack();
        try
        {
            using CancellationTokenSource cts = new();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => AudioPack.Read(path, cts.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsSparseLanguageSectionWithoutWholeSectionAllocation()
    {
        const long languageSize = 64L * 1024 * 1024;
        const long sectionsEnd = AudioPack.HeaderSize + languageSize + 4 + 4;
        string path = WritePackFile(sectionsEnd, (uint)sectionsEnd, (uint)languageSize, 4, 4, stream =>
        {
            WriteU32(stream, 1);
            WriteU32(stream, (uint)(languageSize - 8));
            WriteU32(stream, 1);
            stream.Position = AudioPack.HeaderSize + languageSize - 8;
            stream.Write(Encoding.Unicode.GetBytes("sfx\0"));
            WriteU32(stream, 0);
            WriteU32(stream, 0);
        });
        try
        {
            string warmPath = WritePack();
            try
            {
                AudioPack.Read(warmPath);
            }
            finally
            {
                File.Delete(warmPath);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            AudioPack pack = AudioPack.Read(path);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            AudioLanguage language = Assert.Single(pack.Languages);
            Assert.Equal(1u, language.Id);
            Assert.Equal("sfx", language.Name);
            Assert.Empty(pack.Banks);
            Assert.Empty(pack.Media);
            Assert.True(allocated < 1_048_576, $"AudioPack.Read allocated {allocated} bytes.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WritePackFile(
        long length,
        uint headerSize,
        uint languageSize,
        uint bankSize,
        uint soundSize,
        Action<FileStream> write)
    {
        string path = Path.Combine(
            Path.GetTempPath(), $"aptstudio-audio-{Guid.NewGuid():N}.pck");
        using (FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            Span<byte> header = stackalloc byte[AudioPack.HeaderSize];
            BinaryPrimitives.WriteUInt32LittleEndian(header, 0x4B504B41u);
            BinaryPrimitives.WriteUInt32LittleEndian(header[4..], headerSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 1u);
            BinaryPrimitives.WriteUInt32LittleEndian(header[12..], languageSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header[16..], bankSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header[20..], soundSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header[24..], 0u);
            stream.Write(header);
            write(stream);
            stream.SetLength(length);
        }

        return path;
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteBankRow(
        Stream stream,
        uint id,
        uint blockSize,
        uint size,
        uint offsetSectors,
        uint languageId)
    {
        WriteU32(stream, id);
        WriteU32(stream, blockSize);
        WriteU32(stream, size);
        WriteU32(stream, offsetSectors);
        WriteU32(stream, languageId);
    }

    private static void WriteMediaRow(
        Stream stream,
        uint id,
        uint blockSize,
        uint size,
        uint offsetSectors,
        uint languageId) =>
        WriteBankRow(stream, id, blockSize, size, offsetSectors, languageId);

    private static void WriteDidxRow(Stream stream, uint id, uint relative, uint size)
    {
        WriteU32(stream, id);
        WriteU32(stream, relative);
        WriteU32(stream, size);
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> tag, uint size)
    {
        stream.Write(tag);
        WriteU32(stream, size);
    }

    private static string WritePack()
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        writer.Write(0x4B504B41u);
        writer.Write(96u);
        writer.Write(1u);
        writer.Write(20u);
        writer.Write(24u);
        writer.Write(24u);
        writer.Write(0u);

        writer.Write(1);
        writer.Write(12u);
        writer.Write(1u);
        writer.Write(Encoding.Unicode.GetBytes("sfx\0"));

        writer.Write(1);
        writer.Write(0xABCDu);
        writer.Write(64u);
        writer.Write(90u);
        writer.Write(2u);
        writer.Write(1u);

        writer.Write(1);
        writer.Write(0x1234u);
        writer.Write(64u);
        writer.Write(64u);
        writer.Write(4u);
        writer.Write(1u);

        while (stream.Length < 128)
        {
            writer.Write((byte)0);
        }

        writer.Write("BKHD"u8);
        writer.Write(4u);
        writer.Write(172u);
        writer.Write("DIDX"u8);
        writer.Write(12u);
        writer.Write(0x5678u);
        writer.Write(0u);
        writer.Write(50u);
        writer.Write("DATA"u8);
        writer.Write(50u);
        writer.Write(new byte[50]);

        while (stream.Length < 256)
        {
            writer.Write((byte)0);
        }

        writer.Write(new byte[64]);
        writer.Flush();
        string path = Path.GetTempFileName();
        File.WriteAllBytes(path, stream.ToArray());
        return path;
    }

    private static byte[] BuildLanguagePack(
        (uint Id, string Name)[] languages,
        uint[]? offsets = null,
        bool terminate = true)
    {
        byte[][] names = languages
            .Select(language => Encoding.Unicode.GetBytes(language.Name))
            .ToArray();
        uint[] stringOffsets = offsets ?? BuildStringOffsets(names, 4 + languages.Length * 8, terminate);
        if (stringOffsets.Length != languages.Length)
        {
            throw new ArgumentException("Every language needs a string offset.", nameof(offsets));
        }

        int languageSize = 4 + languages.Length * 8;
        foreach (byte[] name in names)
        {
            languageSize += name.Length + (terminate ? 2 : 0);
        }

        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        WriteAkpkHeader(writer, (uint)languageSize, 4u, 4u);
        writer.Write(languages.Length);
        for (int i = 0; i < languages.Length; i++)
        {
            writer.Write(stringOffsets[i]);
            writer.Write(languages[i].Id);
        }

        for (int i = 0; i < names.Length; i++)
        {
            writer.Write(names[i]);
            if (terminate)
            {
                writer.Write((ushort)0);
            }
        }

        writer.Write(0);
        writer.Write(0);
        PadTo(stream, writer, 128);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] BuildSingleSoundPack(uint blockSize, uint size, uint sectors)
    {
        byte[] language = Encoding.Unicode.GetBytes("sfx\0");
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        WriteAkpkHeader(writer, (uint)(4 + 8 + language.Length), 4u, 4u + 20u);
        writer.Write(1);
        writer.Write(12u);
        writer.Write(1u);
        writer.Write(language);
        writer.Write(0);
        writer.Write(1);
        writer.Write(0x1234u);
        writer.Write(blockSize);
        writer.Write(size);
        writer.Write(sectors);
        writer.Write(1u);
        PadTo(stream, writer, 256);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] BuildBankPack(
        uint blockSize,
        uint bankSize,
        uint offsetSectors,
        byte[]? bank = null,
        int bankOffset = 128)
    {
        byte[] language = Encoding.Unicode.GetBytes("sfx\0");
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        WriteAkpkHeader(writer, (uint)(4 + 8 + language.Length), 4u + 20u, 4u);
        writer.Write(1);
        writer.Write(12u);
        writer.Write(1u);
        writer.Write(language);
        writer.Write(1);
        writer.Write(0xABCDu);
        writer.Write(blockSize);
        writer.Write(bankSize);
        writer.Write(offsetSectors);
        writer.Write(1u);
        writer.Write(0);

        if (bank is null)
        {
            PadTo(stream, writer, 256);
        }
        else
        {
            if (blockSize * (long)offsetSectors != bankOffset)
            {
                throw new ArgumentException("The bank row must point at the synthetic body.", nameof(bank));
            }

            PadTo(stream, writer, bankOffset);
            writer.Write(bank);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] BuildBankBody(uint relative, uint mediaSize, int dataSize)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        writer.Write("DIDX"u8);
        writer.Write(12u);
        writer.Write(0xABCDu);
        writer.Write(relative);
        writer.Write(mediaSize);
        writer.Write("DATA"u8);
        writer.Write((uint)dataSize);
        writer.Write(new byte[dataSize]);
        writer.Flush();
        return stream.ToArray();
    }

    private static uint[] BuildStringOffsets(byte[][] names, int start, bool terminate)
    {
        uint[] offsets = new uint[names.Length];
        uint at = (uint)start;
        for (int i = 0; i < names.Length; i++)
        {
            offsets[i] = at;
            at += (uint)(names[i].Length + (terminate ? 2 : 0));
        }

        return offsets;
    }

    private static void WriteAkpkHeader(
        BinaryWriter writer,
        uint languageSize,
        uint bankSize,
        uint soundSize)
    {
        writer.Write(0x4B504B41u);
        writer.Write((uint)(AudioPack.HeaderSize + languageSize + bankSize + soundSize));
        writer.Write(1u);
        writer.Write(languageSize);
        writer.Write(bankSize);
        writer.Write(soundSize);
        writer.Write(0u);
    }

    private static void PadTo(MemoryStream stream, BinaryWriter writer, long length)
    {
        while (stream.Length < length)
        {
            writer.Write((byte)0);
        }
    }

    private static string WriteTemporary(byte[] bytes)
    {
        string path = Path.GetTempFileName();
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
