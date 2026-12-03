// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Assets;
using AptStudio.Core.Containers;
using AptStudio.Core.Games;
using AptStudio.Core.Textures;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class TextureExportJobTests
{
    private static readonly TimeSpan JobTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ExportWritesPngBytesAndLeavesNoTemp()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        byte[] expected = TextureExport.EncodePng(texture);
        using TemporaryOutputFolder output = new();
        string target = output.File("export.png");
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);

        TextureExportResult result = await TextureExportJob.RunAsync(
            Selection(session, texture), destination).WaitAsync(JobTimeout);

        Assert.Equal(TextureExportKind.Exported, result.Kind);
        Assert.Equal(destination.FullPath, result.Path);
        Assert.False(result.RevisionUnavailable);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], File.ReadAllBytes(target)[..4]);
        Assert.Equal(expected, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task SingleExportMatchesBatchExportBytes()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder single = new();
        using TemporaryOutputFolder batch = new();
        string singleTarget = single.File("single.png");

        TextureExportResult result = await TextureExportJob.RunAsync(
            Selection(session, texture),
            OutputDestination.Create(session.Profile.Root, singleTarget, overwrite: true))
            .WaitAsync(JobTimeout);

        TextureBatchExportResult batchResult = TextureBatchExport.Run(
            session, batch.Folder, [Asset(texture)], progress: null, CancellationToken.None);

        Assert.Equal(TextureExportKind.Exported, result.Kind);
        Assert.Equal(1, batchResult.Attempted);
        Assert.Equal(1, batchResult.Exported);
        Assert.Equal(0, batchResult.Failed);
        string batchFile = Assert.Single(Directory.GetFiles(batch.Folder, "*.png"));
        Assert.Equal(File.ReadAllBytes(singleTarget), File.ReadAllBytes(batchFile));
        AssertNoTemp(batch.Folder);
    }

    [Fact]
    public async Task TargetStaysUntilCommit()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        byte[] expected = TextureExport.EncodePng(texture);
        using TemporaryOutputFolder output = new();
        string target = output.File("keep.png");
        byte[] sentinel = [21, 22, 23];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        byte[]? seenBeforeMove = null;

        TextureExportResult result = await TextureExportJob.RunAsync(
            Selection(session, texture),
            destination,
            stage =>
            {
                if (stage == TextureExportStage.AfterTempWritten)
                {
                    seenBeforeMove = File.ReadAllBytes(target);
                }
            }).WaitAsync(JobTimeout);

        Assert.Equal(TextureExportKind.Exported, result.Kind);
        Assert.Equal(sentinel, seenBeforeMove);
        Assert.Equal(expected, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task ChangedSourcePreservesTarget()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder output = new();
        string target = output.File("changed.png");
        byte[] sentinel = [31, 32, 33];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        file.Resize(9);

        await Assert.ThrowsAnyAsync<IOException>(
            () => TextureExportJob.RunAsync(Selection(session, texture), destination)
                .WaitAsync(JobTimeout));

        Assert.Equal(sentinel, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task DeletedSourcePreservesTarget()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder output = new();
        string target = output.File("deleted.png");
        byte[] sentinel = [41, 42, 43];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        file.Delete();

        await Assert.ThrowsAnyAsync<IOException>(
            () => TextureExportJob.RunAsync(Selection(session, texture), destination)
                .WaitAsync(JobTimeout));

        Assert.Equal(sentinel, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task SourceChangedAfterEncodeFailsBeforeCommitAndPreservesTarget()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder output = new();
        string target = output.File("source-race.png");
        byte[] sentinel = [91, 92, 93];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        bool beforeCommitReached = false;

        Task<TextureExportResult> job = TextureExportJob.RunAsync(
            Selection(session, texture),
            destination,
            stage =>
            {
                if (stage == TextureExportStage.AfterTempWritten)
                {
                    // Change the source after the PNG was written to the temp but before
                    // the final source check and commit.
                    file.Resize(9);
                }
                else if (stage == TextureExportStage.BeforeCommit)
                {
                    beforeCommitReached = true;
                }
            });

        await Assert.ThrowsAnyAsync<IOException>(
            () => job.WaitAsync(JobTimeout));

        Assert.True(beforeCommitReached, "the before-commit check was not reached");
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task PreCanceledTokenWritesNothing()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder output = new();
        string target = output.File("canceled.png");
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        using CancellationTokenSource cancel = new();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => TextureExportJob.RunAsync(
                Selection(session, texture), destination, cancel.Token)
                .WaitAsync(JobTimeout));

        Assert.False(File.Exists(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task MidFlightCancellationBeforePermitWritesNothing()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder output = new();
        string target = output.File("mid-canceled.png");
        byte[] sentinel = [51, 52, 53];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        using CancellationTokenSource cancel = new();

        Task<TextureExportResult> job = TextureExportJob.RunAsync(
            Selection(session, texture),
            destination,
            stage =>
            {
                if (stage == TextureExportStage.AfterTempWritten)
                {
                    cancel.Cancel();
                }
            },
            cancel.Token).WaitAsync(JobTimeout);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task CancellationAfterPermitStillCommits()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        byte[] expected = TextureExport.EncodePng(texture);
        using TemporaryOutputFolder output = new();
        string target = output.File("permit-canceled.png");
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        using CancellationTokenSource cancel = new();
        bool canceled = false;

        TextureExportResult result = await TextureExportJob.RunAsync(
            Selection(session, texture),
            destination,
            stage =>
            {
                if (stage == TextureExportStage.CommitGranted)
                {
                    canceled = true;
                    cancel.Cancel();
                }
            },
            cancel.Token).WaitAsync(JobTimeout);

        // The permit is one-way: cancellation after the grant cannot revoke the move.
        Assert.True(canceled, "the commit grant stage was not reached");
        Assert.Equal(TextureExportKind.Exported, result.Kind);
        Assert.Equal(expected, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task DisposedSessionReturnsSessionClosedWithoutOutput()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder output = new();
        string target = output.File("closed.png");
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        TextureExportSelection selection = Selection(session, texture);
        session.Dispose();

        TextureExportResult result = await TextureExportJob.RunAsync(
            selection, destination).WaitAsync(JobTimeout);

        Assert.Equal(TextureExportKind.SessionClosed, result.Kind);
        Assert.Equal(destination.FullPath, result.Path);
        Assert.False(File.Exists(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task DisposeAfterTempWrittenFailsWithoutReplacingTarget()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder output = new();
        string target = output.File("dispose.png");
        byte[] sentinel = [61, 62, 63];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);

        Task<TextureExportResult> job = TextureExportJob.RunAsync(
            Selection(session, texture),
            destination,
            stage =>
            {
                if (stage == TextureExportStage.AfterTempWritten)
                {
                    session.Dispose();
                }
            }).WaitAsync(JobTimeout);

        await Assert.ThrowsAsync<IOException>(() => job);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);

        // The job released the lease; the disposed session's last lifetime reference is gone.
        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
    }

    [Fact]
    public async Task DisposeBeforeMoveFailsWithoutReplacingTarget()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder output = new();
        string target = output.File("dispose-move.png");
        byte[] sentinel = [71, 72, 73];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);

        Task<TextureExportResult> job = TextureExportJob.RunAsync(
            Selection(session, texture),
            destination,
            stage =>
            {
                if (stage == TextureExportStage.BeforeMove)
                {
                    session.Dispose();
                }
            }).WaitAsync(JobTimeout);

        await Assert.ThrowsAsync<IOException>(() => job);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
        Assert.Throws<ObjectDisposedException>(() => _ = session.Token.WaitHandle);
    }

    [Fact]
    public async Task GrantedPermitLetsMoveFinishAndDisposeWaits()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        byte[] expected = TextureExport.EncodePng(texture);
        using TemporaryOutputFolder output = new();
        string target = output.File("permit.png");
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        using ManualResetEventSlim granted = new(false);
        using ManualResetEventSlim release = new(false);

        Task<TextureExportResult> job = TextureExportJob.RunAsync(
            Selection(session, texture),
            destination,
            stage =>
            {
                if (stage != TextureExportStage.CommitGranted)
                {
                    return;
                }

                granted.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("the commit gate was not released");
                }
            });

        Assert.True(
            granted.Wait(JobTimeout),
            "the commit permit was not granted");
        Task dispose = Task.Run(session.Dispose);
        try
        {
            Assert.True(
                SpinWait.SpinUntil(() => session.IsDisposed, JobTimeout),
                "dispose did not publish its disposed state");

            // A negative wait: Dispose must stay blocked while the granted permit is held.
            Assert.False(
                SpinWait.SpinUntil(
                    () => dispose.IsCompleted,
                    TimeSpan.FromSeconds(1)),
                "Dispose returned while the granted permit was still held");
        }
        finally
        {
            release.Set();
        }

        TextureExportResult result = await job.WaitAsync(JobTimeout);
        await dispose.WaitAsync(JobTimeout);

        Assert.Equal(TextureExportKind.Exported, result.Kind);
        Assert.True(session.IsDisposed);
        Assert.False(session.TryBeginCommit(out GameSessionCommit? refused));
        Assert.Null(refused);
        Assert.Equal(expected, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
    }

    [Fact]
    public async Task FailedMoveReleasesTheCommitPermit()
    {
        using TemporaryGame game = new();
        using GameSession session = Session(game);
        using TemporaryTexture file = new(8);
        TextureEntry texture = Entry(file.Path, CaptureRevision(file.Path));
        using TemporaryOutputFolder output = new();
        string target = output.File("locked.png");
        byte[] sentinel = [81, 82, 83];
        File.WriteAllBytes(target, sentinel);
        OutputDestination destination = OutputDestination.Create(
            session.Profile.Root, target, overwrite: true);
        bool granted = false;

        using (FileStream held = new(
            target, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Task<TextureExportResult> job = TextureExportJob.RunAsync(
                Selection(session, texture),
                destination,
                stage =>
                {
                    if (stage == TextureExportStage.CommitGranted)
                    {
                        granted = true;
                    }
                });
            Exception? failure = await Record.ExceptionAsync(
                () => job.WaitAsync(JobTimeout));
            Assert.NotNull(failure);
            Assert.True(
                failure is IOException or UnauthorizedAccessException,
                $"the move failed with an unexpected exception: {failure.GetType().FullName}");
        }

        Assert.True(granted, "the move failed before the commit permit was granted");

        // AtomicFile releases the authority after a failed move; otherwise this Dispose hangs.
        Task dispose = Task.Run(session.Dispose);
        await dispose.WaitAsync(JobTimeout);

        Assert.Equal(sentinel, File.ReadAllBytes(target));
        AssertNoTemp(output.Folder);
    }

    private static GameSession Session(TemporaryGame game) =>
        GameSessionTestData.CreateSession(game.Profile, GameSessionTestData.Catalog([]));

    private static TextureExportSelection Selection(GameSession session, TextureEntry texture) =>
        TextureExportSelection.Capture(session, Occurrence(texture), texture);

    private static TextureOccurrence Occurrence(TextureEntry entry) =>
        new(
            0,
            entry.ArchivePath,
            entry.ArchivePath,
            entry.Row.BodyOffset,
            entry.Head,
            entry.Revision);

    private static TextureEntry Entry(string path, SourceRevision? revision) =>
        new(path, Row(), Head()) { Revision = revision };

    private static AssetEntry Asset(TextureEntry texture) =>
        new(
            texture.ArchivePath,
            texture.ArchivePath,
            false,
            texture.Row,
            texture.Head,
            BodyError: null)
        {
            Revision = texture.Revision,
        };

    private static SourceRevision CaptureRevision(string path)
    {
        using FileStream stream = new(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(SourceRevision.TryCapture(stream, path, out SourceRevision revision));
        return revision;
    }

    private static DpcEntry Row() =>
        new(0x1111, BitmapHead.ClassHash, 0, 0, 8, 0, 8, 0, 0);

    private static BitmapHead Head()
    {
        TextureFormat format = TextureFormats.FromKey(0x001B);
        return new BitmapHead(
            0x1111,
            0x2222,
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
    }

    private static void AssertNoTemp(string folder) =>
        Assert.Empty(Directory.EnumerateFiles(folder, ".apts-*.tmp"));

    private sealed class TemporaryTexture : IDisposable
    {
        private readonly string _directory;

        public TemporaryTexture(int length)
        {
            _directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "aptstudio-export-job",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Path = System.IO.Path.Combine(_directory, "body.dpc");
            File.WriteAllBytes(Path, new byte[length]);
        }

        public string Path { get; }

        public void Resize(int length) => File.WriteAllBytes(Path, new byte[length]);

        public void Delete() => File.Delete(Path);

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class TemporaryOutputFolder : IDisposable
    {
        private readonly string _directory;

        public TemporaryOutputFolder()
        {
            _directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "aptstudio-export-job-out",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public string Folder => _directory;

        public string File(string name) => System.IO.Path.Combine(_directory, name);

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
