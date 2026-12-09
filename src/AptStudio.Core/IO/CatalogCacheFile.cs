// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AptStudio.Core.Games;

namespace AptStudio.Core.IO;

/// <summary>
/// Persistence envelope shared by the material, skeleton and texture catalogs.
/// It owns only the policy that is identical across those caches: the cache
/// directory and file name, the versioned archive-identity header, the payload
/// checksum, the post-read re-stat and the atomic publication. Each cache keeps
/// its own fixed-width row codec and structural validation.
/// </summary>
/// <remarks>
/// The header stores the full ordinal archive path. That makes a copied or
/// colliding cache file fail identity validation even when the archive length
/// and timestamp match. The file name still uses the historical truncated path
/// hash so existing cache files are replaced in place rather than orphaned; the
/// stored path is the authoritative identity. Length plus last-write time is a
/// weak change detector, not content identity; a same-length replacement that
/// preserves the timestamp is served as current.
/// </remarks>
internal static class CatalogCacheFile
{
    private const int MaxPathBytes = 4096;
    private const int ChecksumSize = 32;
    private const int MaxCacheBytes = 64 * 1024 * 1024;
    private const int VersionHeaderSize = 10;
    private const int VersionFieldsSize = 8;
    private const int ArchiveHeaderSize = 20;

