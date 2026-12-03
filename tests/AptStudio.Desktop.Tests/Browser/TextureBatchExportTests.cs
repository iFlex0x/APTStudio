// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class TextureBatchExportTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "apts-texture-batch-export-" + Guid.NewGuid().ToString("N"));
    private readonly string _sources;
    private readonly string _folder;

    public TextureBatchExportTests()
    {
        _sources = Path.Combine(_root, "sources");
        _folder = Path.Combine(_root, "exports");
        Directory.CreateDirectory(_sources);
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
    public void ChangedAndDeletedItemsFailWithoutAbortingUnchangedItems()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        AssetEntry changed = Entry("changed.dpc", 0x100);
        AssetEntry unchanged = Entry("unchanged.dpc", 0x200);
        AssetEntry deleted = Entry("deleted.dpc", 0x300);
        File.WriteAllBytes(changed.ArchivePath, new byte[9]);
        File.Delete(deleted.ArchivePath);
        string changedTarget = Expected(changed);
        byte[] sentinel = [21, 22, 23];
        File.WriteAllBytes(changedTarget, sentinel);

        TextureBatchExportResult result = TextureBatchExport.Run(
            session,
            _folder,
            [changed, unchanged, deleted],
            progress: null,
            CancellationToken.None);

        Assert.Equal(3, result.Attempted);
        Assert.Equal(1, result.Exported);
        Assert.Equal(2, result.Failed);
        Assert.False(result.Canceled);
        Assert.NotNull(result.FirstFailure);
        Assert.Equal(sentinel, File.ReadAllBytes(changedTarget));
        Assert.True(File.Exists(Expected(unchanged)));
        Assert.False(File.Exists(Expected(deleted)));
        Assert.False(File.Exists(ExpectedSuffix(changed, 2)));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void ChangedItemDoesNotReplaceAnExistingTargetOrCreateASuffix()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        AssetEntry changed = Entry("replace.dpc", 0x400);
        File.WriteAllBytes(changed.ArchivePath, new byte[9]);
        string target = Expected(changed);
        byte[] sentinel = [31, 32, 33];
        File.WriteAllBytes(target, sentinel);

        TextureBatchExportResult result = TextureBatchExport.Run(
            session,
            _folder,
            [changed],
            progress: null,
            CancellationToken.None);

        Assert.Equal(1, result.Attempted);
        Assert.Equal(0, result.Exported);
        Assert.Equal(1, result.Failed);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        Assert.False(File.Exists(ExpectedSuffix(changed, 2)));
        Assert.Single(Directory.EnumerateFiles(_folder, "*.png"));
    }

    [Fact]
    public void DisposedSessionWritesNothing()
    {
        using TemporaryGame game = new();
        GameSession session = Session(game);
        AssetEntry entry = Entry("disposed.dpc", 0x500);
        session.Dispose();

        TextureBatchExportResult result = TextureBatchExport.Run(
            session,
            _folder,
            [entry],
            progress: null,
            CancellationToken.None);

        Assert.Equal(1, result.Attempted);
        Assert.Equal(0, result.Exported);
        Assert.Equal(1, result.Failed);
        Assert.False(result.Canceled);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public void PreCanceledTokenWritesNothing()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        AssetEntry entry = Entry("canceled.dpc", 0x600);
        using CancellationTokenSource cancel = new();
        cancel.Cancel();

        TextureBatchExportResult result = TextureBatchExport.Run(
            session,
            _folder,
            [entry],
            progress: null,
            cancel.Token);

        Assert.True(result.Canceled);
        Assert.Equal(0, result.Attempted);
        Assert.Equal(0, result.Exported);
        Assert.Equal(0, result.Failed);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    public void UnchangedItemExportsExactlyOnce()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        AssetEntry entry = Entry("once.dpc", 0x700);

        TextureBatchExportResult result = TextureBatchExport.Run(
            session,
            _folder,
            [entry],
            progress: null,
            CancellationToken.None);

        Assert.Equal(1, result.Attempted);
        Assert.Equal(1, result.Exported);
        Assert.Equal(0, result.Failed);
        Assert.False(result.Canceled);
        string[] files = Directory.GetFiles(_folder, "*.png");
        string file = Assert.Single(files);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], File.ReadAllBytes(file)[..4]);
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void CancellationFromTheFirstProgressReportStopsBeforeTheSecondItem()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        AssetEntry first = Entry("cancel-first.dpc", 0x800);
        AssetEntry second = Entry("cancel-second.dpc", 0x900);
        using CancellationTokenSource cancel = new();
        InlineProgress progress = new(value =>
        {
            if (value == 1)
            {
                cancel.Cancel();
            }
        });

        TextureBatchExportResult result = TextureBatchExport.Run(
            session,
            _folder,
            [first, second],
            progress,
            cancel.Token);

        Assert.True(result.Canceled);
        Assert.Equal(1, result.Attempted);
        Assert.Equal(1, result.Exported);
        Assert.Equal(0, result.Failed);
        Assert.True(File.Exists(Expected(first)));
        Assert.False(File.Exists(Expected(second)));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    [Fact]
    public void RunLeaseKeepsTheSessionTokenUsableUntilTheRunEnds()
    {
        using TemporaryGame game = new();
        GameSession session = Session(game);
        AssetEntry first = Entry("lease-first.dpc", 0xC00);
        AssetEntry second = Entry("lease-second.dpc", 0xD00);
        bool tokenUsableDuringRun = false;
        InlineProgress progress = new(value =>
        {
            if (value != 1)
            {
                return;
            }

            session.Dispose();
            try
            {
                tokenUsableDuringRun = session.Token.WaitHandle.WaitOne(0);
            }
            catch (ObjectDisposedException)
            {
                tokenUsableDuringRun = false;
            }
        });

        TextureBatchExportResult result = TextureBatchExport.Run(
            session,
            _folder,
            [first, second],
            progress,
            CancellationToken.None);

        Assert.True(
            tokenUsableDuringRun,
            "the run lease did not keep the session token source alive");
        Assert.Equal(1, result.Exported);
        Assert.Equal(1, result.Failed);
        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
    }

    [Fact]
    public void SessionDisposalAfterTheFirstItemFailsTheRemainingItemWithoutWriting()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        AssetEntry first = Entry("dispose-first.dpc", 0xA00);
        AssetEntry second = Entry("dispose-second.dpc", 0xB00);
        InlineProgress progress = new(value =>
        {
            if (value == 1)
            {
                session.Dispose();
            }
        });

        TextureBatchExportResult result = TextureBatchExport.Run(
            session,
            _folder,
            [first, second],
            progress,
            CancellationToken.None);

        Assert.False(result.Canceled);
        Assert.Equal(2, result.Attempted);
        Assert.Equal(1, result.Exported);
        Assert.Equal(1, result.Failed);
        Assert.True(File.Exists(Expected(first)));
        Assert.False(File.Exists(Expected(second)));
        Assert.Empty(Directory.EnumerateFiles(_folder, ".apts-*.tmp"));
    }

    private static GameSession Session(TemporaryGame game) =>
        GameSessionTestData.CreateSession(game.Profile, GameSessionTestData.Catalog([]));

    private AssetEntry Entry(string name, ulong hash)
    {
        string path = Path.Combine(_sources, name);
        File.WriteAllBytes(path, new byte[8]);
        SourceRevision revision = CaptureRevision(path);
        TextureFormat format = TextureFormats.FromKey(0x001B);
        BitmapHead head = new(
            hash,
            0,
            BitmapKind.Flat,
            4,
            4,
            1,
            1,
            BitmapStorage.Raw,
            8,
            12,
            0,
            BitmapHead.LinkHeaderSize,
            0x001B,
            format,
            0);
        DpcEntry row = new(hash, BitmapHead.ClassHash, 0, 0, 8, 0, 8, 0, 0);
        return new AssetEntry(path, path, false, row, head, BodyError: null)
        {
            Revision = revision,
        };
    }

    private string Expected(AssetEntry entry) =>
        Path.Combine(
            _folder,
            $"{Path.GetFileNameWithoutExtension(entry.ArchivePath)}_{entry.NameHash:X16}.png");

    private string ExpectedSuffix(AssetEntry entry, int suffix) =>
        Path.Combine(
            _folder,
            $"{Path.GetFileNameWithoutExtension(entry.ArchivePath)}_" +
            $"{entry.NameHash:X16}_{suffix}.png");

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }

    private sealed class InlineProgress : IProgress<int>
    {
        private readonly Action<int> _report;

        public InlineProgress(Action<int> report)
        {
            _report = report;
        }

        public void Report(int value) => _report(value);
    }
}
