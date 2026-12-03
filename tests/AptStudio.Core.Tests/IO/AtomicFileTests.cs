// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.IO;

namespace AptStudio.Core.Tests.IO;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "apts-atomic-" + Guid.NewGuid().ToString("N"));

    public AtomicFileTests() => Directory.CreateDirectory(_root);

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
    public void WriteFailureAndDeleteFailurePreserveTheWriteException()
    {
        string target = Path.Combine(_root, "out.bin");
        FaultInjectingFileOperations operations = new()
        {
            FailWrite = true,
            DeleteFailure = new IOException("injected delete failure"),
        };

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: true, operations));

        Assert.Equal("injected write failure", error.Message);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.False(File.Exists(target));
        Assert.True(
            File.Exists(operations.TempPath),
            "the injected delete failure should leave the temp file behind.");
    }

    [Fact]
    public void MoveFailureAndDeleteFailurePreserveTheMoveException()
    {
        string target = Path.Combine(_root, "out.bin");
        FaultInjectingFileOperations operations = new()
        {
            FailMove = true,
            DeleteFailure = new IOException("injected delete failure"),
        };

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: true, operations));

        Assert.Equal("injected move failure", error.Message);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.False(File.Exists(target));
        Assert.True(
            File.Exists(operations.TempPath),
            "the injected delete failure should leave the temp file behind.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnexpectedDeleteFailureDoesNotMaskThePrimaryException(bool failWrite)
    {
        string target = Path.Combine(_root, "out.bin");
        FaultInjectingFileOperations operations = new()
        {
            FailWrite = failWrite,
            FailMove = !failWrite,
            DeleteFailure = new InvalidOperationException("injected delete failure"),
        };

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: true, operations));

        Assert.Equal(
            failWrite ? "injected write failure" : "injected move failure",
            error.Message);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.False(File.Exists(target));
        Assert.True(
            File.Exists(operations.TempPath),
            "the unexpected delete failure should leave the temp file behind.");
    }

    [Fact]
    public void NoOverwriteRefusesExistingTargetAtomically()
    {
        string target = Path.Combine(_root, "out.bin");
        File.WriteAllBytes(target, [9, 9, 9]);
        FaultInjectingFileOperations operations = new();

        AtomicFileCollisionException error = Assert.Throws<AtomicFileCollisionException>(
            () => AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: false, operations));

        Assert.Equal(target, error.TargetPath);
        Assert.IsType<IOException>(error.InnerException);
        Assert.False(operations.OverwriteRequested);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
    }

    [Fact]
    public void NoOverwriteRefusesATargetCreatedAfterTheFinalCheck()
    {
        string target = Path.Combine(_root, "out.bin");
        FaultInjectingFileOperations operations = new();

        AtomicFileCollisionException error = Assert.Throws<AtomicFileCollisionException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: false,
                operations,
                beforeMove: () =>
                {
                    File.WriteAllBytes(target, [9, 9, 9]);
                    return new DisposeProbe(() => { });
                }));

        Assert.Equal(target, error.TargetPath);
        Assert.False(operations.OverwriteRequested);
        Assert.Equal(1, operations.MoveAttempts);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
    }

    [Fact]
    public void UnrelatedMoveFailureIsNotConvertedToACollision()
    {
        string target = Path.Combine(_root, "out.bin");
        File.WriteAllBytes(target, [9, 9, 9]);
        FaultInjectingFileOperations operations = new() { FailMove = true };

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: false, operations));

        Assert.Equal("injected move failure", error.Message);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
    }

    [Fact]
    public void CollisionCleanupFailurePreservesTheCollision()
    {
        string target = Path.Combine(_root, "out.bin");
        File.WriteAllBytes(target, [9, 9, 9]);
        FaultInjectingFileOperations operations = new()
        {
            DeleteFailure = new IOException("injected delete failure"),
        };

        AtomicFileCollisionException error = Assert.Throws<AtomicFileCollisionException>(
            () => AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: false, operations));

        Assert.Equal(target, error.TargetPath);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.True(
            File.Exists(operations.TempPath),
            "the injected delete failure should leave the temp file behind.");
    }

    [Fact]
    public void ExplicitOverwriteReplacesExistingTarget()
    {
        string target = Path.Combine(_root, "out.bin");
        File.WriteAllBytes(target, [9, 9, 9]);

        AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: true);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
    }

    [Fact]
    public void DefaultWriteKeepsOverwritingExistingTarget()
    {
        string target = Path.Combine(_root, "out.bin");
        File.WriteAllBytes(target, [9, 9, 9]);

        AtomicFile.WriteAllBytes(target, [1, 2, 3]);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
    }

    [Fact]
    public void SuccessCreatesTheDirectoryAndLeavesNoTempFile()
    {
        string target = Path.Combine(_root, "nested", "out.bin");

        AtomicFile.WriteAllBytes(target, [1, 2, 3]);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void TempCandidateCollisionRetriesAndPreservesExistingFile()
    {
        string target = Path.Combine(_root, "out.bin");
        string candidate = Path.Combine(_root, ".apts-candidate.tmp");
        string owned = Path.Combine(_root, ".apts-owned.tmp");
        File.WriteAllBytes(candidate, [9, 9, 9]);
        FaultInjectingFileOperations operations = new();
        string[] names = [".apts-candidate.tmp", ".apts-owned.tmp"];

        AtomicFile.WriteAllBytes(
            target,
            [1, 2, 3],
            overwrite: true,
            operations,
            attempt => names[attempt]);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        Assert.Equal([9, 9, 9], File.ReadAllBytes(candidate));
        Assert.False(File.Exists(owned));
        Assert.Equal(2, operations.CreateAttempts);
        Assert.Equal(0, operations.DeleteAttempts);
    }

    [Fact]
    public void TempCollisionExhaustionDoesNotDeleteUnownedFile()
    {
        string target = Path.Combine(_root, "out.bin");
        string candidate = Path.Combine(_root, ".apts-candidate.tmp");
        File.WriteAllBytes(candidate, [9, 9, 9]);
        FaultInjectingFileOperations operations = new();

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: true,
                operations,
                _ => ".apts-candidate.tmp"));

        Assert.Equal(8, operations.CreateAttempts);
        Assert.Equal(0, operations.DeleteAttempts);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(candidate));
        Assert.False(File.Exists(target));
        Assert.IsType<IOException>(error);
    }

    [Fact]
    public void WriteFailureCleansOwnedTempOnly()
    {
        string target = Path.Combine(_root, "out.bin");
        string candidate = Path.Combine(_root, ".apts-candidate.tmp");
        string owned = Path.Combine(_root, ".apts-owned.tmp");
        File.WriteAllBytes(candidate, [9, 9, 9]);
        FaultInjectingFileOperations operations = new() { FailWrite = true };
        string[] names = [".apts-candidate.tmp", ".apts-owned.tmp"];

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: true,
                operations,
                attempt => names[attempt]));

        Assert.Equal("injected write failure", error.Message);
        Assert.Equal(owned, operations.TempPath);
        Assert.Equal(2, operations.CreateAttempts);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.Equal([owned], operations.DeletedPaths);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(candidate));
        Assert.False(File.Exists(owned));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void MoveFailureCleansOwnedTempOnly()
    {
        string target = Path.Combine(_root, "out.bin");
        string candidate = Path.Combine(_root, ".apts-candidate.tmp");
        string owned = Path.Combine(_root, ".apts-owned.tmp");
        File.WriteAllBytes(candidate, [9, 9, 9]);
        FaultInjectingFileOperations operations = new() { FailMove = true };
        string[] names = [".apts-candidate.tmp", ".apts-owned.tmp"];

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: true,
                operations,
                attempt => names[attempt]));

        Assert.Equal("injected move failure", error.Message);
        Assert.Equal(owned, operations.TempPath);
        Assert.Equal(2, operations.CreateAttempts);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.Equal([owned], operations.DeletedPaths);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(candidate));
        Assert.False(File.Exists(owned));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void CleanupOutOfMemoryPreservesWriteFailureAndRecordsIt()
    {
        string target = Path.Combine(_root, "out.bin");
        OutOfMemoryException cleanupFailure = new("injected delete failure");
        FaultInjectingFileOperations operations = new()
        {
            FailWrite = true,
            DeleteFailure = cleanupFailure,
        };

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: true, operations));

        Assert.Equal("injected write failure", error.Message);
        Assert.Same(cleanupFailure, error.Data["AtomicFileCleanup"]);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.True(
            File.Exists(operations.TempPath),
            "the failed cleanup should leave the owned temp behind.");
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void StreamDisposeOutOfMemoryPreservesWriteFailureAndRecordsIt()
    {
        string target = Path.Combine(_root, "out.bin");
        OutOfMemoryException cleanupFailure = new("injected dispose failure");
        FaultInjectingFileOperations operations = new()
        {
            FailWrite = true,
            StreamDisposeFailure = cleanupFailure,
        };

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: true, operations));

        Assert.Equal("injected write failure", error.Message);
        Assert.Same(cleanupFailure, error.Data["AtomicFileCleanup"]);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.False(File.Exists(operations.TempPath));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void PreCommitValidationFailureCleansTempAndThrows()
    {
        string target = Path.Combine(_root, "out.bin");
        string temp = Path.Combine(_root, ".apts-validated.tmp");
        FaultInjectingFileOperations operations = new();
        int validationCalls = 0;
        bool tempExistedDuringValidation = false;

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: true,
                operations,
                _ => ".apts-validated.tmp",
                () =>
                {
                    validationCalls++;
                    if (validationCalls == 2)
                    {
                        tempExistedDuringValidation = File.Exists(temp);
                        throw new InvalidOperationException("injected validation failure");
                    }
                }));

        Assert.Equal("injected validation failure", error.Message);
        Assert.True(tempExistedDuringValidation);
        Assert.Equal(2, validationCalls);
        Assert.Equal(temp, operations.TempPath);
        Assert.Equal(1, operations.CreateAttempts);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.Equal([temp], operations.DeletedPaths);
        Assert.False(File.Exists(temp));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void CancellationBeforeCommitCleansTempAndThrows()
    {
        string target = Path.Combine(_root, "out.bin");
        string temp = Path.Combine(_root, ".apts-cancelled.tmp");
        FaultInjectingFileOperations operations = new();
        using CancellationTokenSource cancellation = new();
        int validationCalls = 0;
        int beforeMoveCalls = 0;

        OperationCanceledException error = Assert.Throws<OperationCanceledException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: true,
                operations,
                _ => ".apts-cancelled.tmp",
                () =>
                {
                    validationCalls++;
                    if (validationCalls == 2)
                    {
                        cancellation.Cancel();
                    }
                },
                cancellation.Token,
                beforeMove: () =>
                {
                    beforeMoveCalls++;
                    return null;
                }));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(2, validationCalls);
        Assert.Equal(0, beforeMoveCalls);
        Assert.Equal(temp, operations.TempPath);
        Assert.Equal(1, operations.CreateAttempts);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.Equal([temp], operations.DeletedPaths);
        Assert.False(File.Exists(temp));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void CancellationAfterTempCreationCleansOwnedTemp()
    {
        string target = Path.Combine(_root, "out.bin");
        string temp = Path.Combine(_root, ".apts-pre-write.tmp");
        using CancellationTokenSource cancellation = new();
        FaultInjectingFileOperations operations = new() { AfterCreateNew = cancellation.Cancel };

        OperationCanceledException error = Assert.Throws<OperationCanceledException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: true,
                operations,
                _ => ".apts-pre-write.tmp",
                cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, operations.CreateAttempts);
        Assert.Equal(temp, operations.TempPath);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.Equal([temp], operations.DeletedPaths);
        Assert.False(File.Exists(temp));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void LongFinalNameUsesShortTempAndCommits()
    {
        string target = Path.Combine(_root, new string('a', 240) + ".bin");
        FaultInjectingFileOperations operations = new();

        AtomicFile.WriteAllBytes(target, [1, 2, 3], overwrite: true, operations);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
        Assert.Equal(_root, Path.GetDirectoryName(operations.TempPath));
        string tempName = Path.GetFileName(operations.TempPath)
            ?? throw new InvalidOperationException("the temp path should have a file name.");
        Assert.Matches(@"^\.apts-[0-9a-f]{32}\.tmp$", tempName);
    }

    [Fact]
    public void CancellationAfterMoveCannotUndoCommit()
    {
        string target = Path.Combine(_root, "out.bin");
        using CancellationTokenSource cancellation = new();
        FaultInjectingFileOperations operations = new() { AfterMove = cancellation.Cancel };

        AtomicFile.WriteAllBytes(
            target,
            [1, 2, 3],
            overwrite: true,
            operations,
            _ => ".apts-committed.tmp",
            cancellationToken: cancellation.Token);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
    }

    [Fact]
    public void BeforeMoveRunsAfterTheFinalCheckAndBeforeTheMove()
    {
        string target = Path.Combine(_root, "out.bin");
        List<string> order = [];
        int preCommitCalls = 0;
        FaultInjectingFileOperations operations = new()
        {
            AfterMove = () => order.Add("move"),
        };

        AtomicFile.WriteAllBytes(
            target,
            [1, 2, 3],
            overwrite: true,
            operations,
            preCommit: () =>
            {
                preCommitCalls++;
                order.Add($"preCommit{preCommitCalls}");
            },
            beforeMove: () =>
            {
                order.Add("authorize");
                return new DisposeProbe(() => order.Add("release"));
            });

        Assert.Equal(
            ["preCommit1", "preCommit2", "authorize", "move", "release"],
            order);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
    }

    [Fact]
    public void BeforeMoveNullReturnIsAProgrammingError()
    {
        string target = Path.Combine(_root, "out.bin");
        File.WriteAllBytes(target, [9, 9, 9]);
        FaultInjectingFileOperations operations = new();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: true,
                operations,
                beforeMove: () => null));

        Assert.Contains("returned no authority", error.Message, StringComparison.Ordinal);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.False(File.Exists(operations.TempPath));
    }

    [Fact]
    public void CancellationAfterTheMoveAuthorityIsGrantedStillCommits()
    {
        string target = Path.Combine(_root, "out.bin");
        using CancellationTokenSource cancellation = new();
        FaultInjectingFileOperations operations = new();

        AtomicFile.WriteAllBytes(
            target,
            [1, 2, 3],
            overwrite: true,
            operations,
            cancellationToken: cancellation.Token,
            beforeMove: () =>
            {
                // The authority is granted after the final cancellation check, so a
                // cancellation from this point on cannot revoke the move.
                cancellation.Cancel();
                return new DisposeProbe(() => { });
            });

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
    }

    [Fact]
    public void BeforeMoveRefusalPreservesTheTargetAndCleansTheTemp()
    {
        string target = Path.Combine(_root, "out.bin");
        File.WriteAllBytes(target, [9, 9, 9]);
        FaultInjectingFileOperations operations = new();

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: true,
                operations,
                beforeMove: () => throw new IOException("commit authority refused")));

        Assert.Equal("commit authority refused", error.Message);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.False(File.Exists(operations.TempPath));
    }

    [Fact]
    public void BeforeMoveAuthorityIsReleasedWhenTheMoveFails()
    {
        string target = Path.Combine(_root, "out.bin");
        bool released = false;
        FaultInjectingFileOperations operations = new() { FailMove = true };

        Assert.Throws<IOException>(
            () => AtomicFile.WriteAllBytes(
                target,
                [1, 2, 3],
                overwrite: true,
                operations,
                beforeMove: () => new DisposeProbe(() => released = true)));

        Assert.True(released, "the commit authority leaked after a failed move");
        Assert.False(File.Exists(target));
        Assert.Equal(1, operations.DeleteAttempts);
    }

    [Fact]
    public void StreamWriteCommitsTheCompleteFile()
    {
        string target = Path.Combine(_root, "stream.bin");
        FaultInjectingFileOperations operations = new();

        AtomicFile.Write(
            target,
            stream =>
            {
                stream.Write([1, 2, 3, 4]);
                stream.Flush();
            },
            overwrite: true,
            operations);

        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
        Assert.Equal(0, operations.DeleteAttempts);
    }

    [Fact]
    public void StreamWriterFailurePreservesTheTargetAndDeletesTheOwnedTemp()
    {
        string target = Path.Combine(_root, "stream-failure.bin");
        File.WriteAllBytes(target, [9, 9, 9]);
        FaultInjectingFileOperations operations = new();

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.Write(
                target,
                stream =>
                {
                    stream.Write([1, 2, 3]);
                    throw new IOException("injected stream failure");
                },
                overwrite: true,
                operations));

        Assert.Equal("injected stream failure", error.Message);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.False(File.Exists(operations.TempPath));
    }

    [Fact]
    public void StreamWriterDeleteFailurePreservesThePrimaryException()
    {
        string target = Path.Combine(_root, "stream-cleanup.bin");
        OutOfMemoryException cleanupFailure = new("injected delete failure");
        FaultInjectingFileOperations operations = new() { DeleteFailure = cleanupFailure };

        IOException error = Assert.Throws<IOException>(
            () => AtomicFile.Write(
                target,
                _ => throw new IOException("injected stream failure"),
                overwrite: true,
                operations));

        Assert.Equal("injected stream failure", error.Message);
        Assert.Same(cleanupFailure, error.Data["AtomicFileCleanup"]);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.True(
            File.Exists(operations.TempPath),
            "the failed cleanup should leave the owned temp behind.");
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void StreamCancellationBeforeTempCreationDoesNotInvokeTheWriter()
    {
        string target = Path.Combine(_root, "stream-before-temp.bin");
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        FaultInjectingFileOperations operations = new();
        int writerCalls = 0;

        OperationCanceledException error = Assert.Throws<OperationCanceledException>(
            () => AtomicFile.Write(
                target,
                _ => writerCalls++,
                overwrite: true,
                operations,
                cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, writerCalls);
        Assert.Equal(0, operations.CreateAttempts);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void StreamCancellationAfterTempCreationCleansTheOwnedTemp()
    {
        string target = Path.Combine(_root, "stream-after-temp.bin");
        using CancellationTokenSource cancellation = new();
        FaultInjectingFileOperations operations = new() { AfterCreateNew = cancellation.Cancel };
        int writerCalls = 0;

        OperationCanceledException error = Assert.Throws<OperationCanceledException>(
            () => AtomicFile.Write(
                target,
                _ => writerCalls++,
                overwrite: true,
                operations,
                _ => ".apts-stream-cancel.tmp",
                cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, writerCalls);
        Assert.Equal(1, operations.CreateAttempts);
        Assert.Equal(1, operations.DeleteAttempts);
        Assert.False(File.Exists(operations.TempPath));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void StreamAuthorityIsReleasedWhenTheMoveFails()
    {
        string target = Path.Combine(_root, "stream-move.bin");
        bool released = false;
        FaultInjectingFileOperations operations = new() { FailMove = true };

        Assert.Throws<IOException>(
            () => AtomicFile.Write(
                target,
                stream => stream.WriteByte(1),
                overwrite: true,
                operations,
                beforeMove: () => new DisposeProbe(() => released = true)));

        Assert.True(released, "the commit authority leaked after a failed move");
        Assert.False(File.Exists(target));
        Assert.Equal(1, operations.DeleteAttempts);
    }

    [Fact]
    public void StreamAuthorityIsReleasedWhenANonIoCommitStepThrows()
    {
        string target = Path.Combine(_root, "stream-stage.bin");
        InvalidOperationException stageFailure = new("injected post-authority failure");
        bool released = false;
        FaultInjectingFileOperations operations = new() { MoveFailure = stageFailure };

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => AtomicFile.Write(
                target,
                stream => stream.WriteByte(1),
                overwrite: true,
                operations,
                beforeMove: () => new DisposeProbe(() => released = true)));

        Assert.Same(stageFailure, error);
        Assert.True(released, "the commit authority leaked after a failed commit step");
        Assert.False(File.Exists(target));
        Assert.Equal(1, operations.DeleteAttempts);
    }

    [Fact]
    public void StreamNoOverwriteRefusesAnExistingTargetAtomically()
    {
        string target = Path.Combine(_root, "stream-collision.bin");
        File.WriteAllBytes(target, [9, 9, 9]);
        FaultInjectingFileOperations operations = new();

        AtomicFileCollisionException error = Assert.Throws<AtomicFileCollisionException>(
            () => AtomicFile.Write(
                target,
                stream => stream.WriteByte(1),
                overwrite: false,
                operations));

        Assert.Equal(target, error.TargetPath);
        Assert.False(operations.OverwriteRequested);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
    }

    [Fact]
    public void StreamLongFinalNameUsesShortTempAndCommits()
    {
        string target = Path.Combine(_root, new string('b', 240) + ".bin");
        FaultInjectingFileOperations operations = new();

        AtomicFile.Write(
            target,
            stream => stream.WriteByte(7),
            overwrite: true,
            operations);

        Assert.Equal([7], File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_root, ".apts-*.tmp"));
        Assert.Equal(_root, Path.GetDirectoryName(operations.TempPath));
        string tempName = Path.GetFileName(operations.TempPath)
            ?? throw new InvalidOperationException("the temp path should have a file name.");
        Assert.Matches(@"^\.apts-[0-9a-f]{32}\.tmp$", tempName);
    }

    private sealed class DisposeProbe : IDisposable
    {
        private readonly Action _onDispose;

        public DisposeProbe(Action onDispose) => _onDispose = onDispose;

        public void Dispose() => _onDispose();
    }

    private sealed class FaultInjectingFileOperations : IAtomicFileOperations
    {
        public bool FailWrite { get; init; }

        public bool FailMove { get; init; }

        public Exception? MoveFailure { get; init; }

        public Exception? DeleteFailure { get; init; }

        public Exception? StreamDisposeFailure { get; init; }

        public Action? AfterCreateNew { get; init; }

        public Action? AfterMove { get; init; }

        public int DeleteAttempts { get; private set; }

        public int MoveAttempts { get; private set; }

        public int CreateAttempts { get; private set; }

        public List<string> DeletedPaths { get; } = [];

        public string? TempPath { get; private set; }

        public bool OverwriteRequested { get; private set; }

        public void CreateDirectory(string path) =>
            SystemFileOperations.Instance.CreateDirectory(path);

        public Stream CreateNew(string path)
        {
            CreateAttempts++;
            Stream stream = SystemFileOperations.Instance.CreateNew(path);
            TempPath = path;
            AfterCreateNew?.Invoke();
            return FailWrite
                ? new FaultInjectingStream(stream, StreamDisposeFailure)
                : stream;
        }

        public void Move(string source, string destination, bool overwrite)
        {
            MoveAttempts++;
            OverwriteRequested = overwrite;
            if (MoveFailure is not null)
            {
                throw MoveFailure;
            }

            if (FailMove)
            {
                throw new IOException("injected move failure");
            }

            SystemFileOperations.Instance.Move(source, destination, overwrite);
            AfterMove?.Invoke();
        }

        public void DeleteFile(string path)
        {
            DeleteAttempts++;
            DeletedPaths.Add(path);
            if (DeleteFailure is not null)
            {
                throw DeleteFailure;
            }

            SystemFileOperations.Instance.DeleteFile(path);
        }
    }

    private sealed class FaultInjectingStream(Stream inner, Exception? disposeFailure) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => inner.CanSeek;

        public override bool CanWrite => true;

        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void SetLength(long value) => inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new IOException("injected write failure");

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                if (disposeFailure is not null)
                {
                    throw disposeFailure;
                }
            }

            base.Dispose(disposing);
        }
    }
}