    public static string DefaultRoot
    {
        get
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local))
            {
                local = Path.GetTempPath();
            }

            return Path.Combine(local, "APTStudio", "cache");
        }
    }

    public static string PathFor(string root, string archivePath, string extension)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(archivePath));
        string name = Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant() + extension;
        return Path.Combine(root, name);
    }

    public static bool TryRead(
        string cachePath,
        string archivePath,
        FileInfo archive,
        ReadOnlySpan<byte> magic,
        uint formatVersion,
        uint parserVersion,
        int recordSize,
        int maxRecords,
        CancellationToken cancellationToken,
        out int count,
        out CachePayload payload)
    {
        count = 0;
        payload = default;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Read the length and bytes from the same open file, not two path lookups.
            // Allow atomic replacement; a reader can finish reading the old envelope.
            using FileStream file = new(cachePath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            long cacheLength = file.Length;
            if (cacheLength > MaxCacheBytes
                || cacheLength < magic.Length + VersionHeaderSize + ArchiveHeaderSize + ChecksumSize)
            {
                return false;
            }

            byte[] bytes = new byte[(int)cacheLength];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1 || file.Length != cacheLength)
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!bytes.AsSpan(0, magic.Length).SequenceEqual(magic))
            {
                return false;
            }

            int at = magic.Length;
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)) != formatVersion
                || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4)) != parserVersion)
            {
                return false;
            }

            at += VersionFieldsSize;
            int pathLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at));
            at += 2;
            if (pathLength > MaxPathBytes || pathLength > bytes.Length - at)
            {
                return false;
            }

            string path = Encoding.UTF8.GetString(bytes, at, pathLength);
            at += pathLength;
            if (!string.Equals(path, archivePath, StringComparison.Ordinal)
                || at > bytes.Length - ArchiveHeaderSize - ChecksumSize)
            {
                return false;
            }

            long length = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(at));
            long ticks = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(at + 8));
            int storedCount = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 16));
            at += ArchiveHeaderSize;
            if (length != archive.Length
                || ticks != archive.LastWriteTimeUtc.Ticks
                || storedCount < 0
                || storedCount > maxRecords)
            {
                return false;
            }

            long payloadLength = (long)storedCount * recordSize;
            if (payloadLength != bytes.Length - at - ChecksumSize)
            {
                return false;
            }

            ReadOnlySpan<byte> data = bytes.AsSpan(at, (int)payloadLength);
            byte[] checksum = SHA256.HashData(data);
            if (!checksum.AsSpan().SequenceEqual(
                bytes.AsSpan(at + (int)payloadLength, ChecksumSize)))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Re-stat after reading so a file replaced during the cache read is
            // not published under the pre-read identity.
            FileInfo current = new(archivePath);
            if (current.Length != archive.Length
                || current.LastWriteTimeUtc != archive.LastWriteTimeUtc)
            {
                return false;
            }

            count = storedCount;
            payload = new CachePayload(bytes, at, (int)payloadLength);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidDataException)
        {
            return false;
        }
    }

    internal static int MaxPayloadBytes(string archivePath, int magicLength)
    {
        int pathLength = Encoding.UTF8.GetByteCount(archivePath);
        return pathLength > MaxPathBytes
            ? 0
            : MaxCacheBytes - magicLength - VersionHeaderSize - pathLength
                - ArchiveHeaderSize - ChecksumSize;
    }

    public static bool TryWrite(
        string cachePath,
        string archivePath,
        FileInfo archive,
        ReadOnlySpan<byte> magic,
        uint formatVersion,
        uint parserVersion,
        int recordSize,
        int count,
        ReadOnlySpan<byte> payload,
        CancellationToken cancellationToken,
        string? gameRoot = null)
    {
        if (count < 0 || (long)count * recordSize != payload.Length)
        {
            throw new InvalidDataException(
                $"Cache payload has {payload.Length} bytes for {count} rows of {recordSize} bytes.");
        }

        byte[] path = Encoding.UTF8.GetBytes(archivePath);
        if (path.Length > MaxPathBytes)
        {
            // The cache is optional; an over-long path simply rescans.
            return false;
        }

        long total = (long)magic.Length + VersionHeaderSize + path.Length
            + ArchiveHeaderSize + payload.Length + ChecksumSize;
        if (payload.Length > MaxPayloadBytes(archivePath, magic.Length))
        {
            return false;
        }

        byte[] bytes = new byte[(int)total];
        magic.CopyTo(bytes);
        int at = magic.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), formatVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 4), parserVersion);
        at += 8;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)path.Length);
        at += 2;
        path.CopyTo(bytes, at);
        at += path.Length;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(at), archive.Length);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(at + 8), archive.LastWriteTimeUtc.Ticks);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at + 16), count);
        at += ArchiveHeaderSize;
        payload.CopyTo(bytes.AsSpan(at));
        at += payload.Length;
        SHA256.HashData(payload).CopyTo(bytes.AsSpan(at));

        cancellationToken.ThrowIfCancellationRequested();
        string? protectedRoot = gameRoot
            ?? FindContainingInstall(archivePath)
            ?? FindContainingInstall(cachePath);
        if (protectedRoot is null)
        {
            AtomicFile.WriteAllBytes(
                cachePath,
                bytes,
                overwrite: true,
                SystemFileOperations.Instance,
                tempNameFactory: null,
                preCommit: null,
                cancellationToken: cancellationToken);
        }
        else
        {
            // Cache writes are product writes too. Go through the same
            // protected-destination contract as exports so a configurable cache
            // root cannot create directories or temp files inside the game.
            // Direct callers that do not pass a profile still get the guard when
            // the source archive identifies its containing installation.
            OutputDestination.Create(protectedRoot, cachePath, overwrite: true)
                .WriteAllBytes(bytes, cancellationToken);
        }

        return true;
    }

    // The public cache helpers also accept a bare archive path. Walking to the
    // containing executable keeps those direct calls inside the same product
    // policy without turning an unrelated temporary folder into a game root.
    private static string? FindContainingInstall(string archivePath)
    {
        try
        {
            DirectoryInfo? directory = new FileInfo(archivePath).Directory;
            while (directory is not null)
            {
                string path = directory.FullName;
                if (File.Exists(Path.Combine(path, "Resonance.exe"))
                    || File.Exists(Path.Combine(path, "APlagueTaleRequiem_x64.exe")))
                {
                    return path;
                }

                directory = directory.Parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException
            or System.Security.SecurityException)
        {
        }

        return null;
    }
}

internal readonly record struct CachePayload(byte[] Bytes, int Offset, int Length)
{
    public ReadOnlySpan<byte> Span => Bytes.AsSpan(Offset, Length);
}
