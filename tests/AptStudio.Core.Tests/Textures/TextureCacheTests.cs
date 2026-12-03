// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Textures;

namespace AptStudio.Core.Tests.Textures;

public sealed class TextureCacheTests : IDisposable
{
    private const int MagicLength = 10;
    private const int FormatVersionOffset = MagicLength;
    private const int ParserVersionOffset = FormatVersionOffset + 4;
    private const int ChecksumSize = 32;
    private const int HeaderBeforePath = 20;
    private const int HeaderAfterPath = 20;
    private const int RecordSize = 74;
    private const int EntryKindOffset = 44;
    private const int EntryRowCompressedOffset = 28;
    private const int EntryDecompressedSizeOffset = 36;
    private const int EntryWidthOffset = 45;
    private const int EntryHeightOffset = 49;
    private const int EntrySurfacesOffset = 53;
    private const int EntryMipCountOffset = 57;
    private const int EntryStoredSizeOffset = 60;
    private const int EntryBodySizeOffset = 64;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aptstudio-tests", Guid.NewGuid().ToString("N"));

    public TextureCacheTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void RoundTripsArchive()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");

        IReadOnlyList<TextureEntry> first = TextureCache.LoadOrScan(
            archive, false, out bool firstCached, cacheRoot);
        IReadOnlyList<TextureEntry> second = TextureCache.LoadOrScan(
            archive, false, out bool secondCached, cacheRoot);

