// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;

namespace AptStudio.Core.Audio;

public sealed record AudioLanguage(uint Id, string Name);

public sealed record AudioBankRef(uint Id, uint BlockSize, uint Size, uint OffsetSectors, uint LanguageId)
{
    public long Offset => checked(OffsetSectors * (long)BlockSize);
}

public sealed record AudioMediaRef(
    uint BankId,
    uint Id,
    long Offset,
    uint Size,
    uint LanguageId);

/// <summary>
/// An AKPK pack. Media rows come from the header sound table (VO and music
/// packs) or from each bank's DIDX table (SFX and character packs).
/// </summary>
public sealed class AudioPack
{
    public const int HeaderSize = 0x1C;
    private const uint Magic = 0x4B504B41;

    /// <summary>
    /// Pack-wide media row ceiling. The measured corpus peaks at 63,505 media
    /// rows, which leaves about 16x headroom under this format-derived budget.
    /// The bank row table is capped by the same value.
    /// </summary>
    private const int MaxRows = 1_000_000;
    private const int RowsPerChunk = 4096;

    /// <summary>
    /// Resource bound for a language name, not a measured format maximum.
    /// </summary>
    private const int MaxLanguageNameBytes = 4096;

    private AudioPack(
        string path,
        uint version,
        IReadOnlyList<AudioLanguage> languages,
        IReadOnlyList<AudioBankRef> banks,
        IReadOnlyList<AudioMediaRef> media)
    {
        Path = path;
        Version = version;
        Languages = languages;
        Banks = banks;
        Media = media;
        LanguageNames = languages.ToDictionary(language => language.Id, language => language.Name);
    }

    public string Path { get; }

    public string Name => System.IO.Path.GetFileName(Path);

    public uint Version { get; }

    public IReadOnlyList<AudioLanguage> Languages { get; }

    public IReadOnlyList<AudioBankRef> Banks { get; }

    public IReadOnlyList<AudioMediaRef> Media { get; }

    public IReadOnlyDictionary<uint, string> LanguageNames { get; }

    public string LanguageName(uint id) =>
        LanguageNames.TryGetValue(id, out string? name) ? name : $"lang {id}";

    public static AudioPack Read(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length < HeaderSize)
        {
            throw new InvalidDataException($"{System.IO.Path.GetFileName(path)}: file is {stream.Length} bytes.");
        }

