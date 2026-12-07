// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;

namespace AptStudio.Core.Containers;

public enum BodyLocation
{
    Local,
    External
}

public sealed class DpcArchive
{
    public const string SupportedVersion = "v2.128.58.19";
    public const int SectorSize = 32;
    public const int NormalEntrySize = 44;
    public const int SecondaryEntrySize = 45;
    public const int CommonEntrySize = 68;

    private const int BannerLength = 64;
    private const int MapPrefixSize = 40;
    private const int DataDescriptionSize = 28;
    private const int DataDescriptionSlots = 52;
    private const int MaxBlockCount = 1024;
    private const int MaxRowCount = 200_000;
    private const int CancellationRowChunk = 4096;

    private DpcArchive(
        string path,
        long length,
        DateTime lastWriteTimeUtc,
        DpcHeader header,
        List<DpcEntry> entries,
        List<DpcEntry> secondaryEntries,
        BodyLocation bodyLocation)
    {
        Path = path;
        Length = length;
        LastWriteTimeUtc = lastWriteTimeUtc;
        Header = header;
        Entries = entries.AsReadOnly();
        SecondaryEntries = secondaryEntries.AsReadOnly();
        BodyLocation = bodyLocation;
    }

    public string Path { get; }

    public long Length { get; }

    public DateTime LastWriteTimeUtc { get; }

    public DpcHeader Header { get; }

    public IReadOnlyList<DpcEntry> Entries { get; }

    public IReadOnlyList<DpcEntry> SecondaryEntries { get; }

    public BodyLocation BodyLocation { get; }

    public static DpcArchive Open(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path is empty.", nameof(path));
        }

