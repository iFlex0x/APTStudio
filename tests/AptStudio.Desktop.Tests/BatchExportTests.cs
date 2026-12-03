// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.IO;
using AptStudio.Core.Textures;

namespace AptStudio.Desktop.Tests;

public sealed class BatchExportTests : IDisposable
{
    private const string Archive = @"C:\game\DATAS\COMMON.DPC";
    private const ulong Hash = 0x141D914EDBC2BBAC;
    private const string BaseName = "COMMON_141D914EDBC2BBAC.png";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "apts-batch-" + Guid.NewGuid().ToString("N"));
    private readonly string _game;
    private readonly string _folder;

    public BatchExportTests()
    {
        _game = Path.Combine(_root, "game");
        _folder = Path.Combine(_root, "exports");
        Directory.CreateDirectory(_game);
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void RacingExportersRetryInsteadOfOverwriting()
    {
        byte[] sentinel = [7, 7, 7];
        string sentinelPath = Path.Combine(_folder, "sentinel.bin");
        File.WriteAllBytes(sentinelPath, sentinel);

        using Barrier named = new(2);
        using ManualResetEventSlim firstCommitted = new(false);
        string? firstPath = null;
        string? secondPath = null;
        Exception? firstError = null;
        Exception? secondError = null;
        int secondRenders = 0;

        Thread first = new(() =>
        {
            try
            {
                firstPath = Write(destination =>
                {
                    // Both exporters name the file before either commits. The
                    // event then orders the writes so the first one wins.
                    Assert.True(
                        named.SignalAndWait(TimeSpan.FromSeconds(10)),
                        "the exporters did not meet at the barrier");
                    return [1, 2, 3];
                });
                firstCommitted.Set();
            }
            catch (Exception ex)
            {
                firstError = ex;
            }
        });

        Thread second = new(() =>
        {
            try
            {
                secondPath = Write(destination =>
                {
                    if (Interlocked.Increment(ref secondRenders) == 1)
                    {
                        Assert.True(
                            named.SignalAndWait(TimeSpan.FromSeconds(10)),
                            "the exporters did not meet at the barrier");
                        Assert.True(
                            firstCommitted.Wait(TimeSpan.FromSeconds(10)),
                            "the first exporter did not commit");
                    }

                    return [4, 5, 6];
                });
            }
            catch (Exception ex)
            {
                secondError = ex;
            }
        });

        first.Start();
        second.Start();
        Assert.True(first.Join(TimeSpan.FromSeconds(30)), "the first exporter did not finish");
        Assert.True(second.Join(TimeSpan.FromSeconds(30)), "the second exporter did not finish");

        Assert.Null(firstError);
        Assert.Null(secondError);
        Assert.Equal(Path.Combine(_folder, BaseName), firstPath);
        Assert.Equal(Path.Combine(_folder, "COMMON_141D914EDBC2BBAC_2.png"), secondPath);
        Assert.Equal(2, secondRenders);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(firstPath!));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(secondPath!));
        Assert.Equal(sentinel, File.ReadAllBytes(sentinelPath));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void FileCreatedAfterNamingIsNotOverwritten()
    {
        string target = Path.Combine(_folder, BaseName);
        int renders = 0;

        string path = Write(destination =>
        {
            renders++;
            if (renders == 1)
            {
                // A second writer commits between Unique and the atomic move.
                File.WriteAllBytes(target, [9, 9, 9]);
            }

            return [1, 2, 3];
        });

        Assert.Equal(2, renders);
        Assert.Equal(Path.Combine(_folder, "COMMON_141D914EDBC2BBAC_2.png"), path);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void CancellationBeforeCommitLeavesNoFile()
    {
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        int renders = 0;

        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = Write(_ =>
            {
                renders++;
                return [1, 2, 3];
            }, cancel.Token);
        });

        Assert.Equal(0, renders);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public void CancellationAfterEncodeLeavesNoFile()
    {
        using CancellationTokenSource cancel = new();
        int renders = 0;

        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = Write(_ =>
            {
                renders++;
                cancel.Cancel();
                return [1, 2, 3];
            }, cancel.Token);
        });

        Assert.Equal(1, renders);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public void MixedIoFailureWithExistingTargetPropagates()
    {
        IOException injected = new("injected storage failure");
        int renders = 0;

        IOException error = Assert.Throws<IOException>(() =>
        {
            _ = Write(destination =>
            {
                renders++;
                // A different writer commits this name after Unique, then the
                // render fails for an unrelated reason. It must not be retried
                // as a name collision.
                File.WriteAllBytes(destination.FullPath, [9, 9, 9]);
                throw injected;
            });
        });

        Assert.Same(injected, error);
        Assert.Equal(1, renders);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(Path.Combine(_folder, BaseName)));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void NonCollisionIoFailurePropagates()
    {
        IOException injected = new("injected disk failure");
        int renders = 0;

        IOException error = Assert.Throws<IOException>(() =>
        {
            _ = Write(_ =>
            {
                renders++;
                throw injected;
            });
        });

        Assert.Same(injected, error);
        Assert.Equal(1, renders);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public void RenderFailureDoesNotRetry()
    {
        InvalidDataException injected = new("not a texture");
        int renders = 0;

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
        {
            _ = Write(_ =>
            {
                renders++;
                throw injected;
            });
        });

        Assert.Same(injected, error);
        Assert.Equal(1, renders);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public void StopsAfterTheAttemptLimit()
    {
        int renders = 0;

        IOException error = Assert.Throws<IOException>(() =>
        {
            _ = Write(destination =>
            {
                renders++;
                File.WriteAllBytes(destination.FullPath, [9]);
                return [1, 2, 3];
            });
        });

        Assert.Equal(BatchExport.MaxAttempts, renders);
        Assert.Contains("free export name", error.Message);
        Assert.Equal(
            BatchExport.MaxAttempts,
            Directory.EnumerateFiles(_folder, "*.png").Count());
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void CallerOwnedWriteCommitsThroughTheSharedAtomicPath()
    {
        int calls = 0;

        string path = WritePrepared(destination =>
        {
            calls++;
            destination.WriteAllBytes([1, 2, 3]);
        });

        Assert.Equal(1, calls);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void CallerOwnedWriteRetriesNameCollisionWithoutOverwrite()
    {
        string target = Path.Combine(_folder, BaseName);
        int calls = 0;

        string path = WritePrepared(destination =>
        {
            if (++calls == 1)
            {
                File.WriteAllBytes(target, [9, 9, 9]);
            }

            destination.WriteAllBytes([1, 2, 3]);
        });

        Assert.Equal(2, calls);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Equal(Path.Combine(_folder, "COMMON_141D914EDBC2BBAC_2.png"), path);
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void ProductEncodeHonorsDestinationOverwrite()
    {
        TextureEntry texture = Texture();
        string existing = Path.Combine(_folder, BaseName);
        File.WriteAllBytes(existing, [9, 9, 9]);

        string path = Write(_ => TextureExport.EncodePng(texture));

        Assert.Equal(Path.Combine(_folder, "COMMON_141D914EDBC2BBAC_2.png"), path);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(existing));
        using Bitmap bitmap = new(path);
        Assert.Equal(4, bitmap.Width);
        Assert.Equal(4, bitmap.Height);
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void CommitRevalidationBeforeTempCreationLeavesNoFile()
    {
        IOException injected = new("source changed before temp");
        int checks = 0;

        IOException error = Assert.Throws<IOException>(() => Write(
            _ => [1, 2, 3],
            beforeCommit: () =>
            {
                if (++checks == 1)
                {
                    throw injected;
                }
            }));

        Assert.Same(injected, error);
        Assert.Equal(1, checks);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public void CommitRevalidationAfterTempWriteLeavesTheSelectedDestinationAbsent()
    {
        string target = Path.Combine(_folder, BaseName);
        IOException injected = new("source changed after temp");
        int checks = 0;

        IOException error = Assert.Throws<IOException>(() => Write(
            _ => [1, 2, 3],
            beforeCommit: () =>
            {
                if (++checks == 2)
                {
                    throw injected;
                }
            }));

        Assert.Same(injected, error);
        Assert.Equal(2, checks);
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(Path.Combine(_folder, "COMMON_141D914EDBC2BBAC_2.png")));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public void CommitAuthorityRefusalPreservesTheRacingTargetAndCleansTheTemp()
    {
        string target = Path.Combine(_folder, BaseName);
        byte[] sentinel = [9, 9, 9];

        IOException error = Assert.Throws<IOException>(() => Write(
            _ =>
            {
                // A different writer commits the named target after Unique checked it.
                File.WriteAllBytes(target, sentinel);
                return [1, 2, 3];
            },
            beforeMove: () => throw new IOException("commit authority refused")));

        Assert.Equal("commit authority refused", error.Message);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.False(File.Exists(Path.Combine(_folder, "COMMON_141D914EDBC2BBAC_2.png")));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void CommitSourceMutationAfterTempWriteLeavesTheSelectedDestinationAbsent()
    {
        TextureEntry texture = TextureWithRevision("commit-source.bin");
        int checks = 0;

        IOException error = Assert.ThrowsAny<IOException>(() => Write(
            _ => TextureExport.EncodePng(texture),
            beforeCommit: () =>
            {
                if (++checks == 2)
                {
                    File.WriteAllBytes(texture.ArchivePath, new byte[40]);
                    TextureSource.RequireCurrent(texture);
                }
            }));

        Assert.Contains("changed", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, checks);
        Assert.False(File.Exists(Path.Combine(_folder, BaseName)));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    private string Write(
        Func<OutputDestination, byte[]> render,
        CancellationToken cancellationToken = default,
        Action? beforeCommit = null,
        Func<IDisposable?>? beforeMove = null) =>
        BatchExport.Write(
            _game,
            _folder,
            Archive,
            Hash,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            destination =>
            {
                byte[] bytes = render(destination);
                cancellationToken.ThrowIfCancellationRequested();
                destination.WriteAllBytes(
                    bytes, beforeCommit, cancellationToken, beforeMove);
            },
            cancellationToken);

    private string WritePrepared(Action<OutputDestination> write) =>
        BatchExport.Write(
            _game,
            _folder,
            Archive,
            Hash,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            write,
            CancellationToken.None);

    private TextureEntry Texture() => EntryFor(WriteSource("texture.bin"), revision: null);

    private TextureEntry TextureWithRevision(string name)
    {
        string path = WriteSource(name);
        return EntryFor(path, CaptureRevision(path));
    }

    private string WriteSource(string name)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllBytes(path, new byte[8]);
        return path;
    }

    private static TextureEntry EntryFor(string path, SourceRevision? revision)
    {
        BitmapHead head = new(
            0x1111,
            0x2222,
            BitmapKind.Flat,
            4,
            4,
            1,
            1,
            BitmapStorage.Raw,
            8,
            8,
            0,
            0,
            0x001B,
            TextureFormats.FromKey(0x001B),
            0);
        DpcEntry row = new(0x1111, BitmapHead.ClassHash, 0x3333, 0, 8, 0, 8, 0, 0);
        return new TextureEntry(path, row, head) { Revision = revision };
    }

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }
}