        byte[] header = ReadExactly(stream, 0, HeaderSize, path);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
        {
            throw new InvalidDataException($"{System.IO.Path.GetFileName(path)}: not an AKPK pack.");
        }

        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        uint languageSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x0C));
        uint bankSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x10));
        uint soundSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x14));
        if (version != 1)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: AKPK version {version} is not measured.");
        }

        long sectionsEnd = HeaderSize + (long)languageSize + bankSize + soundSize;
        if (headerSize < HeaderSize - 4)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: header size {headerSize} is smaller than the fixed {HeaderSize - 4}-byte header.");
        }

        if (headerSize > stream.Length
            || sectionsEnd > stream.Length
            || languageSize > int.MaxValue || bankSize > int.MaxValue || soundSize > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: header sizes exceed the file.");
        }

        // The measured corpus counts from byte 4 (the size field itself), so a
        // pack may declare four fewer bytes than the three sections span.
        if (headerSize + 4L < sectionsEnd)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: header size {headerSize} does not cover sections ending at {sectionsEnd}.");
        }

        IReadOnlyList<AudioLanguage> languages = ReadLanguages(stream, languageSize, path, cancellationToken);
        IReadOnlyList<AudioBankRef> banks = ReadBanks(stream, languageSize, bankSize, path, cancellationToken);
        IReadOnlyList<AudioMediaRef> media = ReadMedia(
            stream, languageSize, bankSize, soundSize, banks, path, cancellationToken);
        return new AudioPack(path, version, languages, banks, media);
    }

    private static IReadOnlyList<AudioLanguage> ReadLanguages(
        FileStream stream,
        uint size,
        string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long start = HeaderSize;
        if (size < 4)
        {
            return Array.Empty<AudioLanguage>();
        }

        byte[] countBytes = ReadExactly(stream, start, 4, path);
        int count = BinaryPrimitives.ReadInt32LittleEndian(countBytes);
        if (count is < 0 or > 64 || 4 + (long)count * 8 > size)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: language count {count} does not fit.");
        }

        AudioLanguage[] languages = new AudioLanguage[count];
        HashSet<uint> seenIds = new(count);
        byte[] rows = ReadExactly(stream, start + 4, count * 8, path);
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(rows.AsSpan(i * 8));
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(rows.AsSpan(i * 8 + 4));
            string name = ReadUtf16(stream, start, size, offset, path);

            // LanguageNames needs unique keys; identical names do not make a duplicate row valid.
            if (!seenIds.Add(id))
            {
                throw new InvalidDataException(
                    $"{System.IO.Path.GetFileName(path)}: duplicate language id 0x{id:X8} in the language table.");
            }

            languages[i] = new AudioLanguage(id, name);
        }

        return languages;
    }

    private static IReadOnlyList<AudioBankRef> ReadBanks(
        FileStream stream,
        uint languageSize,
        uint size,
        string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long start = HeaderSize + languageSize;
        if (size < 4)
        {
            return Array.Empty<AudioBankRef>();
        }

        byte[] countBytes = ReadExactly(stream, start, 4, path);
        int count = BinaryPrimitives.ReadInt32LittleEndian(countBytes);
        if (count is < 0 or > MaxRows || 4 + (long)count * 20 > size)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: bank count {count} does not fit.");
        }

        AudioBankRef[] banks = new AudioBankRef[count];
        HashSet<(uint Id, uint LanguageId)> seen = new(count);
        int rowsPerChunk = Math.Min(count, RowsPerChunk);
        byte[] rows = rowsPerChunk == 0 ? [] : new byte[rowsPerChunk * 20];
        for (int index = 0; index < count;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int rowsThisChunk = Math.Min(RowsPerChunk, count - index);
            ReadExactly(stream, start + 4 + index * 20L, rows.AsSpan(0, rowsThisChunk * 20), path);
            for (int i = 0; i < rowsThisChunk; i++)
            {
                ReadOnlySpan<byte> row = rows.AsSpan(i * 20, 20);
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(row);
                uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
                uint bankBytes = BinaryPrimitives.ReadUInt32LittleEndian(row[8..]);
                uint offsetSectors = BinaryPrimitives.ReadUInt32LittleEndian(row[12..]);
                uint languageId = BinaryPrimitives.ReadUInt32LittleEndian(row[16..]);

                // VO_STRUCTURE repeats one bank id across language variants, so a
                // bank occurrence is (id, language id), not the id alone.
                if (!seen.Add((id, languageId)))
                {
                    throw new InvalidDataException(
                        $"{System.IO.Path.GetFileName(path)}: duplicate bank 0x{id:X8} language {languageId} in the bank table.");
                }

                if (blockSize != 0 && offsetSectors > long.MaxValue / blockSize)
                {
                    throw new InvalidDataException(
                        $"{System.IO.Path.GetFileName(path)}: bank 0x{id:X8} has a wrapped sector offset.");
                }

                banks[index + i] = new AudioBankRef(
                    id,
                    blockSize,
                    bankBytes,
                    offsetSectors,
                    languageId);
            }

            index += rowsThisChunk;
        }

        long work = 0;
        foreach (AudioBankRef bank in banks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long bankOffset = bank.Offset;
            if (bankOffset < 0 || bankOffset > stream.Length
                || bank.Size < 8 || bank.Size > stream.Length - bankOffset)
            {
                throw new InvalidDataException(
                    $"{System.IO.Path.GetFileName(path)}: bank 0x{bank.Id:X8} lies outside the file.");
            }

            // Saturating sum; each size is a u32 and at most MaxRows rows exist.
            work = bank.Size > long.MaxValue - work ? long.MaxValue : work + bank.Size;
        }

        // A structural work budget, not a format field: bank bodies cannot
        // collectively exceed the file, which also bounds repeated-extent scans.
        if (work > stream.Length)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: bank sizes total {work} bytes, which exceeds the {stream.Length}-byte file.");
        }

        return banks;
    }

    private static IReadOnlyList<AudioMediaRef> ReadMedia(
        FileStream stream,
        uint languageSize,
        uint bankSize,
        uint soundSize,
        IReadOnlyList<AudioBankRef> banks,
        string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<AudioMediaRef> media = new();
        long soundStart = HeaderSize + (long)languageSize + bankSize;
        if (soundSize >= 4)
        {
            byte[] countBytes = ReadExactly(stream, soundStart, 4, path);
            int count = BinaryPrimitives.ReadInt32LittleEndian(countBytes);
            if (count < 0 || 4 + (long)count * 20 > soundSize)
            {
                throw new InvalidDataException(
                    $"{System.IO.Path.GetFileName(path)}: sound count {count} does not fit.");
            }

            int remainingRows = MaxRows - media.Count;
            if (count > remainingRows)
            {
                throw new InvalidDataException(
                    $"{System.IO.Path.GetFileName(path)}: sound table requests {count} media rows with {media.Count} used and a budget of {MaxRows}.");
            }

            int rowsPerChunk = Math.Min(count, RowsPerChunk);
            byte[] rows = rowsPerChunk == 0 ? [] : new byte[rowsPerChunk * 20];
            for (int index = 0; index < count;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int rowsThisChunk = Math.Min(RowsPerChunk, count - index);
                ReadExactly(
                    stream, soundStart + 4 + index * 20L, rows.AsSpan(0, rowsThisChunk * 20), path);
                for (int i = 0; i < rowsThisChunk; i++)
                {
                    AudioMediaRef entry = ReadMediaRow(rows.AsSpan(i * 20, 20), 0);
                    CheckMedia(entry, stream.Length, path);
                    media.Add(entry);
                }

                index += rowsThisChunk;
            }
        }

        foreach (AudioBankRef bank in banks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadBankMedia(stream, bank, media, path, cancellationToken);
        }

        return media;
    }

    private static AudioMediaRef ReadMediaRow(ReadOnlySpan<byte> row, uint bankId)
    {
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(row);
        uint block = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
        uint sectors = BinaryPrimitives.ReadUInt32LittleEndian(row[12..]);
        if (block != 0 && sectors > long.MaxValue / block)
        {
            throw new InvalidDataException($"media 0x{id:X8} has a wrapped sector offset.");
        }

        return new AudioMediaRef(
            bankId,
            id,
            sectors * (long)block,
            BinaryPrimitives.ReadUInt32LittleEndian(row[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(row[16..]));
    }

    private static void ReadBankMedia(
        FileStream stream,
        AudioBankRef bank,
        List<AudioMediaRef> media,
        string path,
        CancellationToken cancellationToken)
    {
        long bankOffset = bank.Offset;
        long bankSize = bank.Size;
        long didx = -1;
        uint didxSize = 0;
        long data = -1;
        uint dataSize = 0;
        long at = bankOffset;
        long end = bankOffset + bankSize;
        byte[] chunk = new byte[8];
        while (end - at >= 8)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.Seek(at, SeekOrigin.Begin);
            stream.ReadExactly(chunk, 0, 8);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4));
            long remaining = end - at - 8;
            if (size > remaining)
            {
                throw new InvalidDataException(
                    $"{System.IO.Path.GetFileName(path)}: bank 0x{bank.Id:X8} chunk exceeds the bank.");
            }

            ReadOnlySpan<byte> tag = chunk.AsSpan(0, 4);
            if (tag.SequenceEqual("DIDX"u8))
            {
                didx = at + 8;
                didxSize = size;
            }
            else if (tag.SequenceEqual("DATA"u8))
            {
                data = at + 8;
                dataSize = size;
            }

            at += 8L + size;
        }

        if (didx < 0 || data < 0)
        {
            return;
        }

        if (didxSize % 12 != 0 || didxSize > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: bank 0x{bank.Id:X8} DIDX size {didxSize} is not a row table.");
        }

        long rowCount = didxSize / 12L;
        int remainingRows = MaxRows - media.Count;
        if (rowCount > remainingRows)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: bank 0x{bank.Id:X8} DIDX table requests {rowCount} rows with {media.Count} used and a budget of {MaxRows}.");
        }

        int rowsPerChunk = (int)Math.Min(rowCount, RowsPerChunk);
        byte[] rows = rowsPerChunk == 0 ? [] : new byte[rowsPerChunk * 12];
        for (long index = 0; index < rowCount;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int rowsThisChunk = (int)Math.Min(RowsPerChunk, rowCount - index);
            ReadExactly(
                stream, didx + index * 12, rows.AsSpan(0, rowsThisChunk * 12), path);
            for (int i = 0; i < rowsThisChunk; i++)
            {
                ReadOnlySpan<byte> row = rows.AsSpan(i * 12, 12);
                uint mediaId = BinaryPrimitives.ReadUInt32LittleEndian(row);
                uint relative = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
                uint mediaSize = BinaryPrimitives.ReadUInt32LittleEndian(row[8..]);
                if (mediaSize == 0 || relative > dataSize || mediaSize > dataSize - relative)
                {
                    throw new InvalidDataException(
                        $"{System.IO.Path.GetFileName(path)}: bank 0x{bank.Id:X8} media 0x{mediaId:X8} lies outside DATA.");
                }

                AudioMediaRef entry = new(
                    bank.Id,
                    mediaId,
                    data + relative,
                    mediaSize,
                    bank.LanguageId);
                CheckMedia(entry, stream.Length, path);
                media.Add(entry);
            }

            index += rowsThisChunk;
        }
    }

    private static void CheckMedia(AudioMediaRef entry, long length, string path)
    {
        if (entry.Size == 0 || entry.Offset < 0 || entry.Offset > length
            || entry.Size > length - entry.Offset)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: media 0x{entry.Id:X8} lies outside the file.");
        }
    }

    private static string ReadUtf16(
        FileStream stream,
        long sectionStart,
        uint sectionSize,
        uint offset,
        string path)
    {
        long start = offset;
        if (start > sectionSize - 2L)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: language string offset {offset} is outside the table.");
        }

        if ((offset & 1) != 0)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: language string offset {offset} is not aligned to a UTF-16 code unit.");
        }

        int remaining = (int)(sectionSize - offset);
        int count = Math.Min(remaining, MaxLanguageNameBytes);
        byte[] name = ReadExactly(stream, sectionStart + offset, count, path);
        for (int end = 0; end + 2 <= name.Length; end += 2)
        {
            if (name[end] == 0 && name[end + 1] == 0)
            {
                return Encoding.Unicode.GetString(name, 0, end);
            }
        }

        if (count == MaxLanguageNameBytes)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(path)}: language string at offset {offset} reaches the {MaxLanguageNameBytes}-byte name bound without a NUL terminator.");
        }

        throw new InvalidDataException(
            $"{System.IO.Path.GetFileName(path)}: language string at offset {offset} is not NUL-terminated.");
    }

    private static byte[] ReadExactly(Stream stream, long offset, int count, string path)
    {
        byte[] buffer = new byte[count];
        ReadExactly(stream, offset, buffer, path);
        return buffer;
    }

    private static void ReadExactly(Stream stream, long offset, Span<byte> buffer, string path)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        int read = 0;
        while (read < buffer.Length)
        {
            int n = stream.Read(buffer[read..]);
            if (n == 0)
            {
                throw new InvalidDataException(
                    $"{System.IO.Path.GetFileName(path)}: short read at {offset}.");
            }

            read += n;
        }
    }
}