        string fullPath = System.IO.Path.GetFullPath(path);
        using FileStream stream = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Open(stream, fullPath, cancellationToken);
    }

    // The caller owns the stream and can use the same handle for the row map and
    // body reads. This binds catalog metadata to the body evidence that was
    // opened together instead of observing the file twice.
    internal static DpcArchive Open(
        FileStream stream,
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path is empty.", nameof(path));
        }

        string fullPath = System.IO.Path.GetFullPath(path);
        DateTime lastWriteTimeUtc = File.GetLastWriteTimeUtc(fullPath);
        long length = stream.Length;
        string banner = Encoding.ASCII.GetString(ReadAt(stream, 0, BannerLength)).TrimEnd('\0');
        if (!banner.StartsWith(SupportedVersion + " ", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{System.IO.Path.GetFileName(fullPath)}: unsupported version '{banner}'.");
        }

        DpcHeader header = DpcHeader.Parse(ReadAt(stream, DpcHeader.Offset, DpcHeader.Size));
        List<DpcEntry> secondaryEntries = new();
        List<DpcEntry> entries = header.Kind switch
        {
            DpcKind.Rtc or DpcKind.Normal =>
                ReadNormalEntries(stream, header, secondaryEntries, cancellationToken),
            DpcKind.Common => ReadCommonEntries(stream, header, cancellationToken),
            _ => throw new InvalidDataException($"{System.IO.Path.GetFileName(fullPath)}: unknown type {header.KindRaw}."),
        };

        bool ownsBodies = header.Kind == DpcKind.Common
            || (header.ResourceBlockOffset != 0 && header.ResourceBlockSize != 0);
        BodyLocation bodyLocation = ownsBodies ? BodyLocation.Local : BodyLocation.External;
        if (ownsBodies)
        {
            ValidateExtents(entries, length, fullPath, "row", cancellationToken);
            ValidateExtents(secondaryEntries, length, fullPath, "resources2 row", cancellationToken);
        }

        return new DpcArchive(
            fullPath, length, lastWriteTimeUtc, header, entries, secondaryEntries, bodyLocation);
    }

    private static List<DpcEntry> ReadNormalEntries(
        FileStream stream,
        DpcHeader header,
        List<DpcEntry> secondaryEntries,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = System.IO.Path.GetFileName(stream.Name);
        if (header.BlockDescriptionOffset == 0)
        {
            throw new InvalidDataException($"{name}: block description offset is zero.");
        }

        long blockTable = (long)header.BlockDescriptionOffset * SectorSize;
        uint blockCount = ReadUInt32(stream, blockTable);
        if (blockCount == 0 || blockCount > MaxBlockCount)
        {
            throw new InvalidDataException($"{name}: block count {blockCount} is out of range.");
        }

        byte[] blocks = ReadAt(stream, blockTable + 4, checked((int)blockCount * 32));
        long maxRows = GetAggregateRowBudget(stream.Length);
        List<DpcEntry> entries = new();
        HashSet<long> seenMaps = new();
        for (int i = 0; i < blockCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint mapOffset = BinaryPrimitives.ReadUInt32LittleEndian(blocks.AsSpan(i * 32 + 24));
            if (mapOffset == 0)
            {
                throw new InvalidDataException($"{name}: block {i} has no resource map.");
            }

            long mapStart = (long)mapOffset * SectorSize;
            if (!seenMaps.Add(mapStart))
            {
                // Blocks may share one resource map; its rows are shared, not appended per block.
                continue;
            }

            ReadResources(
                stream, mapStart, maxRows, entries, secondaryEntries, name, i, cancellationToken);
        }

        return entries;
    }

    private static long GetAggregateRowBudget(long length)
    {
        // A file cannot hold more primary or secondary rows than fit at their table
        // strides. The sum is deliberately loose, but it is derived from the file layout.
        return length / NormalEntrySize + length / SecondaryEntrySize;
    }

    private static void EnsureAggregateRowBudget(
        string name,
        int block,
        string label,
        long maxRows,
        long existingRows,
        long requestedRows)
    {
        if (existingRows > maxRows || requestedRows > maxRows - existingRows)
        {
            throw new InvalidDataException(
                $"{name}: block {block} {label} count {requestedRows} exceeds the aggregate row budget {maxRows} ({existingRows} rows already mapped).");
        }
    }

    private static void ReadResources(
        FileStream stream,
        long mapOffset,
        long maxRows,
        List<DpcEntry> entries,
        List<DpcEntry> secondaryEntries,
        string name,
        int block,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] prefix = ReadAt(stream, mapOffset, MapPrefixSize);
        uint dataCount = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
        if (dataCount > DataDescriptionSlots)
        {
            throw new InvalidDataException($"{name}: data count {dataCount} exceeds {DataDescriptionSlots} slots.");
        }

        long countOffset = mapOffset + MapPrefixSize + DataDescriptionSlots * DataDescriptionSize;
        uint rowCount = ReadUInt32(stream, countOffset);
        if (rowCount > MaxRowCount)
        {
            throw new InvalidDataException($"{name}: row count {rowCount} is out of range.");
        }

        EnsureAggregateRowBudget(
            name,
            block,
            "normal row",
            maxRows,
            (long)entries.Count + secondaryEntries.Count,
            rowCount);

        cancellationToken.ThrowIfCancellationRequested();
        byte[] rows = ReadAt(stream, countOffset + 4, checked((int)rowCount * NormalEntrySize));
        for (int i = 0; i < rowCount; i++)
        {
            if ((i & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            entries.Add(ParseNormalEntry(rows, i * NormalEntrySize));
        }

        long rowsEnd = countOffset + 4 + (long)rowCount * NormalEntrySize;
        ReadSecondaryEntries(
            stream, rowsEnd, name, block, maxRows, entries, secondaryEntries, cancellationToken);
    }

    private static void ReadSecondaryEntries(
        FileStream stream,
        long rowsEnd,
        string name,
        int block,
        long maxRows,
        List<DpcEntry> entries,
        List<DpcEntry> secondaryEntries,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long cursor = rowsEnd + 8;
        if (cursor > stream.Length)
        {
            throw new InvalidDataException($"{name}: block {block} resources2 tail is outside the file.");
        }

        uint ReadCount(string label)
        {
            if (cursor + 4 > stream.Length)
            {
                throw new InvalidDataException(
                    $"{name}: block {block} resources2 {label} is outside the file.");
            }

            uint value = ReadUInt32(stream, cursor);
            cursor += 4;
            return value;
        }

        void Skip(uint count, int size, string label)
        {
            long bytes = (long)count * size;
            if (bytes > stream.Length - cursor)
            {
                throw new InvalidDataException(
                    $"{name}: block {block} resources2 {label} runs past the file.");
            }

            cursor += bytes;
        }

        uint firstCount = ReadCount("first count");
        Skip(firstCount, 16, "first entries");
        uint secondCount = ReadCount("second count");
        Skip(secondCount, 4, "second entries");
        uint count = ReadCount("record count");
        if (count > MaxRowCount)
        {
            throw new InvalidDataException(
                $"{name}: block {block} resources2 count {count} is out of range.");
        }

        EnsureAggregateRowBudget(
            name,
            block,
            "resources2 record",
            maxRows,
            (long)entries.Count + secondaryEntries.Count,
            count);

        long recordsAt = cursor;
        Skip(count, SecondaryEntrySize, "records");
        cancellationToken.ThrowIfCancellationRequested();
        byte[] rows = ReadAt(stream, recordsAt, (int)count * SecondaryEntrySize);
        for (int i = 0; i < count; i++)
        {
            if ((i & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            // 45-byte stride; the last byte is unused.
            secondaryEntries.Add(ParseNormalEntry(rows, i * SecondaryEntrySize));
        }
    }

    private static DpcEntry ParseNormalEntry(ReadOnlySpan<byte> rows, int offset)
    {
        ReadOnlySpan<byte> row = rows.Slice(offset, NormalEntrySize);
        return new DpcEntry(
            BinaryPrimitives.ReadUInt64LittleEndian(row),
            BinaryPrimitives.ReadUInt64LittleEndian(row[8..]),
            BinaryPrimitives.ReadUInt64LittleEndian(row[16..]),
            BinaryPrimitives.ReadUInt32LittleEndian(row[24..]),
            BinaryPrimitives.ReadUInt32LittleEndian(row[28..]),
            BinaryPrimitives.ReadUInt32LittleEndian(row[32..]),
            BinaryPrimitives.ReadUInt32LittleEndian(row[36..]),
            BinaryPrimitives.ReadUInt16LittleEndian(row[40..]),
            BinaryPrimitives.ReadUInt16LittleEndian(row[42..]));
    }

    private static List<DpcEntry> ReadCommonEntries(
        FileStream stream,
        DpcHeader header,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = System.IO.Path.GetFileName(stream.Name);
        if (header.MapSize == 0 || header.MapOffset == 0)
        {
            throw new InvalidDataException($"{name}: common file has no map.");
        }

        long mapStart = (long)header.MapOffset * SectorSize;
        long mapLength = (long)header.MapSize * SectorSize;
        if (mapStart + mapLength > stream.Length)
        {
            throw new InvalidDataException($"{name}: map region is outside the file.");
        }

        uint count = ReadUInt32(stream, mapStart);
        if (count > MaxRowCount || 4L + (long)count * CommonEntrySize > mapLength)
        {
            throw new InvalidDataException($"{name}: common map count {count} does not fit {mapLength} bytes.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        byte[] records = ReadAt(stream, mapStart + 4, checked((int)count * CommonEntrySize));
        List<DpcEntry> entries = new((int)count);
        for (int i = 0; i < count; i++)
        {
            if ((i & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            entries.Add(ParseCommonEntry(records, i * CommonEntrySize));
        }

        return entries;
    }

    private static DpcEntry ParseCommonEntry(ReadOnlySpan<byte> records, int offset)
    {
        ReadOnlySpan<byte> record = records.Slice(offset, CommonEntrySize);
        return new DpcEntry(
            BinaryPrimitives.ReadUInt64LittleEndian(record),
            BinaryPrimitives.ReadUInt64LittleEndian(record[16..]),
            BinaryPrimitives.ReadUInt64LittleEndian(record[24..]),
            BinaryPrimitives.ReadUInt32LittleEndian(record[32..]),
            BinaryPrimitives.ReadUInt32LittleEndian(record[36..]),
            BinaryPrimitives.ReadUInt32LittleEndian(record[40..]),
            BinaryPrimitives.ReadUInt32LittleEndian(record[44..]),
            BinaryPrimitives.ReadUInt16LittleEndian(record[48..]),
            BinaryPrimitives.ReadUInt16LittleEndian(record[50..]));
    }

    private static void ValidateExtents(
        IReadOnlyList<DpcEntry> entries,
        long length,
        string path,
        string label,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = System.IO.Path.GetFileName(path);
        for (int i = 0; i < entries.Count; i++)
        {
            if ((i & (CancellationRowChunk - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            DpcEntry entry = entries[i];
            long end = entry.BodyOffset + entry.CompressedSize;
            if (end > length)
            {
                throw new InvalidDataException(
                    $"{name}: {label} {i} name 0x{entry.NameHash:X16} ends at {end}, file is {length} bytes.");
            }
        }
    }

    private static uint ReadUInt32(FileStream stream, long offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(ReadAt(stream, offset, 4));
    }

    private static byte[] ReadAt(FileStream stream, long offset, int length)
    {
        // Subtraction keeps a hostile offset near Int64.MaxValue from wrapping
        // the offset-plus-length check into the valid range.
        long streamLength = stream.Length;
        if (offset < 0 || length < 0 || offset > streamLength
            || length > streamLength - offset)
        {
            throw new InvalidDataException(
                $"{System.IO.Path.GetFileName(stream.Name)}: read of {length} bytes at {offset} is outside the file.");
        }

        byte[] buffer = new byte[length];
        stream.Seek(offset, SeekOrigin.Begin);
        int read = 0;
        while (read < length)
        {
            int n = stream.Read(buffer, read, length - read);
            if (n <= 0)
            {
                throw new EndOfStreamException(
                    $"{System.IO.Path.GetFileName(stream.Name)}: short read at {offset}.");
            }

            read += n;
        }

        return buffer;
    }
}