        Assert.False(firstCached);
        Assert.True(secondCached);
        Assert.Equal(first, second);
    }

    [Fact]
    public void CachedEntriesCarryTheValidatedArchiveRevision()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        SourceRevision expected = CaptureRevision(archive);

        IReadOnlyList<TextureEntry> scanned = TextureCache.LoadOrScan(
            archive, false, out bool firstCached, cacheRoot);
        IReadOnlyList<TextureEntry> cached = TextureCache.LoadOrScan(
            archive, false, out bool secondCached, cacheRoot);

        Assert.False(firstCached);
        Assert.True(secondCached);
        Assert.All(scanned, texture => Assert.Equal(expected, texture.Revision));
        Assert.All(cached, texture => Assert.Equal(expected, texture.Revision));
        Assert.Equal(scanned, cached);
    }

    [Fact]
    public void CachedRevisionDetectsAChangedArchiveBeforeExport()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        TextureEntry cached = Assert.Single(
            TextureCache.LoadOrScan(archive, false, out bool fromCache, cacheRoot));
        Assert.True(fromCache);
        Assert.True(TextureSource.IsVerifiedCurrent(cached));

        File.AppendAllText(archive, "x");

        Assert.Equal(TextureSourceState.Changed, TextureSource.Classify(cached));
        Assert.Throws<TextureSourceChangedException>(() => TextureSource.RequireCurrent(cached));
    }

    [Fact]
    public void RebuildsAfterArchiveChanges()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);

        File.AppendAllText(archive, "x");
        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    [Fact]
    public void RebuildsOnCorruptCache()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        File.WriteAllText(cacheFile, "garbage");

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    [Fact]
    public void RebuildsOnVersionChange()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        byte[] bytes = File.ReadAllBytes(cacheFile);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(FormatVersionOffset), 999);
        File.WriteAllBytes(cacheFile, bytes);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    [Fact]
    public void RebuildsOnParserVersionChange()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        byte[] bytes = File.ReadAllBytes(cacheFile);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(ParserVersionOffset), 999);
        File.WriteAllBytes(cacheFile, bytes);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    [Fact]
    public void RebuildsOnBadEntry()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        byte[] bytes = File.ReadAllBytes(cacheFile);
        bytes[EntryStart(archive) + EntryKindOffset] = 0xFF;
        RewriteChecksum(bytes, EntryStart(archive));
        File.WriteAllBytes(cacheFile, bytes);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Equal(BitmapKind.Flat, Assert.Single(textures).Head.Kind);
    }

    [Fact]
    public void ReopensStaleArchive()
    {
        string archive = WriteFile(DpcTestData.Build(decompressed: 99, u2: 7, u3: 9));
        DpcArchive opened = DpcArchive.Open(archive);
        File.WriteAllBytes(archive, DpcTestData.Build(decompressed: 100, u2: 8, u3: 10));
        File.SetLastWriteTimeUtc(archive, DateTime.UtcNow.AddMinutes(-5));
        string cacheRoot = Path.Combine(_root, "cache");

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            opened, false, out _, cacheRoot);

        Assert.Equal(100u, Assert.Single(textures).Row.DecompressedSize);
    }

    [Fact]
    public void RebuildsOnTruncatedCache()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        byte[] bytes = File.ReadAllBytes(cacheFile);
        File.WriteAllBytes(cacheFile, bytes[..^10]);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    [Fact]
    public void RebuildsOnLyingCount()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        byte[] bytes = File.ReadAllBytes(cacheFile);
        int countOffset = EntryStart(archive) - 4;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(countOffset), 1_000_000);
        File.WriteAllBytes(cacheFile, bytes);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    [Fact]
    public void RebuildsOnTrailingBytes()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        File.AppendAllText(cacheFile, "x");

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    [Fact]
    public void RebuildsOnTimestampChange()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        DateTime cached = File.GetLastWriteTimeUtc(archive);
        File.SetLastWriteTimeUtc(archive, cached.AddSeconds(-10));

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    [Fact]
    public void RoundTripsDistinctFields()
    {
        string archive = WriteFile(DpcTestData.Build(
            storage: BitmapStorage.Lz4,
            stored: 16,
            compSize: 20,
            width: 8,
            height: 4,
            decompressed: 99,
            u2: 7,
            u3: 9));
        string cacheRoot = Path.Combine(_root, "cache");

        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.True(fromCache);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        Assert.Equal(
            EntryStart(archive) + RecordSize + ChecksumSize,
            new FileInfo(cacheFile).Length);
        TextureEntry texture = Assert.Single(textures);
        Assert.Equal(0x1111UL, texture.Row.NameHash);
        Assert.Equal(0x3333UL, texture.Row.LinkHash);
        Assert.Equal(0x2222UL, texture.Head.LinkHash);
        Assert.Equal(300u, texture.Row.Offset);
        Assert.Equal(99u, texture.Row.DecompressedSize);
        Assert.Equal(7, texture.Row.U2);
        Assert.Equal(9, texture.Row.U3);
        Assert.Equal(BitmapStorage.Lz4, texture.Head.Storage);
        Assert.Equal(8, texture.Head.Width);
        Assert.Equal(4, texture.Head.Height);
        Assert.Equal(16u, texture.Head.StoredSize);
        Assert.Equal(20u, texture.Head.BodySize);
        Assert.Equal(20u, texture.Head.CompressedSize);
        Assert.Equal(BitmapHead.HeaderSize, texture.Head.PayloadOffset);
    }

    [Fact]
    public void RoundTripsVolumeKind()
    {
        string archive = WriteFile(DpcTestData.Build(
            key: 0x0013, kind: BitmapKind.Volume, width: 17, height: 0));
        string cacheRoot = Path.Combine(_root, "cache");

        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.True(fromCache);
        TextureEntry texture = Assert.Single(textures);
        Assert.Equal(BitmapKind.Volume, texture.Head.Kind);
        Assert.Equal(17, texture.Head.Width);
        Assert.Equal(0, texture.Head.Height);
    }

    private static void RewriteChecksum(byte[] bytes, int entryStart)
    {
        byte[] hash = SHA256.HashData(
            bytes.AsSpan(entryStart, bytes.Length - entryStart - ChecksumSize));
        hash.CopyTo(bytes, bytes.Length - ChecksumSize);
    }

    private static int EntryStart(string archivePath) =>
        HeaderBeforePath + Encoding.UTF8.GetByteCount(Path.GetFullPath(archivePath)) + HeaderAfterPath;

    [Fact]
    public void ForcesRebuild()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, true, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    [Fact]
    public void RoundTripsWideHeaderValues()
    {
        string archive = WriteFile(DpcTestData.Build(
            key: 0x002A, width: 70000, height: 70000, mips: 32, surfaces: 300));
        string cacheRoot = Path.Combine(_root, "cache");

        IReadOnlyList<TextureEntry> first = TextureCache.LoadOrScan(
            archive, false, out _, cacheRoot);
        IReadOnlyList<TextureEntry> second = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.True(fromCache);
        Assert.Equal(first, second);
        Assert.Equal(70000, second[0].Head.Width);
        Assert.Equal(70000, second[0].Head.Height);
        Assert.Equal(300, second[0].Head.Surfaces);
        Assert.Equal(32, second[0].Head.MipCount);
    }

    [Fact]
    public void DeletionBeforeCacheHitIsNotServed()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));

        File.Delete(archive);

        Assert.Throws<FileNotFoundException>(() =>
        {
            _ = TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        });
        Assert.True(File.Exists(cacheFile));
    }

    [Fact]
    public void TruncationBeforeCacheHitIsNotServed()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);

        byte[] bytes = File.ReadAllBytes(archive);
        File.WriteAllBytes(archive, bytes[..^1]);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Equal(4, Assert.Single(textures).Head.Width);
    }

    [Fact]
    public void CaseVariantCacheEnvelopeIsNotServed()
    {
        RequireWindowsPathSemantics();
        string archive = WriteFile(DpcTestData.Build());
        string variant = Path.Combine(_root, "TEST.dpc");
        Assert.True(File.Exists(variant), "The case-variant spelling must resolve to the same file.");
        string cacheRoot = Path.Combine(_root, "cache");

        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string baseCache = Assert.Single(Directory.GetFiles(cacheRoot));

        TextureCache.LoadOrScan(variant, false, out bool variantCached, cacheRoot);
        Assert.False(variantCached);
        string variantCache = Assert.Single(
            Directory.GetFiles(cacheRoot),
            file => !string.Equals(file, baseCache, StringComparison.Ordinal));
        File.Copy(baseCache, variantCache, overwrite: true);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            variant, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Equal(Path.GetFullPath(variant), Assert.Single(textures).ArchivePath);
    }

    [Theory]
    [InlineData(8u, 4u, 1, 1u, 8u, 12u, 132u)]
    [InlineData(4u, 8u, 1, 1u, 8u, 12u, 132u)]
    [InlineData(4u, 4u, 2, 1u, 8u, 12u, 132u)]
    [InlineData(4u, 4u, 1, 2u, 8u, 12u, 132u)]
    [InlineData(4u, 4u, 1, 1u, 16u, 20u, 140u)]
    public void ChecksumValidInconsistentChainIsRejectedAndRescanned(
        uint width,
        uint height,
        int mipCount,
        uint surfaces,
        uint stored,
        uint body,
        uint rowCompressed)
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        byte[] bytes = File.ReadAllBytes(cacheFile);
        int entryStart = EntryStart(archive);

        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(entryStart + EntryRowCompressedOffset), rowCompressed);
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(entryStart + EntryWidthOffset), width);
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(entryStart + EntryHeightOffset), height);
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(entryStart + EntrySurfacesOffset), surfaces);
        BinaryPrimitives.WriteUInt16LittleEndian(
            bytes.AsSpan(entryStart + EntryMipCountOffset), (ushort)mipCount);
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(entryStart + EntryStoredSizeOffset), stored);
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(entryStart + EntryBodySizeOffset), body);
        RewriteChecksum(bytes, entryStart);
        File.WriteAllBytes(cacheFile, bytes);

        IReadOnlyList<TextureEntry> rejected = TextureCache.LoadOrScan(
            archive, false, out bool rejectedFromCache, cacheRoot);

        Assert.False(rejectedFromCache);
        TextureEntry canonical = Assert.Single(rejected);
        Assert.Equal(4, canonical.Head.Width);
        Assert.Equal(4, canonical.Head.Height);
        Assert.Equal(1, canonical.Head.MipCount);
        Assert.Equal(1, canonical.Head.Surfaces);
        Assert.Equal(8u, canonical.Head.StoredSize);
        Assert.Equal(12u, canonical.Head.BodySize);
        Assert.Equal(132u, canonical.Row.CompressedSize);

        IReadOnlyList<TextureEntry> repaired = TextureCache.LoadOrScan(
            archive, false, out bool repairedFromCache, cacheRoot);

        Assert.True(repairedFromCache);
        Assert.Equal(rejected, repaired);
    }

    [Fact]
    public void SameLengthTimestampPreservedReplacementKeepsCachedRows()
    {
        string archive = WriteFile(DpcTestData.Build(decompressed: 99, u2: 7, u3: 9));
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        long length = new FileInfo(archive).Length;
        DateTime cached = File.GetLastWriteTimeUtc(archive);
        SourceRevision expected = new(length, cached);
        byte[] variant = DpcTestData.Build(decompressed: 100, u2: 8, u3: 10);
        Assert.Equal(length, variant.Length);

        File.WriteAllBytes(archive, variant);
        File.SetLastWriteTimeUtc(archive, cached);
        Assert.Equal(cached, File.GetLastWriteTimeUtc(archive));

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.True(fromCache);
        TextureEntry texture = Assert.Single(textures);
        Assert.Equal(99u, texture.Row.DecompressedSize);
        Assert.Equal(7, texture.Row.U2);
        Assert.Equal(9, texture.Row.U3);
        Assert.Equal(expected, texture.Revision);
        // Documented limitation: the weak revision cannot see this replacement and
        // still regards the stale envelope as current.
        Assert.True(TextureSource.IsVerifiedCurrent(texture));
    }

    [Fact]
    public void SentinelEnvelopeStampIsRejectedByHeaderEquality()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cacheFile = Assert.Single(Directory.GetFiles(cacheRoot));
        byte[] bytes = File.ReadAllBytes(cacheFile);
        int entryStart = EntryStart(archive);

        // Make the cached row distinguishable while keeping its checksum valid, then
        // replace the header stamp with the missing-path sentinel. This is a header
        // mismatch pin, not runtime proof of SourceRevision.TryCreate's sentinel branch;
        // a real 1601-stamped archive cannot be staged on this host.
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(entryStart + EntryDecompressedSizeOffset), 1234);
        RewriteChecksum(bytes, entryStart);
        int ticksOffset = entryStart - 4 - 8;
        BinaryPrimitives.WriteInt64LittleEndian(
            bytes.AsSpan(ticksOffset), DateTime.FromFileTimeUtc(0).Ticks);
        File.WriteAllBytes(cacheFile, bytes);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Equal(12u, Assert.Single(textures).Row.DecompressedSize);
    }

    [Fact]
    public void PostScanChangeLeavesRevisionNullAndDoesNotWriteCache()
    {
        string archive = WriteFile(DpcTestData.Build(decompressed: 99));
        string cacheRoot = Path.Combine(_root, "cache");

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive,
            false,
            out bool fromCache,
            cacheRoot,
            default,
            afterScan: path => File.AppendAllText(path, "x"));

        Assert.False(fromCache);
        TextureEntry texture = Assert.Single(textures);
        Assert.Equal(99u, texture.Row.DecompressedSize);
        Assert.Null(texture.Revision);
        Assert.False(Directory.Exists(cacheRoot));
    }

    [Fact]
    public void PostScanTimestampChangeLeavesRevisionNullAndDoesNotWriteCache()
    {
        string archive = WriteFile(DpcTestData.Build(decompressed: 99));
        string cacheRoot = Path.Combine(_root, "cache");
        DateTime before = File.GetLastWriteTimeUtc(archive);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive,
            false,
            out bool fromCache,
            cacheRoot,
            default,
            afterScan: path => File.SetLastWriteTimeUtc(path, before.AddSeconds(1)));

        Assert.False(fromCache);
        TextureEntry texture = Assert.Single(textures);
        Assert.Equal(99u, texture.Row.DecompressedSize);
        Assert.Null(texture.Revision);
        Assert.False(Directory.Exists(cacheRoot));
    }

    [Fact]
    public void PostScanDeletionThrowsAndDoesNotWriteCache()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");

        Assert.Throws<FileNotFoundException>(() =>
        {
            _ = TextureCache.LoadOrScan(
                archive,
                false,
                out _,
                cacheRoot,
                default,
                afterScan: File.Delete);
        });

        Assert.False(Directory.Exists(cacheRoot));
    }

    [Fact]
    public void PostScanChangeThroughStaleOpenArchiveLeavesRevisionNull()
    {
        string archive = WriteFile(DpcTestData.Build());
        DpcArchive opened = DpcArchive.Open(archive);
        File.AppendAllText(archive, "x");
        string cacheRoot = Path.Combine(_root, "cache");

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            opened,
            false,
            out bool fromCache,
            cacheRoot,
            default,
            afterScan: path => File.AppendAllText(path, "y"));

        Assert.False(fromCache);
        Assert.Null(Assert.Single(textures).Revision);
        Assert.False(Directory.Exists(cacheRoot));
    }

    [Fact]
    public void WriteThrowsWhenAlreadyCancelledBeforeCreatingCache()
    {
        string archivePath = WriteFile(DpcTestData.Build());
        IReadOnlyList<TextureEntry> textures = TextureScanner.Scan(DpcArchive.Open(archivePath));
        string cacheRoot = Path.Combine(_root, "cancelled-write");
        string cachePath = Path.Combine(cacheRoot, "texture.bin");
        using CancellationTokenSource cancel = new();
        cancel.Cancel();

        Assert.Throws<OperationCanceledException>(() => TextureCache.Write(
            cachePath, archivePath, new FileInfo(archivePath), textures, cancel.Token));
        Assert.False(Directory.Exists(cacheRoot));
    }

    [Fact]
    public void WriteThrowsWhenEnumerableCancelsAfterFirstEntry()
    {
        string archivePath = WriteFile(DpcTestData.BuildTwoBlocks());
        IReadOnlyList<TextureEntry> textures = TextureScanner.Scan(DpcArchive.Open(archivePath));
        Assert.True(textures.Count >= 2);
        string cacheRoot = Path.Combine(_root, "enumerable-write");
        string cachePath = Path.Combine(cacheRoot, "texture.bin");
        using CancellationTokenSource cancel = new();

        Assert.Throws<OperationCanceledException>(() => TextureCache.Write(
            cachePath,
            archivePath,
            new FileInfo(archivePath),
            CancelAfterFirst(textures[0], textures[1], cancel),
            cancel.Token));
        Assert.False(Directory.Exists(cacheRoot));
    }

    [Fact]
    public async Task ConcurrentWritersPublishOneValidCache()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");

        Task<IReadOnlyList<TextureEntry>> first = Task.Run(
            () => TextureCache.LoadOrScan(archive, true, out _, cacheRoot));
        Task<IReadOnlyList<TextureEntry>> second = Task.Run(
            () => TextureCache.LoadOrScan(archive, true, out _, cacheRoot));
        IReadOnlyList<TextureEntry>[] results = await Task.WhenAll(first, second);

        Assert.All(results, textures => Assert.Single(textures));
        Assert.Equal(results[0], results[1]);
        IReadOnlyList<TextureEntry> cached = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);
        Assert.True(fromCache);
        Assert.Equal(results[0], cached);
        Assert.Empty(Directory.GetFiles(cacheRoot, "*.tmp"));
    }

    [Fact]
    public void FailedCacheMoveLeavesNoTempFile()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache");
        TextureCache.LoadOrScan(archive, false, out _, cacheRoot);
        string cache = Assert.Single(Directory.GetFiles(cacheRoot));
        File.Delete(cache);
        Directory.CreateDirectory(cache);

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, true, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
        Assert.True(Directory.Exists(cache));
        Assert.Empty(Directory.GetFiles(cacheRoot, "*.tmp"));
    }

    [Fact]
    public void ToleratesUnwritableCache()
    {
        string archive = WriteFile(DpcTestData.Build());
        string cacheRoot = Path.Combine(_root, "cache-file");
        File.WriteAllText(cacheRoot, "not a directory");

        IReadOnlyList<TextureEntry> textures = TextureCache.LoadOrScan(
            archive, false, out bool fromCache, cacheRoot);

        Assert.False(fromCache);
        Assert.Single(textures);
    }

    private static IEnumerable<TextureEntry> CancelAfterFirst(
        TextureEntry first,
        TextureEntry second,
        CancellationTokenSource cancellation)
    {
        yield return first;
        cancellation.Cancel();
        yield return second;
    }

    private string WriteFile(byte[] data)
    {
        string path = Path.Combine(_root, "test.dpc");
        File.WriteAllBytes(path, data);
        return path;
    }

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }

    private static void RequireWindowsPathSemantics()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Case-variant cache identity requires Windows path semantics.");
        }
    }
}
